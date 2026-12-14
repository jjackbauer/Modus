using Wip.Abstractions.Capabilities;
using Wip.Abstractions.Identifiers;
using Wip.Factory.Adaptation;
using Wip.Factory.Adaptation.Improvement;
using Wip.Factory.Contracts.Identifiers;
using Wip.Factory.Contracts.Profiles;
using Xunit;

namespace Wip.Factory.Agents.Tests;

public sealed class LifecycleEvaluatorTests
{
    private static readonly HardGateResults Gates = new(true, true, true, true, true, true);
    private static LifecycleExperiment Fixture()
    {
        var pairs = Enumerable.Range(1, 3).Select(i => new LifecyclePair($"case-{i}",
            new LifecycleObservation(new(4, 1), new(2, 1), new(8, 1), Gates, $"before:{i}"),
            new LifecycleObservation(new(6, 1), new(2, 1), new(0, 1), Gates, $"after:{i}"))).ToArray();
        return new LifecycleExperiment("exp", new AgentDefinitionId("factory.requirements-analyst"),
            new AgentProfileVersion(1), new AgentProfileVersion(2), "before", "after", "fixture:protocol",
            pairs.Select(pair => pair.CaseId).ToArray(), pairs);
    }

    // Fixtures deliberately manufacture observations; these tests do not establish live evidence.
    private static LifecycleProtocol Protocol(LifecycleExperiment experiment) => new(
        experiment.ExperimentId, experiment.DefinitionId, experiment.Incumbent, experiment.Candidate,
        experiment.IncumbentDigest, experiment.CandidateDigest, experiment.ProtocolRef, experiment.ExpectedCaseIds);

    [Fact]
    public void Evaluate_GivenSlowerDeliveryAndLessSuccessorWork_RecognizesLifecycleGain()
    {
        var decision = new LifecycleEvaluator().Evaluate(Fixture());
        Assert.Equal(LifecycleEvaluator.Eligible, decision.Outcome);
        Assert.Equal(42m, decision.IncumbentTotal!.HumanMinutes);
        Assert.Equal(24m, decision.CandidateTotal!.HumanMinutes);
        Assert.Equal(decision.IncumbentTotal.ComputeCostUsd, decision.CandidateTotal.ComputeCostUsd);
    }

    [Fact]
    public void Evaluate_GivenMissingSuccessorOrMissingCase_RefusesEligibility()
    {
        var experiment = Fixture();
        var pair = experiment.Pairs[0];
        Assert.Equal(LifecycleEvaluator.Incomplete, new LifecycleEvaluator().Evaluate(experiment with
        { Pairs = [pair with { Candidate = pair.Candidate with { Successor = null } }, .. experiment.Pairs.Skip(1)] }).Outcome);
        Assert.Equal(LifecycleEvaluator.Incomplete, new LifecycleEvaluator().Evaluate(experiment with
        { Pairs = experiment.Pairs.Skip(1).ToArray() }).Outcome);
        Assert.Equal(LifecycleEvaluator.Incomplete, new LifecycleEvaluator().Evaluate(experiment with
        { Pairs = [pair, pair, experiment.Pairs[2]] }).Outcome);
    }

