using Wip.Factory.Contracts.Work;
using Wip.Factory.Contracts.Events;
using Wip.Factory.Host.Factory;
using Xunit;

namespace Wip.Factory.Host.Tests;

public sealed class OperatorLifecycleTests
{
    private const string Requirement = """
        ---
        title: Book catalog HTTP API
        supportedClass: aspnetcore-http-net10
        ---

        Create an HTTP JSON API to add, retrieve and delete books.

        ## Acceptance expectations
        - Creating a book with title and author returns 201 and a stable identifier.
        - Retrieving the identifier returns the created title and author.
        - Deleting the identifier returns 204; retrieving it afterward returns 404.
        """;

    private static FactoryControlRoot Root(out string basePath)
    {
        basePath = Path.Combine(Path.GetTempPath(), "factory-cli-" + Guid.NewGuid().ToString("N"));
        var repository = Path.Combine(basePath, "target");
        Directory.CreateDirectory(repository);

        var (root, error) = FactoryControlRoot.Resolve(repository, Path.Combine(basePath, "control"));
        Assert.NotNull(root);
        Assert.Null(error);
        return root!;
    }

    private const string DesktopRequirement = """
        ---
        title: Desktop notes
        supportedClass: rust-desktop
        ---
        - The notes window opens.
        - Notes persist when reopened.
        """;

    private const string DesktopPlan = """
        {"schemaVersion":1,"supportedClass":"rust-desktop","desktop":[
          {"id":"AC-1","steps":["see:Notes"]},
          {"id":"AC-2","steps":["type:sample","key:enter","restart","see:sample"]}
        ]}
        """;

    [Fact]
    public async Task DesktopContract_GivenInspectedGuiPlan_FreezesOnlyExactActionsAndAssertions()
    {
        async Task<(FactoryRuntime Runtime, string Id, ContractProposal Proposal)> Submit(string json)
        {
            var root = Root(out _);
            var runtime = new FactoryRuntime(root);
            var item = await runtime.SubmitAsync(DesktopRequirement, acceptanceContractJson: json);
            Assert.True(item.Accepted, string.Join(";", item.Errors));
            await runtime.RunAsync();
            var fresh = new FactoryRuntime(root);
            var (proposal, error) = await fresh.ContractShowAsync(item.WorkItemId!);
            Assert.Null(error);
            Assert.NotNull(proposal);
            Assert.True(proposal.Executable);
            Assert.False(proposal.HasUnresolvedQuestions);
            Assert.All(proposal.Scenarios, s => Assert.Equal("desktop-gui", s.Kind));
            Assert.Contains("restart", proposal.ToJson(), StringComparison.Ordinal);
            return (fresh, item.WorkItemId!, proposal);
        }

        var first = await Submit(DesktopPlan);
        var changed = await Submit(DesktopPlan.Replace("see:sample", "see:changed", StringComparison.Ordinal));
        Assert.NotEqual(first.Proposal.ProposalDigest, changed.Proposal.ProposalDigest);
        Assert.False((await first.Runtime.ContractApproveAsync(first.Id, changed.Proposal.ProposalDigest)).Ok);
        Assert.True((await first.Runtime.ContractApproveAsync(first.Id, first.Proposal.ProposalDigest)).Ok);
        Assert.Equal(first.Proposal.ProposalDigest, Assert.Single(await first.Runtime.StatusAsync()).FrozenContractDigest);

        var (contract, _) = AcceptanceContract.Parse(DesktopPlan);
        Assert.NotNull(contract);
        Assert.Equal(contract.Digest, first.Proposal.ExecutableContractDigest);
        // Empty HTTP scenarios must never turn a GUI plan into a vacuous success.
        var result = await new AcceptanceContractRunner().RunAsync(contract, new Uri("http://127.0.0.1:1/"));
        Assert.False(result.Passed);
    }

    [Theory]
    [InlineData("see:sample", "key:enter")]
    [InlineData("AC-2", "AC-3")]
    [InlineData("type:sample", "shell:arbitrary")]
    [InlineData("key:enter", "key:win+r")]
    [InlineData("see:Notes", "see:")]
    [InlineData("see:Notes", "absent:Notes")]
    public async Task DesktopContract_GivenIncompleteOrUnsafePlan_RefusesBeforeCommit(string oldText, string replacement)
    {
        var runtime = new FactoryRuntime(Root(out _));
        var item = await runtime.SubmitAsync(DesktopRequirement,
            acceptanceContractJson: DesktopPlan.Replace(oldText, replacement, StringComparison.Ordinal));
        Assert.False(item.Accepted);
        Assert.Empty(await runtime.StatusAsync());
    }

