using System.Text.Json;
using System.Text.Json.Serialization;
using Wip.Factory.Contracts.Identifiers;
using Wip.Factory.Contracts.Plugins;
using Wip.Factory.Contracts.Profiles;
using Wip.Factory.Core.Io;
using Wip.Factory.Adaptation.Improvement;

namespace Wip.Factory.Adaptation;

/// <summary>
/// File-backed immutable profile registry (F-D.1–F-D.5). A published version is written once and never
/// rewritten; the active version is a separate promotion pointer so evolution never mutates history.
/// </summary>
public sealed class LocalAgentProfileRegistry : IAgentProfileRegistry
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = true,
    };

    private readonly string _profilesRoot;
    private readonly string _activeRoot;
    private readonly string _protocolRoot;
    private readonly string _resultRoot;
    private readonly ICapabilityCatalog _catalog;
    private readonly IReadOnlyDictionary<AgentDefinitionId, FactoryAgentDefinition> _definitions;
    private readonly string _lockPath;

    public LocalAgentProfileRegistry(
        string rootDirectory,
        ICapabilityCatalog catalog,
        IEnumerable<FactoryAgentDefinition> definitions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        ArgumentNullException.ThrowIfNull(definitions);

        rootDirectory = Path.GetFullPath(rootDirectory);
        _lockPath = Path.Combine(rootDirectory, "profile-registry.lock");
        _profilesRoot = Path.Combine(rootDirectory, "profiles");
        _activeRoot = Path.Combine(rootDirectory, "active");
        _protocolRoot = Path.Combine(rootDirectory, "evaluation-protocols");
        _resultRoot = Path.Combine(rootDirectory, "evaluation-results");
        _definitions = definitions.ToDictionary(static definition => definition.AgentDefinitionId);

        Directory.CreateDirectory(_profilesRoot);
        Directory.CreateDirectory(_activeRoot);
    }

    public async ValueTask<ProfilePublishResult> PublishAsync(
        AgentProfileDraft draft,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);

        using var lease = await CrossProcessFileLock.AcquireAsync(_lockPath, cancellationToken: cancellationToken).ConfigureAwait(false);
        {
            var validation = Validate(draft);
            if (validation is not null)
            {
                return validation;
            }

            var digest = AgentProfileDigest.Compute(draft);
            var path = ProfilePath(draft.DefinitionId, draft.AgentProfileId, draft.Version);
            var existingVersionPath = ProfilePathFromDefinition(draft.DefinitionId, draft.Version);
            if (existingVersionPath is not null && !string.Equals(existingVersionPath, path, StringComparison.Ordinal))
            {
                return ProfilePublishResult.Refused(ProfilePublishRejection.VersionAlreadyPublishedWithDifferentContent,
                    "A definition version must identify exactly one profile.");
            }

            if (File.Exists(path))
            {
                var existing = await ReadAsync(path, cancellationToken).ConfigureAwait(false);
                if (existing is not null && string.Equals(existing.ContentDigest, digest, StringComparison.Ordinal))
                {
                    // Publishing identical content for an existing version is idempotent.
                    return ProfilePublishResult.Accepted(existing);
                }

                return ProfilePublishResult.Refused(
                    ProfilePublishRejection.VersionAlreadyPublishedWithDifferentContent,
                    $"Profile '{draft.AgentProfileId.Value}' version {draft.Version.Value} is already published with different content.");
            }

            var profile = new AgentProfile(
                AgentProfile.SupportedApiVersion,
                AgentProfile.ProfileKind,
                draft,
                digest,
                DateTimeOffset.UtcNow);

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(profile, SerializerOptions);
            await WriteAtomicallyAsync(path, bytes, overwrite: false, cancellationToken: cancellationToken).ConfigureAwait(false);

            return ProfilePublishResult.Accepted(profile);
        }
    }

    public async ValueTask<AgentProfile?> GetAsync(
        AgentProfileId profileId,
        AgentProfileVersion version,
        CancellationToken cancellationToken = default)
    {
        using var lease = await CrossProcessFileLock.AcquireAsync(_lockPath, cancellationToken: cancellationToken).ConfigureAwait(false);
        {
            foreach (var definitionDirectory in Directory.EnumerateDirectories(_profilesRoot))
            {
                var candidate = Path.Combine(definitionDirectory, profileId.Value, $"{version.Value}.json");
                if (File.Exists(candidate))
                {
                    return await ReadAsync(candidate, cancellationToken).ConfigureAwait(false);
                }
            }

            return null;
        }
    }

    public async ValueTask<AgentProfile?> ResolveActiveAsync(
        AgentDefinitionId definitionId,
        CancellationToken cancellationToken = default)
    {
        using var lease = await CrossProcessFileLock.AcquireAsync(_lockPath, cancellationToken: cancellationToken).ConfigureAwait(false);
        {
            var pointer = await ReadPointerAsync(definitionId, cancellationToken).ConfigureAwait(false);
            if (pointer?.ActiveVersion is not { } activeVersion)
            {
                return null;
            }

            var path = ProfilePathFromDefinition(definitionId, new AgentProfileVersion(activeVersion));
            if (path is null || !File.Exists(path))
                throw new InvalidDataException("Active pointer references a missing profile.");
            var profile = (await ReadAsync(path, cancellationToken).ConfigureAwait(false))!;
            await VerifyEvaluationAsync(profile, pointer.EvaluationDigest, cancellationToken).ConfigureAwait(false);
            return profile;
        }
    }

    public async ValueTask<bool> PromoteAsync(
        AgentDefinitionId definitionId,
        AgentProfileVersion version,
        CancellationToken cancellationToken = default)
    {
        using var lease = await CrossProcessFileLock.AcquireAsync(_lockPath, cancellationToken: cancellationToken).ConfigureAwait(false);
        {
            var path = ProfilePathFromDefinition(definitionId, version);
            if (path is null || !File.Exists(path))
            {
                return false;
            }

            // Validate the persisted candidate before allowing it to become active.
            var profile = (await ReadAsync(path, cancellationToken).ConfigureAwait(false))!;
            if (Validate(profile.Draft) is not null) return false;
            var existing = await ReadPointerAsync(definitionId, cancellationToken).ConfigureAwait(false);
            if (existing?.ActiveVersion == version.Value)
            {
                await VerifyEvaluationAsync(profile, existing.EvaluationDigest, cancellationToken).ConfigureAwait(false);
                return true; // A replay must not destroy the previous rollback target.
            }
            var pointer = new ActiveProfilePointer(
                definitionId.Value,
                version.Value,
                existing?.ActiveVersion,
                PreviousEvaluationDigest: existing?.EvaluationDigest);

            await WritePointerAsync(definitionId, pointer, cancellationToken).ConfigureAwait(false);
            return true;
        }
    }

    /// <summary>
    /// Trusted host operation, to be called before collecting observations. An experiment identifier
    /// can bind to only one protocol; an identical registration is idempotent. No agent authority is
    /// inferred from possession of a registry instance.
    /// </summary>
    public async ValueTask<bool> FreezeEvaluationProtocolAsync(
        LifecycleProtocol protocol, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(protocol);
        using var lease = await CrossProcessFileLock.AcquireAsync(_lockPath, cancellationToken: cancellationToken).ConfigureAwait(false);
        var snapshot = protocol with { ExpectedCaseIds = protocol.ExpectedCaseIds.OrderBy(id => id, StringComparer.Ordinal).ToArray() };
        if (string.IsNullOrWhiteSpace(snapshot.ExperimentId) || string.IsNullOrWhiteSpace(snapshot.ProtocolRef) ||
            snapshot.Incumbent == snapshot.Candidate || string.IsNullOrWhiteSpace(snapshot.IncumbentDigest) ||
            string.IsNullOrWhiteSpace(snapshot.CandidateDigest) || snapshot.ExpectedCaseIds.Count < 3 ||
            snapshot.ExpectedCaseIds.Any(string.IsNullOrWhiteSpace) ||
            snapshot.ExpectedCaseIds.Distinct(StringComparer.Ordinal).Count() != snapshot.ExpectedCaseIds.Count)
            return false;

        var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, SerializerOptions);
        var path = ProtocolPath(snapshot.ExperimentId);
        if (File.Exists(path))
            return (await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false)).SequenceEqual(bytes);

        var pointer = await ReadPointerAsync(snapshot.DefinitionId, cancellationToken).ConfigureAwait(false);
        if (pointer?.ActiveVersion != snapshot.Incumbent.Value) return false;
        var incumbentPath = ProfilePathFromDefinition(snapshot.DefinitionId, snapshot.Incumbent);
        var candidatePath = ProfilePathFromDefinition(snapshot.DefinitionId, snapshot.Candidate);
        if (incumbentPath is null || candidatePath is null) return false;
        var incumbent = await ReadAsync(incumbentPath, cancellationToken).ConfigureAwait(false);
        var candidate = await ReadAsync(candidatePath, cancellationToken).ConfigureAwait(false);
        if (incumbent?.ContentDigest != snapshot.IncumbentDigest ||
            candidate?.ContentDigest != snapshot.CandidateDigest ||
            candidate is null || Validate(candidate.Draft) is not null) return false;
        await VerifyEvaluationAsync(incumbent!, pointer.EvaluationDigest, cancellationToken).ConfigureAwait(false);

        Directory.CreateDirectory(_protocolRoot);
        await WriteAtomicallyAsync(path, bytes, overwrite: false, cancellationToken: cancellationToken).ConfigureAwait(false);
        return true;
    }

    private string ProtocolPath(string experimentId)
        => Path.Combine(_protocolRoot, Digest(System.Text.Encoding.UTF8.GetBytes(experimentId)) + ".json");

    private string ResultPath(string experimentId)
        => Path.Combine(_resultRoot, Digest(System.Text.Encoding.UTF8.GetBytes(experimentId)) + ".json");

    private static string Digest(byte[] bytes)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();

    private async ValueTask<string?> MatchFrozenProtocolAsync(LifecycleExperiment experiment, CancellationToken cancellationToken)
    {
        var path = ProtocolPath(experiment.ExperimentId);
        if (!File.Exists(path)) return null;
        var expected = new LifecycleProtocol(experiment.ExperimentId, experiment.DefinitionId,
            experiment.Incumbent, experiment.Candidate, experiment.IncumbentDigest, experiment.CandidateDigest,
            experiment.ProtocolRef, experiment.ExpectedCaseIds.OrderBy(id => id, StringComparer.Ordinal).ToArray());
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        var canonical = JsonSerializer.SerializeToUtf8Bytes(expected, SerializerOptions);
        return bytes.SequenceEqual(canonical) ? Digest(bytes) : null;
    }

    /// <summary>
    /// Trusted evaluator path. Re-evaluates the supplied observations and compares exact profile
    /// digests and the current incumbent under the same lock as the pointer mutation.
    /// Raw PromoteAsync remains a trusted administrative/bootstrap API, not an agent capability.
    /// </summary>
    public async ValueTask<bool> PromoteEvaluatedAsync(
        LifecycleExperiment experiment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(experiment);
        using var lease = await CrossProcessFileLock.AcquireAsync(_lockPath, cancellationToken: cancellationToken).ConfigureAwait(false);
        var snapshot = experiment with
        {
            ExpectedCaseIds = experiment.ExpectedCaseIds.OrderBy(id => id, StringComparer.Ordinal).ToArray(),
            Pairs = experiment.Pairs.OrderBy(pair => pair.CaseId, StringComparer.Ordinal).ToArray()
        };
        var protocolDigest = await MatchFrozenProtocolAsync(snapshot, cancellationToken).ConfigureAwait(false);
        if (protocolDigest is null) return false;

        var pointer = await ReadPointerAsync(snapshot.DefinitionId, cancellationToken).ConfigureAwait(false);
        if (pointer?.ActiveVersion != snapshot.Incumbent.Value) return false;
        var incumbentPath = ProfilePathFromDefinition(snapshot.DefinitionId, snapshot.Incumbent);
        var candidatePath = ProfilePathFromDefinition(snapshot.DefinitionId, snapshot.Candidate);
        if (incumbentPath is null || candidatePath is null) return false;
        var incumbent = await ReadAsync(incumbentPath, cancellationToken).ConfigureAwait(false);
        var candidate = await ReadAsync(candidatePath, cancellationToken).ConfigureAwait(false);
        if (incumbent?.ContentDigest != snapshot.IncumbentDigest ||
            candidate?.ContentDigest != snapshot.CandidateDigest ||
            candidate is null || Validate(candidate.Draft) is not null)
            return false;

        await VerifyEvaluationAsync(incumbent!, pointer.EvaluationDigest, cancellationToken).ConfigureAwait(false);

        // A matching, explicit final submission consumes the protocol even when it is rejected.
        // Re-running an experiment requires a new identifier; changing its observations in place
        // would erase negative evidence. An identical replay is safe after a failed pointer write.
        var decision = new LifecycleEvaluator().Evaluate(snapshot);
        var evidence = JsonSerializer.SerializeToUtf8Bytes(
            new StoredEvaluation(snapshot, decision, protocolDigest, Finalized: true), SerializerOptions);
        var resultPath = ResultPath(snapshot.ExperimentId);
        Directory.CreateDirectory(_resultRoot);
        if (File.Exists(resultPath))
        {
            if (!(await File.ReadAllBytesAsync(resultPath, cancellationToken).ConfigureAwait(false)).SequenceEqual(evidence))
                return false;
        }
        else
        {
            await WriteAtomicallyAsync(resultPath, evidence, overwrite: false, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        if (decision.Outcome != LifecycleEvaluator.Eligible) return false;

        // Preserve content-addressed evidence before changing the pointer. A failed pointer write
        // leaves a finalized record, not an assertion that activation happened.
        var digest = Digest(evidence);
        var evidencePath = Path.Combine(_activeRoot, "evaluations", digest + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(evidencePath)!);
        if (!File.Exists(evidencePath))
            await WriteAtomicallyAsync(evidencePath, evidence, overwrite: false, cancellationToken: cancellationToken).ConfigureAwait(false);
        else if (!(await File.ReadAllBytesAsync(evidencePath, cancellationToken).ConfigureAwait(false)).SequenceEqual(evidence))
            throw new InvalidDataException("Stored evaluation does not match its content digest.");
        await WritePointerAsync(snapshot.DefinitionId,
            new ActiveProfilePointer(snapshot.DefinitionId.Value, snapshot.Candidate.Value, snapshot.Incumbent.Value, digest, pointer.EvaluationDigest),
            cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async ValueTask<bool> RollBackAsync(
        AgentDefinitionId definitionId,
        CancellationToken cancellationToken = default)
    {
        using var lease = await CrossProcessFileLock.AcquireAsync(_lockPath, cancellationToken: cancellationToken).ConfigureAwait(false);
        {
            var existing = await ReadPointerAsync(definitionId, cancellationToken).ConfigureAwait(false);
            if (existing?.PreviousVersion is not { } previous)
            {
                return false;
            }

            var path = ProfilePathFromDefinition(definitionId, new AgentProfileVersion(previous));
            if (path is null || !File.Exists(path))
            {
                return false;
            }

            var profile = (await ReadAsync(path, cancellationToken).ConfigureAwait(false))!;
            if (Validate(profile.Draft) is not null) return false;
            await VerifyEvaluationAsync(profile, existing.PreviousEvaluationDigest, cancellationToken).ConfigureAwait(false);
            var pointer = new ActiveProfilePointer(definitionId.Value, previous, existing.ActiveVersion,
                existing.PreviousEvaluationDigest, existing.EvaluationDigest);
            await WritePointerAsync(definitionId, pointer, cancellationToken).ConfigureAwait(false);
            return true;
        }
    }

    private ProfilePublishResult? Validate(AgentProfileDraft draft)
    {
        if (!_definitions.TryGetValue(draft.DefinitionId, out var definition))
        {
            return ProfilePublishResult.Refused(
                ProfilePublishRejection.UnknownDefinition,
                $"Definition '{draft.DefinitionId.Value}' is not registered.");
        }

        foreach (var reference in draft.Skills.Concat(draft.Tools))
        {
            if (!_catalog.TryResolve(reference.CapabilityId, reference.Version, out _))
            {
                return ProfilePublishResult.Refused(
                    ProfilePublishRejection.UnresolvedCapability,
                    $"Capability '{reference.CapabilityId.Value}@{reference.Version.Value}' is not admitted.");
            }
        }

        if (!definition.AllowedEvaluationPolicies.Contains(draft.Evaluation.SuiteRef))
        {
            return ProfilePublishResult.Refused(
                ProfilePublishRejection.DisallowedEvaluationPolicy,
                $"Evaluation policy '{draft.Evaluation.SuiteRef.Value}' is not allowed for definition '{definition.AgentDefinitionId.Value}'.");
        }

        var missingGates = definition.EffectiveRequiredGates
            .Where(gate => !draft.Evaluation.HardGates.Contains(gate))
            .ToArray();

        if (missingGates.Length > 0)
        {
            return ProfilePublishResult.Refused(
                ProfilePublishRejection.WeakerEvaluationGates,
                "Profile omits required evaluation gates: " + string.Join(", ", missingGates) + ".");
        }

        var outsideCeiling = draft.Permissions.Requested
            .Where(permission => !definition.PermissionCeiling.Contains(permission, StringComparer.Ordinal))
            .ToArray();

        if (outsideCeiling.Length > 0)
        {
            return ProfilePublishResult.Refused(
                ProfilePublishRejection.PermissionOutsideCeiling,
                "Profile requests permissions outside the definition ceiling: " + string.Join(", ", outsideCeiling) + ".");
        }

        if (draft.ParentVersion is { } parent)
        {
            var parentPath = ProfilePath(draft.DefinitionId, draft.AgentProfileId, parent);
            if (!File.Exists(parentPath))
            {
                return ProfilePublishResult.Refused(
                    ProfilePublishRejection.MissingParentVersion,
                    $"Parent version {parent.Value} of '{draft.AgentProfileId.Value}' does not exist.");
            }
        }

        return null;
    }

    private string ProfilePath(AgentDefinitionId definitionId, AgentProfileId profileId, AgentProfileVersion version)
        => Path.Combine(_profilesRoot, definitionId.Value, profileId.Value, $"{version.Value}.json");

    private string? ProfilePathFromDefinition(AgentDefinitionId definitionId, AgentProfileVersion version)
    {
        var definitionDirectory = Path.Combine(_profilesRoot, definitionId.Value);
        if (!Directory.Exists(definitionDirectory))
        {
            return null;
        }

        foreach (var profileDirectory in Directory.EnumerateDirectories(definitionDirectory))
        {
            var candidate = Path.Combine(profileDirectory, $"{version.Value}.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static async ValueTask<AgentProfile?> ReadAsync(string path, CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        var profile = JsonSerializer.Deserialize<AgentProfile>(bytes, SerializerOptions);
        if (profile?.Draft is null ||
            !string.Equals(profile.ApiVersion, AgentProfile.SupportedApiVersion, StringComparison.Ordinal) ||
            !string.Equals(profile.Kind, AgentProfile.ProfileKind, StringComparison.Ordinal) ||
            !string.Equals(profile.ContentDigest, AgentProfileDigest.Compute(profile.Draft), StringComparison.Ordinal))
        {
            throw new InvalidDataException("Stored agent profile does not match its declared digest or format.");
        }

        var profileDirectory = Path.GetDirectoryName(path)!;
        var definitionDirectory = Path.GetDirectoryName(profileDirectory)!;
        if (!string.Equals(Path.GetFileName(profileDirectory), profile.AgentProfileId.Value, StringComparison.Ordinal) ||
            !string.Equals(Path.GetFileName(definitionDirectory), profile.DefinitionId.Value, StringComparison.Ordinal) ||
            !string.Equals(Path.GetFileName(path), $"{profile.Version.Value}.json", StringComparison.Ordinal))
        {
            throw new InvalidDataException("Stored agent profile does not match its registry identity.");
        }

        return profile;
    }

    private async ValueTask<ActiveProfilePointer?> ReadPointerAsync(
        AgentDefinitionId definitionId,
        CancellationToken cancellationToken)
    {
        var path = Path.Combine(_activeRoot, $"{definitionId.Value}.json");
        if (!File.Exists(path))
        {
            return null;
        }

        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        var pointer = JsonSerializer.Deserialize<ActiveProfilePointer>(bytes, SerializerOptions);
        if (pointer is null || !string.Equals(pointer.DefinitionId, definitionId.Value, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Stored active pointer does not match its registry identity.");
        }
        return pointer;
    }

    private async ValueTask WritePointerAsync(
        AgentDefinitionId definitionId,
        ActiveProfilePointer pointer,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_activeRoot);
        var path = Path.Combine(_activeRoot, $"{definitionId.Value}.json");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(pointer, SerializerOptions);
        await WriteAtomicallyAsync(path, bytes, overwrite: true, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteAtomicallyAsync(string path, byte[] bytes, bool overwrite, CancellationToken cancellationToken)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    // Validate persisted evidence on recovery, not just when it is first written.
    // This proves local content integrity and binding, not evaluator identity or observation authenticity.
    private async ValueTask VerifyEvaluationAsync(AgentProfile profile, string? digest, CancellationToken cancellationToken)
    {
        if (digest is null) return; // Legacy or explicitly administrative activation.
        if (digest.Length != 64 || digest.Any(c => !(c is >= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new InvalidDataException("Invalid evaluation digest.");
        var path = Path.Combine(_activeRoot, "evaluations", digest + ".json");
        if (!File.Exists(path))
            throw new InvalidDataException("Active profile evaluation is missing.");
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        var actual = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        if (!string.Equals(actual, digest, StringComparison.Ordinal))
            throw new InvalidDataException("Stored evaluation does not match its content digest.");

        var record = JsonSerializer.Deserialize<StoredEvaluation>(bytes, SerializerOptions);
        if (record?.Experiment is not { } experiment ||
            experiment.DefinitionId != profile.DefinitionId ||
            experiment.Candidate != profile.Version ||
            experiment.CandidateDigest != profile.ContentDigest)
            throw new InvalidDataException("Stored evaluation does not match its active profile.");

        var incumbentPath = ProfilePathFromDefinition(experiment.DefinitionId, experiment.Incumbent);
        if (incumbentPath is null ||
            (await ReadAsync(incumbentPath, cancellationToken).ConfigureAwait(false))?.ContentDigest != experiment.IncumbentDigest)
            throw new InvalidDataException("Stored evaluation does not match its incumbent profile.");

        // Pre-protocol historical evaluations remain readable; new records must retain their frozen binding.
        if (record.ProtocolDigest is not null &&
            record.ProtocolDigest != await MatchFrozenProtocolAsync(experiment, cancellationToken).ConfigureAwait(false))
            throw new InvalidDataException("Stored evaluation does not match its frozen protocol.");

        if (record.Finalized)
        {
            var resultPath = ResultPath(experiment.ExperimentId);
            if (record.ProtocolDigest is null || !File.Exists(resultPath) ||
                !(await File.ReadAllBytesAsync(resultPath, cancellationToken).ConfigureAwait(false)).SequenceEqual(bytes))
                throw new InvalidDataException("Stored evaluation does not match its finalized result.");
        }

        var decision = new LifecycleEvaluator().Evaluate(experiment);
        if (decision.Outcome != LifecycleEvaluator.Eligible || decision != record.Decision)
            throw new InvalidDataException("Stored evaluation decision cannot be reproduced.");
    }

    private sealed record StoredEvaluation(LifecycleExperiment Experiment, LifecycleDecision Decision,
        string? ProtocolDigest = null, bool Finalized = false);

    /// <summary>The active pointer and the version and evaluation it replaced, for rollback.</summary>
    private sealed record ActiveProfilePointer(string DefinitionId, int ActiveVersion, int? PreviousVersion,
        string? EvaluationDigest = null, string? PreviousEvaluationDigest = null);
}