    [Fact]
    public void Evaluate_GivenResourceTradeoffOrFailedGate_RefusesEligibility()
    {
        var experiment = Fixture();
        var pair = experiment.Pairs[0];
        Assert.Equal(LifecycleEvaluator.ResourceRegression, new LifecycleEvaluator().Evaluate(experiment with
        { Pairs = [pair with { Candidate = pair.Candidate with { Delivery = new(6, 2) } }, .. experiment.Pairs.Skip(1)] }).Outcome);
        Assert.Equal(AgentEvolutionEvaluator.HardGateRegression, new LifecycleEvaluator().Evaluate(experiment with
        { Pairs = [pair with { Candidate = pair.Candidate with { Gates = Gates with { Security = false } } }, .. experiment.Pairs.Skip(1)] }).Outcome);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResolveActive_GivenMissingOrChangedEvaluation_RefusesRecovery(bool delete)
    {
        var root = Path.Combine(Path.GetTempPath(), "factory-lifecycle", Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = new CapabilityCatalog([new CapabilityCatalogEntry(new CapabilityId("tool.repo-read"), new CapabilityVersion("1.0.0"))]);
            LocalAgentProfileRegistry Registry() => new(root, catalog, FactoryRolePack.Definitions);
            var registry = Registry();
            var baseline = FactoryRolePack.Profiles[0];
            var next = baseline with { Version = new AgentProfileVersion(2), ParentVersion = baseline.Version };
            var a = await registry.PublishAsync(baseline);
            var b = await registry.PublishAsync(next);
            Assert.True(await registry.PromoteAsync(baseline.DefinitionId, baseline.Version));
            var experiment = Fixture() with { DefinitionId = baseline.DefinitionId,
                IncumbentDigest = a.Profile!.ContentDigest, CandidateDigest = b.Profile!.ContentDigest };
            Assert.True(await registry.FreezeEvaluationProtocolAsync(Protocol(experiment)));
            Assert.True(await registry.PromoteEvaluatedAsync(experiment));
            Assert.Equal(next.Version, (await Registry().ResolveActiveAsync(baseline.DefinitionId))!.Version);
            var evidence = Directory.GetFiles(Path.Combine(root, "active", "evaluations"), "*.json").Single();
            if (delete) File.Delete(evidence);
            else await File.AppendAllTextAsync(evidence, " ");
            await Assert.ThrowsAsync<InvalidDataException>(() => Registry().ResolveActiveAsync(baseline.DefinitionId).AsTask());
            await Assert.ThrowsAsync<InvalidDataException>(() => Registry().PromoteAsync(next.DefinitionId, next.Version).AsTask());

            // Recovery to the previous administrative baseline is still possible.
            Assert.True(await Registry().RollBackAsync(baseline.DefinitionId));
            Assert.Equal(baseline.Version, (await Registry().ResolveActiveAsync(baseline.DefinitionId))!.Version);
            // Rolling forward to the damaged evaluated profile must not launder its evidence.
            await Assert.ThrowsAsync<InvalidDataException>(() => Registry().RollBackAsync(baseline.DefinitionId).AsTask());
            Assert.Equal(baseline.Version, (await Registry().ResolveActiveAsync(baseline.DefinitionId))!.Version);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task RollBack_GivenTwoEvaluatedProfiles_RestoresPreviousEvidenceBinding()
    {
        var root = Path.Combine(Path.GetTempPath(), "factory-lifecycle", Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = new CapabilityCatalog([new CapabilityCatalogEntry(new CapabilityId("tool.repo-read"), new CapabilityVersion("1.0.0"))]);
            LocalAgentProfileRegistry Registry() => new(root, catalog, FactoryRolePack.Definitions);
            var registry = Registry();
            var baseline = FactoryRolePack.Profiles[0];
            var next = baseline with { Version = new AgentProfileVersion(2), ParentVersion = baseline.Version };
            var third = next with { Version = new AgentProfileVersion(3), ParentVersion = next.Version };
            var a = await registry.PublishAsync(baseline);
            var b = await registry.PublishAsync(next);
            var c = await registry.PublishAsync(third);
            Assert.True(await registry.PromoteAsync(baseline.DefinitionId, baseline.Version));
            var experiment = Fixture() with { DefinitionId = baseline.DefinitionId,
                IncumbentDigest = a.Profile!.ContentDigest, CandidateDigest = b.Profile!.ContentDigest };
            Assert.True(await registry.FreezeEvaluationProtocolAsync(Protocol(experiment)));
            Assert.True(await registry.PromoteEvaluatedAsync(experiment));
            var firstEvidence = Directory.GetFiles(Path.Combine(root, "active", "evaluations"), "*.json").Single();
            var second = experiment with
            {
                ExperimentId = "exp-2", Incumbent = next.Version, Candidate = third.Version,
                IncumbentDigest = b.Profile!.ContentDigest, CandidateDigest = c.Profile!.ContentDigest
            };
            Assert.True(await registry.FreezeEvaluationProtocolAsync(Protocol(second)));
            Assert.True(await registry.PromoteEvaluatedAsync(second));
            Assert.True(await Registry().RollBackAsync(baseline.DefinitionId));
            Assert.Equal(next.Version, (await Registry().ResolveActiveAsync(baseline.DefinitionId))!.Version);
            File.Delete(firstEvidence);
            await Assert.ThrowsAsync<InvalidDataException>(() => Registry().ResolveActiveAsync(baseline.DefinitionId).AsTask());
            Assert.True(await Registry().RollBackAsync(baseline.DefinitionId));
            Assert.Equal(third.Version, (await Registry().ResolveActiveAsync(baseline.DefinitionId))!.Version);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task PromoteEvaluated_GivenWrongDigestOrStaleIncumbent_RefusesActivation()
    {
        var root = Path.Combine(Path.GetTempPath(), "factory-lifecycle", Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = new CapabilityCatalog([new CapabilityCatalogEntry(new CapabilityId("tool.repo-read"), new CapabilityVersion("1.0.0"))]);
            var registry = new LocalAgentProfileRegistry(root, catalog, FactoryRolePack.Definitions);
            var baseline = FactoryRolePack.Profiles[0];
            var next = baseline with { Version = new AgentProfileVersion(2), ParentVersion = baseline.Version };
            var a = await registry.PublishAsync(baseline);
            var b = await registry.PublishAsync(next);
            Assert.True(a.Published);
            Assert.True(b.Published);
            Assert.True(await registry.PromoteAsync(baseline.DefinitionId, baseline.Version));
            var experiment = Fixture() with { DefinitionId = baseline.DefinitionId,
                IncumbentDigest = a.Profile!.ContentDigest, CandidateDigest = b.Profile!.ContentDigest };
            Assert.False(await registry.PromoteEvaluatedAsync(experiment)); // no pre-registered protocol
            Assert.True(await registry.FreezeEvaluationProtocolAsync(Protocol(experiment)));
            Assert.False(await registry.PromoteEvaluatedAsync(experiment with { CandidateDigest = "wrong" }));
            Assert.Equal(baseline.Version, (await registry.ResolveActiveAsync(baseline.DefinitionId))!.Version);
            Assert.True(await registry.PromoteEvaluatedAsync(experiment));
            Assert.Equal(next.Version, (await registry.ResolveActiveAsync(baseline.DefinitionId))!.Version);
            Assert.False(await registry.PromoteEvaluatedAsync(experiment));
            Assert.Single(Directory.EnumerateFiles(Path.Combine(root, "active", "evaluations"), "*.json"));
            Assert.True(await registry.RollBackAsync(baseline.DefinitionId));
            Assert.Equal(baseline.Version, (await registry.ResolveActiveAsync(baseline.DefinitionId))!.Version);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task PromoteEvaluated_GivenSelfSelectedSubsetOfFrozenCorpus_RefusesActivation()
    {
        var root = Path.Combine(Path.GetTempPath(), "factory-protocol", Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = new CapabilityCatalog([new CapabilityCatalogEntry(new CapabilityId("tool.repo-read"), new CapabilityVersion("1.0.0"))]);
            LocalAgentProfileRegistry Registry() => new(root, catalog, FactoryRolePack.Definitions);
            var registry = Registry();
            var baseline = FactoryRolePack.Profiles[0];
            var next = baseline with { Version = new AgentProfileVersion(2), ParentVersion = baseline.Version };
            var a = await registry.PublishAsync(baseline);
            var b = await registry.PublishAsync(next);
            Assert.True(await registry.PromoteAsync(baseline.DefinitionId, baseline.Version));
            var subset = Fixture() with { DefinitionId = baseline.DefinitionId,
                IncumbentDigest = a.Profile!.ContentDigest, CandidateDigest = b.Profile!.ContentDigest };
            var fullProtocol = Protocol(subset) with { ExpectedCaseIds = [.. subset.ExpectedCaseIds, "case-4"] };
            Assert.True(await registry.FreezeEvaluationProtocolAsync(fullProtocol));
            Assert.True(await Registry().FreezeEvaluationProtocolAsync(fullProtocol with
                { ExpectedCaseIds = fullProtocol.ExpectedCaseIds.Reverse().ToArray() }));
            Assert.False(await Registry().FreezeEvaluationProtocolAsync(Protocol(subset)));
            Assert.Equal(LifecycleEvaluator.Eligible, new LifecycleEvaluator().Evaluate(subset).Outcome);
            Assert.False(await Registry().PromoteEvaluatedAsync(subset));
            Assert.Equal(baseline.Version, (await Registry().ResolveActiveAsync(baseline.DefinitionId))!.Version);

            var fourth = subset.Pairs[0] with { CaseId = "case-4",
                Incumbent = subset.Pairs[0].Incumbent with { EvidenceRef = "before:4" },
                Candidate = subset.Pairs[0].Candidate with { EvidenceRef = "after:4" } };
            var full = subset with { ExpectedCaseIds = fullProtocol.ExpectedCaseIds, Pairs = [.. subset.Pairs, fourth] };
            Assert.True(await Registry().PromoteEvaluatedAsync(full));
            Assert.Equal(next.Version, (await Registry().ResolveActiveAsync(baseline.DefinitionId))!.Version);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResolveActive_GivenMissingOrChangedFrozenProtocol_RefusesRecovery(bool delete)
    {
        var root = Path.Combine(Path.GetTempPath(), "factory-protocol", Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = new CapabilityCatalog([new CapabilityCatalogEntry(new CapabilityId("tool.repo-read"), new CapabilityVersion("1.0.0"))]);
            LocalAgentProfileRegistry Registry() => new(root, catalog, FactoryRolePack.Definitions);
            var registry = Registry();
            var baseline = FactoryRolePack.Profiles[0];
            var next = baseline with { Version = new AgentProfileVersion(2), ParentVersion = baseline.Version };
            var a = await registry.PublishAsync(baseline);
            var b = await registry.PublishAsync(next);
            Assert.True(await registry.PromoteAsync(baseline.DefinitionId, baseline.Version));
            var experiment = Fixture() with { DefinitionId = baseline.DefinitionId,
                IncumbentDigest = a.Profile!.ContentDigest, CandidateDigest = b.Profile!.ContentDigest };
            Assert.True(await registry.FreezeEvaluationProtocolAsync(Protocol(experiment)));
            Assert.True(await registry.PromoteEvaluatedAsync(experiment));
            var protocolPath = Directory.GetFiles(Path.Combine(root, "evaluation-protocols"), "*.json").Single();
            if (delete) File.Delete(protocolPath);
            else await File.AppendAllTextAsync(protocolPath, " ");
            await Assert.ThrowsAsync<InvalidDataException>(() => Registry().ResolveActiveAsync(baseline.DefinitionId).AsTask());
            Assert.True(await Registry().RollBackAsync(baseline.DefinitionId));
            Assert.Equal(baseline.Version, (await Registry().ResolveActiveAsync(baseline.DefinitionId))!.Version);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task PromoteEvaluated_GivenRejectedFinalSubmission_RequiresNewExperimentForChangedEvidence()
    {
        var root = Path.Combine(Path.GetTempPath(), "factory-result", Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = new CapabilityCatalog([new CapabilityCatalogEntry(new CapabilityId("tool.repo-read"), new CapabilityVersion("1.0.0"))]);
            LocalAgentProfileRegistry Registry() => new(root, catalog, FactoryRolePack.Definitions);
            var registry = Registry();
            var baseline = FactoryRolePack.Profiles[0];
            var next = baseline with { Version = new AgentProfileVersion(2), ParentVersion = baseline.Version };
            var a = await registry.PublishAsync(baseline);
            var b = await registry.PublishAsync(next);
            Assert.True(await registry.PromoteAsync(baseline.DefinitionId, baseline.Version));
            var experiment = Fixture() with { DefinitionId = baseline.DefinitionId,
                IncumbentDigest = a.Profile!.ContentDigest, CandidateDigest = b.Profile!.ContentDigest };
            Assert.True(await registry.FreezeEvaluationProtocolAsync(Protocol(experiment)));
            var pair = experiment.Pairs[0];
            var rejected = experiment with { Pairs = [pair with
                { Candidate = pair.Candidate with { Gates = Gates with { Security = false } } },
                .. experiment.Pairs.Skip(1)] };
            Assert.False(await registry.PromoteEvaluatedAsync(rejected));
            var path = Directory.GetFiles(Path.Combine(root, "evaluation-results"), "*.json").Single();
            var evidence = await File.ReadAllBytesAsync(path);
            Assert.Contains(AgentEvolutionEvaluator.HardGateRegression, System.Text.Encoding.UTF8.GetString(evidence));
            Assert.False(await Registry().PromoteEvaluatedAsync(experiment));
            Assert.Equal(evidence, await File.ReadAllBytesAsync(path));
            Assert.Equal(baseline.Version, (await Registry().ResolveActiveAsync(baseline.DefinitionId))!.Version);

            var fresh = experiment with { ExperimentId = "fresh" };
            Assert.True(await Registry().FreezeEvaluationProtocolAsync(Protocol(fresh)));
            Assert.True(await Registry().PromoteEvaluatedAsync(fresh));
            Assert.Equal(2, Directory.GetFiles(Path.Combine(root, "evaluation-results"), "*.json").Length);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task PromoteEvaluated_GivenRollback_RefusesRewrittenResultButAllowsIdenticalReplay()
    {
        var root = Path.Combine(Path.GetTempPath(), "factory-result", Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = new CapabilityCatalog([new CapabilityCatalogEntry(new CapabilityId("tool.repo-read"), new CapabilityVersion("1.0.0"))]);
            LocalAgentProfileRegistry Registry() => new(root, catalog, FactoryRolePack.Definitions);
            var registry = Registry();
            var baseline = FactoryRolePack.Profiles[0];
            var next = baseline with { Version = new AgentProfileVersion(2), ParentVersion = baseline.Version };
            var a = await registry.PublishAsync(baseline);
            var b = await registry.PublishAsync(next);
            Assert.True(await registry.PromoteAsync(baseline.DefinitionId, baseline.Version));
            var experiment = Fixture() with { DefinitionId = baseline.DefinitionId,
                IncumbentDigest = a.Profile!.ContentDigest, CandidateDigest = b.Profile!.ContentDigest };
            Assert.True(await registry.FreezeEvaluationProtocolAsync(Protocol(experiment)));
            Assert.True(await registry.PromoteEvaluatedAsync(experiment));
            Assert.True(await Registry().RollBackAsync(baseline.DefinitionId));
            var pair = experiment.Pairs[0];
            var changed = experiment with { Pairs = [pair with
                { Candidate = pair.Candidate with { Delivery = new(5, 1) } }, .. experiment.Pairs.Skip(1)] };
            Assert.Equal(LifecycleEvaluator.Eligible, new LifecycleEvaluator().Evaluate(changed).Outcome);
            Assert.False(await Registry().PromoteEvaluatedAsync(changed));
            Assert.Equal(baseline.Version, (await Registry().ResolveActiveAsync(baseline.DefinitionId))!.Version);
            Assert.True(await Registry().PromoteEvaluatedAsync(experiment with
                { ExpectedCaseIds = experiment.ExpectedCaseIds.Reverse().ToArray(),
                    Pairs = experiment.Pairs.Reverse().ToArray() }));
            Assert.Equal(next.Version, (await Registry().ResolveActiveAsync(baseline.DefinitionId))!.Version);
            Assert.Single(Directory.GetFiles(Path.Combine(root, "active", "evaluations"), "*.json"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResolveActive_GivenMissingOrChangedFinalizedResult_RefusesRecovery(bool delete)
    {
        var root = Path.Combine(Path.GetTempPath(), "factory-result", Guid.NewGuid().ToString("N"));
        try
        {
            var catalog = new CapabilityCatalog([new CapabilityCatalogEntry(new CapabilityId("tool.repo-read"), new CapabilityVersion("1.0.0"))]);
            LocalAgentProfileRegistry Registry() => new(root, catalog, FactoryRolePack.Definitions);
            var registry = Registry();
            var baseline = FactoryRolePack.Profiles[0];
            var next = baseline with { Version = new AgentProfileVersion(2), ParentVersion = baseline.Version };
            var a = await registry.PublishAsync(baseline);
            var b = await registry.PublishAsync(next);
            Assert.True(await registry.PromoteAsync(baseline.DefinitionId, baseline.Version));
            var experiment = Fixture() with { DefinitionId = baseline.DefinitionId,
                IncumbentDigest = a.Profile!.ContentDigest, CandidateDigest = b.Profile!.ContentDigest };
            Assert.True(await registry.FreezeEvaluationProtocolAsync(Protocol(experiment)));
            Assert.True(await registry.PromoteEvaluatedAsync(experiment));
            var path = Directory.GetFiles(Path.Combine(root, "evaluation-results"), "*.json").Single();
            if (delete) File.Delete(path);
            else await File.AppendAllTextAsync(path, " ");
            await Assert.ThrowsAsync<InvalidDataException>(() => Registry().ResolveActiveAsync(baseline.DefinitionId).AsTask());
            Assert.True(await Registry().RollBackAsync(baseline.DefinitionId));
            Assert.Equal(baseline.Version, (await Registry().ResolveActiveAsync(baseline.DefinitionId))!.Version);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