    [Fact]
    public async Task Intake_GivenRequirementFile_CommitsWorkItemAndEmitsRequirementSubmitted()
    {
        var root = Root(out _);
        var runtime = new FactoryRuntime(root);

        var result = await runtime.SubmitAsync(Requirement);

        Assert.True(result.Accepted, string.Join(";", result.Errors));
        Assert.StartsWith("WORK-", result.WorkItemId, StringComparison.Ordinal);
        Assert.Equal("Proposed", result.State);
        Assert.StartsWith("sha256:", result.RequirementDigest, StringComparison.Ordinal);

        // The submitted event is durable and consumable by a fresh runtime over the same control root.
        var fresh = new FactoryRuntime(root);
        var statuses = await fresh.StatusAsync();
        var status = Assert.Single(statuses);
        Assert.Equal(result.WorkItemId, status.WorkItemId);
        Assert.Equal("Proposed", status.State);
        Assert.Equal(result.RequirementDigest, status.RequirementDigest);
        Assert.True(status.EventCount >= 1, $"expected at least one durable event, saw {status.EventCount}");
    }

    [Fact]
    public async Task Intake_GivenIdenticalContentTwice_IsIdempotent()
    {
        var root = Root(out _);
        var runtime = new FactoryRuntime(root);

        var first = await runtime.SubmitAsync(Requirement);
        var second = await runtime.SubmitAsync(Requirement);

        Assert.True(first.Accepted);
        Assert.True(second.Accepted);
        Assert.Equal(first.WorkItemId, second.WorkItemId);
        Assert.Single(await runtime.StatusAsync());
    }

    [Fact]
    public async Task Intake_GivenUnsupportedClassOrMissingExpectations_IsRefusedBeforeImplementation()
    {
        var root = Root(out _);
        var runtime = new FactoryRuntime(root);

        var noClass = await runtime.SubmitAsync("---\ntitle: x\n---\n\n- one expectation\n");
        Assert.False(noClass.Accepted);
        Assert.Contains(noClass.Errors, static e => e.StartsWith(RequirementDocument.UnsupportedClassCategory, StringComparison.Ordinal));

        var noExpectations = await runtime.SubmitAsync("---\ntitle: x\nsupportedClass: aspnetcore-http-net10\n---\n\nJust prose.\n");
        Assert.False(noExpectations.Accepted);
        Assert.Contains(noExpectations.Errors, static e => e == RequirementDocument.NoExpectationsCategory);

        // A refused submission leaves no work item behind.
        Assert.Empty(await runtime.StatusAsync());
    }

    [Fact]
    public async Task Intake_GivenRustDesktopRequirement_RecordsNonExecutableProposalAndRefusesApproval()
    {
        var root = Root(out _);
        var runtime = new FactoryRuntime(root);
        const string requirement = """
            ---
            title: Desktop task manager
            supportedClass: rust-desktop
            ---
            - Create and delete tasks through the graphical interface.
            - Preserve data on restart.
            """;
        var submit = await runtime.SubmitAsync(requirement);
        Assert.True(submit.Accepted, string.Join(";", submit.Errors));
        Assert.Equal("Proposed", submit.State);
        await runtime.RunAsync();
        var (proposal, error) = await runtime.ContractShowAsync(submit.WorkItemId!);
        Assert.Null(error);
        Assert.NotNull(proposal);
        Assert.Equal(SupportedAppClass.RustDesktop, proposal!.SupportedClassId);
        Assert.False(proposal.Executable);
        Assert.Equal(2, proposal.UnresolvedQuestions!.Count);
        Assert.All(proposal.Scenarios, scenario => Assert.Equal("pending-desktop-form", scenario.Kind));
        var refusal = await runtime.ContractApproveAsync(submit.WorkItemId!, proposal.ProposalDigest);
        Assert.False(refusal.Ok);
        Assert.Equal("executable-desktop-contract-required", refusal.Error);
        Assert.Equal("Proposed", Assert.Single(await new FactoryRuntime(root).StatusAsync()).State);
    }

