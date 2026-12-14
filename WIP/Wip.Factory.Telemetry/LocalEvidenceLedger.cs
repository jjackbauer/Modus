using System.Text.Json;
using System.Text.Json.Serialization;
using Wip.Factory.Core.Io;

namespace Wip.Factory.Telemetry;

/// <summary>
/// Small local evidence ledger. Every read/append takes the same cross-process lease.
/// Appends replace the snapshot atomically, preserving previous records on cancellation or
/// interrupted writes. Invalid persisted records fail closed rather than silently disappearing.
/// This is a local-file implementation, not a high-throughput telemetry database.
/// </summary>
internal sealed class LocalEvidenceLedger<T> where T : class
{
    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = false
    };

    private readonly string _path;

    public LocalEvidenceLedger(string path) => _path = Path.GetFullPath(path);

    public async ValueTask<IReadOnlyList<T>> ReadAsync(CancellationToken cancellationToken)
    {
        using var lease = await CrossProcessFileLock.AcquireAsync(_path + ".lock", cancellationToken: cancellationToken).ConfigureAwait(false);
        return await ReadLockedAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask AppendAsync(T value, Func<T, bool>? alreadyExists, CancellationToken cancellationToken)
    {
        using var lease = await CrossProcessFileLock.AcquireAsync(_path + ".lock", cancellationToken: cancellationToken).ConfigureAwait(false);
        var records = await ReadLockedAsync(cancellationToken).ConfigureAwait(false);
        if (alreadyExists is not null && records.Any(alreadyExists)) return;

        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.WriteThrough))
            {
                if (File.Exists(_path))
                {
                    await using var source = File.OpenRead(_path);
                    await source.CopyToAsync(stream, cancellationToken).ConfigureAwait(false);
                }
                var line = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, Options) + "\n");
                await stream.WriteAsync(line, cancellationToken).ConfigureAwait(false);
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

    private async ValueTask<IReadOnlyList<T>> ReadLockedAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_path)) return Array.Empty<T>();
        var text = await File.ReadAllTextAsync(_path, cancellationToken).ConfigureAwait(false);
        if (text.Length > 0 && !text.EndsWith('\n'))
            throw new InvalidDataException("Evidence ledger has an unterminated record: " + Path.GetFileName(_path));
        var records = new List<T>();
        foreach (var line in text.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                records.Add(JsonSerializer.Deserialize<T>(line, Options)
                    ?? throw new InvalidDataException("Null evidence record: " + Path.GetFileName(_path)));
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException("Malformed evidence record: " + Path.GetFileName(_path), exception);
            }
        }
        return records;
    }
}
