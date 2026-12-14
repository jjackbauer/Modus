using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Wip.Factory.Core.Io;

namespace Wip.Factory.Adaptation.Improvement;

/// <summary>
/// A local, durable reflection admission budget. A positive decision reserves capacity before
/// returning to the caller; a crash does not refund it. The caller owns dispatch and completion.
/// One directory identifies one budget, shared by all participating instances.
/// </summary>
public sealed class DurableAgentReflectionPolicy
{
    public const string InvalidSignal = "invalid-reflection-signal";
    public const string ClockRegression = "reflection-clock-regression";
    public const string AttemptAlreadyReserved = "reflection-attempt-already-reserved";

    private readonly string _path;
    private readonly string _lockPath;
    private readonly Settings _settings;

    public DurableAgentReflectionPolicy(string directory, int minimumSamples = 3,
        TimeSpan? cooldown = null, int maxPerWindow = 1, TimeSpan? window = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentOutOfRangeException.ThrowIfLessThan(minimumSamples, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPerWindow, 1);
        var effectiveCooldown = cooldown ?? TimeSpan.FromHours(12);
        var effectiveWindow = window ?? TimeSpan.FromDays(1);
        if (effectiveCooldown < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(cooldown));
        if (effectiveWindow <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(window));
        _settings = new Settings(minimumSamples, effectiveCooldown, maxPerWindow, effectiveWindow);

        var root = Path.GetFullPath(directory);
        Directory.CreateDirectory(root);
        _path = Path.Combine(root, "reflection-admissions.json");
        _lockPath = Path.Combine(root, "reflection-admissions.lock");
    }

    public ValueTask<ReflectionDecision> DecideAsync(ReflectionSignal signal, DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
        => DecideCoreAsync(signal, nowUtc, null, cancellationToken);

    /// <summary>Reserve at most once for a durable dispatch identity, even across changed cohorts.</summary>
    public ValueTask<ReflectionDecision> DecideForAttemptAsync(ReflectionSignal signal, DateTimeOffset nowUtc,
        string attemptId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(attemptId);
        return DecideCoreAsync(signal, nowUtc, attemptId, cancellationToken);
    }

    private async ValueTask<ReflectionDecision> DecideCoreAsync(ReflectionSignal signal, DateTimeOffset nowUtc,
        string? attemptId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(signal);
        nowUtc = nowUtc.ToUniversalTime();
        signal = signal with { ObservedAtUtc = signal.ObservedAtUtc.ToUniversalTime() };

        using var lease = await CrossProcessFileLock.AcquireAsync(_lockPath, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var state = await ReadAsync(cancellationToken).ConfigureAwait(false);
        if (state.Settings != _settings)
            throw new InvalidOperationException("Reflection budget settings do not match the persisted policy.");

        // Replay the existing policy instead of maintaining a second definition of cooldown,
        // sliding-window budget or signal identity. Only actual admissions are retained.
        var policy = new AgentReflectionPolicy(_settings.MinimumSamples, _settings.Cooldown,
            _settings.MaxPerWindow, _settings.Window);
        DateTimeOffset? last = null;
        var attempts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var admission in state.Admissions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (admission is null || admission.Signal is null ||
                !IsValid(admission.Signal, admission.AdmittedAtUtc) ||
                (admission.AttemptId is { } id && (string.IsNullOrWhiteSpace(id) || !attempts.Add(id))) ||
                (last is { } previous && admission.AdmittedAtUtc < previous) ||
                !policy.Decide(admission.Signal, admission.AdmittedAtUtc).ShouldReflect)
                throw new InvalidDataException("Stored reflection admissions violate their policy.");
            last = admission.AdmittedAtUtc;
        }

        if (attemptId is not null && attempts.Contains(attemptId))
            return ReflectionDecision.Skip(AttemptAlreadyReserved);
        if (!IsValid(signal, nowUtc)) return ReflectionDecision.Skip(InvalidSignal);
        if (last is { } latest && nowUtc < latest) return ReflectionDecision.Skip(ClockRegression);
        var decision = policy.Decide(signal, nowUtc);
        if (!decision.ShouldReflect) return decision;

        // Return permission only after the reservation is durably committed under the lease.
        var next = state with { Admissions = [.. state.Admissions, new Admission(signal, nowUtc, attemptId)] };
        await WriteAsync(next, cancellationToken).ConfigureAwait(false);
        return decision;
    }

    private static bool IsValid(ReflectionSignal signal, DateTimeOffset admittedAtUtc)
        => !string.IsNullOrWhiteSpace(signal.Reason) && signal.SampleSize >= 0 &&
           signal.ObservedAtUtc <= admittedAtUtc &&
           (signal.MetricValue is null || double.IsFinite(signal.MetricValue.Value));

    private async ValueTask<BudgetState> ReadAsync(CancellationToken cancellationToken)
    {
        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(_path, cancellationToken).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            return new BudgetState(_settings, []);
        }

        try
        {
            var stored = JsonSerializer.Deserialize<Envelope>(bytes);
            if (stored?.State is null || stored.State.Settings is null || stored.State.Admissions is null ||
                !string.Equals(stored.Digest, Digest(stored.State), StringComparison.Ordinal))
                throw new InvalidDataException("Stored reflection budget does not match its content digest.");
            return stored.State;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Stored reflection budget is malformed.", exception);
        }
    }

    private async ValueTask WriteAsync(BudgetState state, CancellationToken cancellationToken)
    {
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, new Envelope(state, Digest(state)),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static string Digest(BudgetState state)
        => "sha256:" + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(state))).ToLowerInvariant();

    private sealed record Settings(int MinimumSamples, TimeSpan Cooldown, int MaxPerWindow, TimeSpan Window);
    // Omitting null preserves the serialized shape and digest of legacy unkeyed admissions.
    private sealed record Admission(ReflectionSignal Signal, DateTimeOffset AdmittedAtUtc,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AttemptId = null);
    private sealed record BudgetState(Settings Settings, Admission[] Admissions);
    private sealed record Envelope(BudgetState State, string Digest);
}