    [Fact]
    public async Task Intake_GivenHttpContractForRustDesktop_RefusesBeforeCreatingWorkItem()
    {
        var runtime = new FactoryRuntime(Root(out _));
        const string requirement = """
            ---
            title: Desktop task manager
            supportedClass: rust-desktop
            ---
            - Create a task in the GUI.
            """;
        const string httpContract = """
            {"schemaVersion":1,"supportedClass":"aspnetcore-http-net10","scenarios":[{"id":"AC-1","method":"GET","path":"/","expect":{"status":200}}]}
            """;
        var submit = await runtime.SubmitAsync(requirement, acceptanceContractJson: httpContract);
        Assert.False(submit.Accepted);
        Assert.Contains("acceptance-contract-class-mismatch", submit.Errors);
        Assert.Empty(await runtime.StatusAsync());
    }

    [Fact]
    public async Task Lifecycle_GivenContractProposal_RecordsWithoutStateTransition()
    {
        var root = Root(out _);
        var runtime = new FactoryRuntime(root);

        var submit = await runtime.SubmitAsync(Requirement);
        await runtime.RunAsync();

        var status = Assert.Single(await runtime.StatusAsync());
        Assert.Equal("Proposed", status.State);            // no transition
        Assert.True(status.Version > WorkItemSnapshot.MinimumVersion); // facts still committed
        Assert.NotNull(status.ProposalDigest);

        var (proposal, error) = await runtime.ContractShowAsync(submit.WorkItemId!);
        Assert.Null(error);
        Assert.NotNull(proposal);
        Assert.Equal(3, proposal!.Scenarios.Count);
        Assert.Equal("AC-1", proposal.Scenarios[0].Id);
        // The proposal is not yet an executable oracle, and says so rather than pretending.
        Assert.False(proposal.Executable);
    }

    [Fact]
    public async Task Lifecycle_GivenContractApproved_TransitionsProposedToRequirementsAligned()
    {
        var root = Root(out _);
        var runtime = new FactoryRuntime(root);

        var submit = await runtime.SubmitAsync(Requirement);
        await runtime.RunAsync();

        var (proposal, _) = await runtime.ContractShowAsync(submit.WorkItemId!);
        Assert.NotNull(proposal);

        var approved = await runtime.ContractApproveAsync(submit.WorkItemId!, proposal!.ProposalDigest);
        Assert.True(approved.Ok, approved.Error);

        // Exactly one pass: this advances to RequirementsAligned and no further.
        await runtime.RunAsync(1);

        // A fresh process reads the advanced state from durable storage only.
        var fresh = await new FactoryRuntime(root).StatusAsync();
        var status = Assert.Single(fresh);
        Assert.Equal("RequirementsAligned", status.State);
        Assert.Equal(proposal.ProposalDigest, status.FrozenContractDigest);
    }

    [Fact]
    public async Task Lifecycle_GivenWrongContractDigest_RefusesApproval()
    {
        var root = Root(out _);
        var runtime = new FactoryRuntime(root);

        var submit = await runtime.SubmitAsync(Requirement);
        await runtime.RunAsync();

        var (wrong, error) = await runtime.ContractApproveAsync(submit.WorkItemId!, "sha256:0000");
        Assert.False(wrong);
        Assert.Equal("contract-digest-mismatch", error);

        var status = Assert.Single(await runtime.StatusAsync());
        Assert.Equal("Proposed", status.State);
    }

    [Fact]
    public async Task Withdraw_GivenUnapprovedProposalAndOperatorEvidence_CancelsWithoutProduction()
    {
        var root = Root(out var basePath);
        try
        {
            var runner = new CountingRunner();
            var runtime = new FactoryRuntime(root, runner);
            var submitted = await runtime.SubmitAsync(Requirement);
            await runtime.RunAsync();
            var id = submitted.WorkItemId!;
            var (proposal, _) = await runtime.ContractShowAsync(id);
            Assert.NotNull(proposal);
            var output = new StringWriter();
            var error = new StringWriter();
            var exit = await FactoryCli.ExecuteAsync(
                ["factory", "contract", "withdraw", "--work-item", id, "--digest", proposal!.ProposalDigest,
                 "--reason", "Existing service meets the need", "--evidence", "operator:existing-service-check",
                 "--repo", root.TargetRepository, "--control-root", root.Root], output, error);
            Assert.Equal(FactoryCli.Ok, exit);
            Assert.Contains("not delivered or accepted", output.ToString());

            var fresh = new FactoryRuntime(root, runner);
            Assert.True((await fresh.WithdrawRequirementAsync(id, proposal.ProposalDigest,
                "Existing service meets the need", "operator:existing-service-check")).Ok);
            Assert.False((await fresh.WithdrawRequirementAsync(id, proposal.ProposalDigest,
                "changed reason", "operator:existing-service-check")).Ok);
            Assert.False((await fresh.ContractApproveAsync(id, proposal.ProposalDigest)).Ok);
            await fresh.RunAsync();
            var status = Assert.Single(await fresh.StatusAsync());
            Assert.Equal("Cancelled", status.State);
            Assert.Equal("Existing service meets the need", status.WithdrawalReason);
            Assert.Null(status.FrozenContractDigest);
            var events = await fresh.EventsAsync(id);
            var withdrawal = Assert.Single(events, e => e.Type == OperatorEvents.RequirementWithdrawn);
            Assert.Equal(proposal.RequirementDigest, withdrawal.Data["requirementDigest"]);
            Assert.Equal("operator:existing-service-check", withdrawal.Data["evidenceRef"]);
            Assert.DoesNotContain(events, e => e.Type == FactoryEventTypes.ContractApproved ||
                e.Type == OperatorEvents.ImplementationRequested || e.Type == OperatorEvents.ReleaseCompleted);
            Assert.Equal(0, runner.Calls);
        }
        finally { Directory.Delete(basePath, true); }
    }

    [Fact]
    public async Task Withdraw_GivenWrongDigestMissingEvidenceOrAlreadyApproved_Refuses()
    {
        var root = Root(out var basePath);
        try
        {
            var runtime = new FactoryRuntime(root);
            var submitted = await runtime.SubmitAsync(Requirement);
            await runtime.RunAsync();
            var id = submitted.WorkItemId!;
            var (proposal, _) = await runtime.ContractShowAsync(id);
            Assert.NotNull(proposal);
            Assert.False((await runtime.WithdrawRequirementAsync(id, "wrong", "reason", "evidence")).Ok);
            Assert.False((await runtime.WithdrawRequirementAsync(id, proposal!.ProposalDigest, "reason", "")).Ok);
            Assert.True((await runtime.ContractApproveAsync(id, proposal.ProposalDigest)).Ok);
            // Approval is still queued; the snapshot alone would incorrectly permit withdrawal.
            Assert.Equal("Proposed", Assert.Single(await runtime.StatusAsync()).State);
            Assert.False((await runtime.WithdrawRequirementAsync(id, proposal.ProposalDigest, "reason", "evidence")).Ok);
            Assert.DoesNotContain(await runtime.EventsAsync(id), e => e.Type == OperatorEvents.RequirementWithdrawn);
        }
        finally { Directory.Delete(basePath, true); }
    }

    [Fact]
    public async Task Withdraw_GivenConcurrentApprovalFromAnotherRuntime_CommitsOnlyOneDisposition()
    {
        var root = Root(out var basePath);
        try
        {
            var runtime = new FactoryRuntime(root);
            var submitted = await runtime.SubmitAsync(Requirement);
            await runtime.RunAsync();
            var id = submitted.WorkItemId!;
            var (proposal, _) = await runtime.ContractShowAsync(id);
            Assert.NotNull(proposal);
            var other = new FactoryRuntime(root);
            var results = await Task.WhenAll(
                runtime.ContractApproveAsync(id, proposal!.ProposalDigest).AsTask(),
                other.WithdrawRequirementAsync(id, proposal.ProposalDigest, "reason", "operator:decision").AsTask());
            Assert.Single(results, result => result.Ok);
            var events = await new FactoryRuntime(root).EventsAsync(id);
            Assert.Single(events, e => e.Type == FactoryEventTypes.ContractApproved || e.Type == OperatorEvents.RequirementWithdrawn);
        }
        finally { Directory.Delete(basePath, true); }
    }

    private sealed class CountingRunner : IImplementationStageRunner
    {
        public int Calls { get; private set; }

        public ValueTask<ImplementationOutcome> RunAsync(ImplementationRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return ValueTask.FromResult(ImplementationOutcome.Failed("unexpected-implementation"));
        }
    }

    [Fact]
    public async Task Host_GivenControlRootInsideTarget_RefusesToStart()
    {
        var repository = Path.Combine(Path.GetTempPath(), "factory-inside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(repository);

        var (root, error) = FactoryControlRoot.Resolve(repository, Path.Combine(repository, ".factory"));

        Assert.Null(root);
        Assert.Contains(FactoryControlRoot.InsideTargetCategory, error, StringComparison.Ordinal);
    }
}
