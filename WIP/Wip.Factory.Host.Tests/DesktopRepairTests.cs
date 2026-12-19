using Wip.Factory.Host.Factory;
using Wip.Factory.Contracts.Telemetry;
using Wip.Factory.Wip.Governance;
using Wip.Factory.Wip.Fanout;
using Wip.Factory.Wip.Isolation;
using Xunit;

namespace Wip.Factory.Host.Tests;

public sealed class DesktopRepairTests
{
    // The observation boundaries mirror the failing keyboard transition in run 49872246398.
    private static readonly AcceptanceContract Contract = new(1, SupportedAppClass.RustDesktop, [])
    {
        Desktop =
        [
            new("AC-1", ["see:Tasks"]),
            new("AC-2", [
                "key:ctrl+n", "type:orchard", "key:tab", "type:garden", "key:tab", "type:2031-04-22",
                "key:tab", "type:high", "key:enter", "see:orchard",
                "key:ctrl+e", "key:ctrl+a", "type:harvest", "key:enter", "absent:orchard", "see:harvest",
                "key:space", "key:ctrl+3", "see:harvest", "key:ctrl+2", "absent:harvest", "see:Tasks"
            ])
        ]
    };

    private static ReviewCheckExecution Mismatch(char revision, int step = 18, char? frame = null,
        string platform = "Win32NT", string scenario = "AC-2", AcceptanceContract? contract = null)
    {
        var subject = (contract ?? Contract).Digest;
        var binary = ReviewEvidence.Digest("binary-" + revision);
        var screenshot = ReviewEvidence.Digest("frame-" + (frame ?? revision));
        var ocr = ReviewEvidence.Digest("ocr-" + (frame ?? revision));
        var detail = $"scenarios=desktop=fail;platform={platform};failures=desktop:desktop-driver-failed:"
            + $"cause=desktop-observation-mismatch;scenario={scenario};step={step};"
            + $@"binary={binary};frame={screenshot};ocr={ocr};evidence=C:\Temp\factory-gui-{revision}";
        return ReviewEvidence.Failed(ReviewCheckKind.RequirementCoverage, "contract.desktop-gui",
            "desktop-contract-runner", new string(revision, 40), ReviewPolicy.CoveragePolicy, detail,
            artifactDigest: ReviewEvidence.Digest(subject + "|" + detail + "|"), subjectDigest: subject);
    }

    [Fact]
    public void ObservedInputs_GivenEditedTitleWithoutPreservedFields_TracesHydrationOnlyForBoundEdit()
    {
        var dir = Directory.CreateTempSubdirectory("factory-gui-");
        try
        {
            string path = Path.Combine(dir.FullName, "AC-2-21.txt");
            string Inspect(string text, string[]? before)
            {
                File.WriteAllText(path, text);
                return DesktopRepair.ObservedInputs(dir.FullName, "AC-2", 21, ReviewEvidence.Digest(text)[7..],
                    ["renamed"], ["absent:old", "see:renamed", "see:alpha", "see:2031-01-01", "see:high"], 12, before);
            }
            string[] previous = ["see:old", "see:alpha", "see:2031-01-01", "see:high"];
            var signal = Inspect("renamed low private-marker", previous);
            Assert.Contains("3 previously matched unchanged fields", signal);
            Assert.DoesNotContain("private-marker", signal);
            Assert.DoesNotContain("check initial focus", signal);
            Assert.DoesNotContain("unchanged fields", Inspect("renamed", null));
            Assert.DoesNotContain("unchanged fields", Inspect("old low", previous));
            Assert.DoesNotContain("unchanged fields", Inspect("renamed alpha high", previous));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void LayoutHint_GivenUndersizedButton_DiagnosesOverlapWithoutCopyingLabel()
    {
        const string row = "let toggle = Button::new(LIST_X + 40, y + 16, 24, 24, Some(\"Not done\"));";
        string hint = RealModelImplementationRunner.NarrowButtonHint(row);
        Assert.Contains("8 label characters in a 24px button", hint);
        Assert.DoesNotContain("Not done", hint);
        Assert.Empty(RealModelImplementationRunner.NarrowButtonHint(row.Replace("24, 24", "112, 24")));
        Assert.Empty(RealModelImplementationRunner.NarrowButtonHint("// " + row));
    }

    [Fact]
    public void DriverFailure_GivenStackOverflow_RequiresExactBoundStartupEvidence()
    {
        var dir = Directory.CreateTempSubdirectory("factory-gui-");
        try
        {
            string At(string name) => Path.Combine(dir.FullName, name);
            const string message = "\nthread 'main' (1148) has overflowed its stack\n";
            var hash = AcceptanceContract.DigestOf(message)[7..];
            File.WriteAllText(At("candidate-stderr-0.log"), message);
            File.WriteAllText(At("candidate-exit-0.json"), System.Text.Json.JsonSerializer.Serialize(
                new { exitCode = 3221225725L, stderrSha256 = hash }));
            string Classify() => DesktopContractRunner.DriverFailure(dir.FullName);
            const string expected = "cause=windows-startup-stack-overflow";
            Assert.DoesNotContain(expected, Classify());
            File.WriteAllText(At("driver.log"), $"RuntimeError: desktop-process-exited:3221225725:stderr-sha256={hash}\n");
            Assert.Contains(expected, Classify());
            File.WriteAllText(At("AC-1-0.png"), "late");
            Assert.DoesNotContain(expected, Classify());
            File.Delete(At("AC-1-0.png"));
            File.AppendAllText(At("candidate-stderr-0.log"), "changed");
            Assert.DoesNotContain(expected, Classify());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Replay_GivenPreviouslyRejectedTransition_ProjectsActionsOnlyForIdenticalContract()
    {
        var script = new global::Wip.Factory.Blackboard.CaseReplay(Contract.Digest[7..], "dispatch",
            "AC-2", 9, "observation-mismatch", new string('c', 64), "recovered");
        var actions = FactoryRetrospective.Replay(script, Contract);
        Assert.Equal("key:ctrl+n -> type -> key:tab -> type -> key:tab -> type -> key:tab -> type -> key:enter", actions);
        Assert.Null(FactoryRetrospective.Replay(script with { Step = 8 }, Contract));
        Assert.Null(FactoryRetrospective.Replay(script with { Contract = new string('d', 64) }, Contract));
        Assert.Null(FactoryRetrospective.Replay(script with { Cause = "close-timeout" }, Contract));
    }

    [Fact]
    public void DriverFailure_GivenTimeout_RequiresMatchedPrefixAndCloseBoundary()
    {
        var directory = Directory.CreateTempSubdirectory("factory-gui-");
        try
        {
            string FileAt(string name) => Path.Combine(directory.FullName, name);
            var hash = new string('a', 64);
            File.WriteAllText(FileAt("driver.log"), "RuntimeError: desktop-close-timeout\n");
            File.WriteAllBytes(FileAt("AC-1-0.png"), [137, 80, 78, 71, 13, 10, 26, 10]);
            File.WriteAllText(FileAt("AC-1-0.txt"), "tasks");
            string Classify(AcceptanceContract plan)
            {
                File.WriteAllText(FileAt("identity.json"), System.Text.Json.JsonSerializer.Serialize(
                    new { contractDigest = plan.Digest, sha256 = hash }));
                return DesktopContractRunner.DriverFailure(directory.FullName, plan, hash);
            }
            var plan = Contract with { Desktop = [new("AC-1", ["see:Tasks"]), new("AC-2", ["restart", "see:Tasks"])] };
            Assert.Contains("cause=desktop-close-timeout;scenario=AC-1;step=0;", Classify(plan));
            Assert.DoesNotContain("cause=", Classify(Contract));
            File.WriteAllText(FileAt("AC-1-0.txt"), "unmatched");
            Assert.DoesNotContain("cause=", Classify(plan));
            File.WriteAllText(FileAt("driver.log"), "RuntimeError: desktop-observation-mismatch\n");
            Assert.Contains("cause=desktop-observation-mismatch;", Classify(plan));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void Identify_AfterEmptyView_TracesInheritedFocusOnlyForListCommands()
    {
        var plan = Contract with { Desktop = [new("AC-2", [
            "see:Tasks", "key:ctrl+2", "absent:item", "see:Tasks",
            "key:ctrl+3", "key:space", "key:ctrl+2", "see:item"
        ])] };
        var failure = Mismatch('a', 7, contract: plan);
        var repair = Assert.IsType<DesktopRepair>(DesktopRepair.Identify(plan, failure.ReviewedSha, [failure]));
        Assert.Contains("previous view [key:ctrl+2]", repair.Transition);
        Assert.Contains("dispatch guards", repair.Transition);
        var earlier = Mismatch('b', 3, contract: plan);
        Assert.DoesNotContain("dispatch guards",
            Assert.IsType<DesktopRepair>(DesktopRepair.Identify(plan, earlier.ReviewedSha, [earlier])).Transition);
    }

    [Fact]
    public void Identify_GivenSevenRejectedRevisions_ChangesDiagnosticsDespiteDifferentBinariesAndScreens()
    {
        ReviewCheckExecution[] history =
        [
            Mismatch('1'), Mismatch('2'), Mismatch('3'), Mismatch('4', frame: '3'),
            Mismatch('5'), Mismatch('6', frame: '5'), Mismatch('7', frame: '5')
        ];
        string[] strategies = ["transition", "input-routing", "state-invariants", "revision-differential", "rendering-audit"];
        string? previous = null;
        for (var i = 0; i < history.Length; ++i)
        {
            var repair = Assert.IsType<DesktopRepair>(
                DesktopRepair.Identify(Contract, history[i].ReviewedSha, history[..(i + 1)]));
            Assert.Equal(i + 1, repair.Occurrences);
            Assert.Equal(i is 3 or 5 or 6, repair.SameFrame);
            if (i < strategies.Length) Assert.Equal(strategies[i], repair.Strategy);
            Assert.NotEqual(previous, repair.Strategy);
            previous = repair.Strategy;
        }
    }

    [Fact]
    public void Identify_GivenBatchedScreenChecks_PreservesPreviousObservationActionsAndFailedGroup()
    {
        var first = Mismatch('a');
        var repair = Assert.IsType<DesktopRepair>(DesktopRepair.Identify(Contract, first.ReviewedSha, [first]));
        Assert.Matches(@"(?s)absent:orchard.*see:harvest.*key:space.*key:ctrl\+3.*see:harvest", repair.Transition);

        var next = Mismatch('b', step: 21);
        var progress = Assert.IsType<DesktopRepair>(DesktopRepair.Identify(Contract, next.ReviewedSha, [first, next]));
        Assert.Equal(1, progress.Occurrences);
        Assert.Matches(@"(?s)see:harvest.*key:ctrl\+2.*absent:harvest.*see:Tasks", progress.Transition);
    }

    [Fact]
    public void Identify_GivenEarlierScenarioRegression_UsesLaterScenarioWithoutCountingItAsARepeat()
    {
        var first = Mismatch('a', 0, scenario: "AC-1");
        var later = Mismatch('b', 21);
        var current = Mismatch('c', 0, scenario: "AC-1");
        var repair = Assert.IsType<DesktopRepair>(DesktopRepair.Identify(Contract, current.ReviewedSha, [first, later, current]));
        Assert.Equal(2, repair.Occurrences);
        Assert.Equal(later.ReviewedSha, repair.PassedPrefixSha);
        Assert.Contains("step 21 in AC-2", repair.Brief);
        Assert.Equal("revision-differential", repair.Strategy);
        Assert.Equal("rendering-audit", (repair with { PassedPrefixSha = null, SameFrame = true, Transition = "" }).Strategy);
        Assert.Equal("state-invariants", (repair with { PassedPrefixSha = null, Transition = "previously matched unchanged fields" }).Strategy);
        Assert.DoesNotContain(RealModelImplementationRunner.NativeRepairTools(), tool => tool.Name == "factory.tool.list-files");
    }

    [Fact]
    public void Identify_GivenRegression_UsesLatestLaterGroupWithoutResettingStagnation()
    {
        var current = Mismatch('d', step: 18);
        var later = Mismatch('c', step: 21);
        ReviewCheckExecution[] history =
        [
            Mismatch('a'), Mismatch('b', step: 21), later, Mismatch('e', step: 21, platform: "Unix"),
            Mismatch('f', step: 20), current
        ];
        var repair = Assert.IsType<DesktopRepair>(DesktopRepair.Identify(Contract, current.ReviewedSha, history));
        Assert.Equal(2, repair.Occurrences);
        Assert.Equal(new string('a', 40), repair.PreviousSha);
        Assert.Equal(later.ReviewedSha, repair.PassedPrefixSha);
        Assert.Contains("before failing step 21", repair.Brief);
    }

    [Fact]
    public void Identify_GivenInterleavedFailures_CountsOnlyDistinctRevisionsOfTheSameBehavior()
    {
        var first = Mismatch('a');
        var current = Mismatch('b');
        var changed = Contract with { Desktop = [new("AC-1", ["see:Changed"]), Contract.Desktop![1]] };
        var otherCheck = ReviewEvidence.Failed(ReviewCheckKind.Validation, "validation.build+regressions",
            "cargo-release-locked+existing-regression-suite", new string('c', 40), ReviewPolicy.ValidationPolicy, "build=failed");
        ReviewCheckExecution[] history =
        [
            first, Mismatch('a', frame: 'd'), otherCheck, Mismatch('d', step: 15), Mismatch('e', platform: "Unix"),
            Mismatch('f', contract: changed), Mismatch('1', scenario: "AC-1", step: 0), current, current
        ];
        var repair = Assert.IsType<DesktopRepair>(DesktopRepair.Identify(Contract, current.ReviewedSha, history));
        Assert.Equal(2, repair.Occurrences);
        Assert.Equal("input-routing", repair.Strategy);
        Assert.Null(DesktopRepair.Identify(Contract, first.ReviewedSha, history));
    }

    [Theory]
    [InlineData(14)] // first check in a group, no independent capture
    [InlineData(16)] // input rather than an observation
    [InlineData(22)] // beyond the frozen plan
    public void Identify_GivenInvalidStepWithMatchingDigest_RejectsIt(int step)
    {
        var row = Mismatch('a', step);
        Assert.Null(DesktopRepair.Identify(Contract, row.ReviewedSha, [row]));
    }

    [Fact]
    public void Identify_GivenInvalidCurrentCoverage_DoesNotReuseAnOlderRejection()
    {
        var first = Mismatch('a');
        var latest = Mismatch('b');
        ReviewCheckExecution[] invalid =
        [
            latest with { ArtifactDigest = ReviewEvidence.Digest("unrelated") },
            latest with { SubjectDigest = ReviewEvidence.Digest("other contract") },
            latest with { Detail = Mismatch('c', step: 15).Detail },
            latest with { Outcome = ReviewCheckExecution.PassedOutcome },
            latest with { ExecutedBy = "another-driver" },
            Mismatch('b', scenario: "AC-9")
        ];
        foreach (var row in invalid)
            Assert.Null(DesktopRepair.Identify(Contract, row.ReviewedSha, [first, latest, row]));
    }

    [Fact]
    public void ReadHistoryFor_GivenReopenedJournal_IsolatesWorkItemsAndKeepsLatestReviewSemantics()
    {
        var directory = Directory.CreateTempSubdirectory("factory-desktop-repair-");
        try
        {
            var path = Path.Combine(directory.FullName, "review-evidence.log");
            var store = new ReviewEvidenceStore(path);
            var first = Mismatch('a');
            var last = Mismatch('b');
            store.Append("work-A", [first]);
            store.Append("work-B", [Mismatch('c')]);
            store.Append("work-A", [last]);

            var reopened = new ReviewEvidenceStore(path);
            var history = reopened.ReadHistoryFor("work-A");
            Assert.Equal(new[] { first.ReviewedSha, last.ReviewedSha }, history.Select(row => row.ReviewedSha));
            Assert.Equal(last.ReviewedSha, Assert.Single(reopened.ReadFor("work-A")).ReviewedSha);
            var repair = Assert.IsType<DesktopRepair>(DesktopRepair.Identify(Contract, last.ReviewedSha, history));
            Assert.Equal(2, repair.Occurrences);
            Assert.Single(reopened.ReadHistoryFor("work-B"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task InspectAsync_GivenThinMain_InspectsRedactedModulesBeyondSearchCutoff()
    {
        var root = Directory.CreateTempSubdirectory("factory-desktop-inspect-");
        try
        {
            var src = root.CreateSubdirectory("src");
            File.WriteAllText(Path.Combine(src.FullName, "main.rs"), "mod ui;\nmod input_contract;\nfn main() {}");
            File.WriteAllText(Path.Combine(src.FullName, "ui.rs"), "fn refresh() { list.show(); } // private-value");
            File.WriteAllText(Path.Combine(src.FullName, "input_contract.rs"), "fn owns_space() {}");
            File.WriteAllText(Path.Combine(src.FullName, "unrelated.rs"), "fn unrelated_content() {}");
            var item = Mismatch('b');
            var repair = Assert.IsType<DesktopRepair>(DesktopRepair.Identify(Contract, item.ReviewedSha, [Mismatch('a'), item]));
            var evidence = await repair.InspectAsync(root.FullName, "", new SecretRedactor(["private-value"]), default);
            Assert.Contains("list.show()", evidence);
            Assert.Contains("owns_space()", evidence);
            Assert.DoesNotContain("unrelated_content", evidence);
            Assert.DoesNotContain("private-value", evidence);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task InspectAsync_GivenDistantWindowClone_ShowsBothRegistrationsBeyondSearchLimit()
    {
        var root = Directory.CreateTempSubdirectory("factory-desktop-inspect-");
        try
        {
            var src = root.CreateSubdirectory("src");
            var code = "win.handle(keyboard);\n" + string.Concat(Enumerable.Repeat("// focus\n", 80))
                + "let mut other = win.clone();\nother.handle(mouse_only); // private-value";
            await File.WriteAllTextAsync(Path.Combine(src.FullName, "main.rs"), code);
            var item = Mismatch('b');
            var repair = Assert.IsType<DesktopRepair>(DesktopRepair.Identify(Contract, item.ReviewedSha, [Mismatch('a'), item]));
            var evidence = await repair.InspectAsync(root.FullName, "", new SecretRedactor(["private-value"]), default);
            Assert.Contains("win.handle(keyboard)", evidence);
            Assert.Contains("other = win.clone()", evidence);
            Assert.Contains("other.handle(mouse_only)", evidence);
            Assert.DoesNotContain("private-value", evidence);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task InspectAsync_GivenRepeatedFailures_ChangesEvidenceBeforeAnIsolatedToolFreeDiagnosis()
    {
        var root = Directory.CreateTempSubdirectory("factory-desktop-inspect-");
        try
        {
            var source = Path.Combine(root.FullName, "ui.rs");
            const string code = "fn keyboard_focus() {}\nfn selected_row() {}\nfn redraw_screen() {}\n";
            await File.WriteAllTextAsync(source, code);
            var redactor = new SecretRedactor(["private-value"]);
            var item = Mismatch('b');
            var repeat = Assert.IsType<DesktopRepair>(DesktopRepair.Identify(Contract, item.ReviewedSha, [Mismatch('a'), item]));
            var routing = await repeat.InspectAsync(root.FullName, "private-value", redactor, default);
            var state = await (repeat with { Occurrences = 3 }).InspectAsync(root.FullName, "", redactor, default);
            Assert.Contains("keyboard_focus", routing);
            Assert.DoesNotContain("selected_row", routing);
            Assert.Contains("selected_row", state);
            Assert.DoesNotContain("keyboard_focus", state);
            Assert.DoesNotContain("private-value", routing);
            Assert.Contains(SecretRedactor.RedactedMarker, routing);
            Assert.Equal(code, await File.ReadAllTextAsync(source));

            var editor = new FactoryWorkDispatch(new("session-editor"), new("work-1"), new("implementation"),
                new("agent.implementation"), new(1), "edit", Tools: RealModelImplementationRunner.FocusedRustRepairTools())
                { ReserveVerificationTurn = true };
            var diagnostic = RealModelImplementationRunner.DiagnosticDispatch(editor, repeat, routing);
            var completed = new AgentSessionTrace(diagnostic.SessionId, editor.WorkItemId,
                editor.AgentDefinitionId, editor.AgentProfileVersion, new("deepseek-chat"), 10, 5,
                "Completed", null, [], "one analysis", DateTimeOffset.UtcNow);
            Assert.True(repeat.AlreadyDiagnosed([completed]));
            Assert.False(repeat.AlreadyDiagnosed([completed with { Outcome = "Failed" }]));
            Assert.False((repeat with { Step = 21 }).AlreadyDiagnosed([completed]));
            Assert.False((repeat with { ReviewedSha = new string('c', 40) }).AlreadyDiagnosed([completed]));
            Assert.NotEqual(editor.SessionId, diagnostic.SessionId);
            Assert.Equal(editor.WorkItemId, diagnostic.WorkItemId);
            Assert.Empty(diagnostic.Tools!);
            Assert.False(diagnostic.ReserveVerificationTurn);
            Assert.Contains(routing, diagnostic.Task);
            Assert.Contains(editor.Tools!, tool => tool.IsEdit);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Identify_GivenEditAfterCreation_TracesThePriorSubmissionInsteadOfAssumingPersistence()
    {
        var row = Mismatch('b', 15);
        var repair = Assert.IsType<DesktopRepair>(DesktopRepair.Identify(Contract, row.ReviewedSha, [row]));
        Assert.Contains("key:ctrl+n -> type:orchard -> key:tab", repair.Transition);
        Assert.Contains("unsaved editor", repair.Transition);
        var first = Mismatch('a', 9);
        Assert.DoesNotContain("Prior submission", Assert.IsType<DesktopRepair>(
            DesktopRepair.Identify(Contract, first.ReviewedSha, [first])).Transition);
    }

    [Fact]
    public void ObservedInputs_GivenEditorStillVisible_AvoidsEquatingInputEchoWithSave()
    {
        var directory = Directory.CreateTempSubdirectory("factory-gui-");
        try
        {
            string Observe(string text)
            {
                File.WriteAllText(Path.Combine(directory.FullName, "AC-2-15.txt"), text);
                return DesktopRepair.ObservedInputs(directory.FullName, "AC-2", 15,
                    ReviewEvidence.Digest(text)[7..], ["renamed"], ["absent:original", "see:renamed"]);
            }
            var result = Observe("New task Title original Project Due date ISO renamed Priority private");
            Assert.Contains("editor may still be open", result);
            Assert.DoesNotContain("private", result);
            Assert.DoesNotContain("editor may still be open", Observe("Tasks active original project high priority"));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void ObservedInputs_GivenNoTyping_IdentifiesStaleTextAcrossTheWholeWindow()
    {
        var directory = Directory.CreateTempSubdirectory("factory-gui-");
        try
        {
            const string text = "tasks title harvest iso date garden private-screen-marker";
            var path = Path.Combine(directory.FullName, "AC-2-21.txt");
            File.WriteAllText(path, text);
            string Observe() => DesktopRepair.ObservedInputs(directory.FullName, "AC-2", 21,
                ReviewEvidence.Digest(text)[7..], [], ["absent:harvest", "see:Tasks"]);
            var summary = Observe();
            Assert.Contains("step 20 seen, step 21 seen", summary);
            Assert.Contains("stale editor", summary);
            var delta = Path.ChangeExtension(path, ".space");
            File.WriteAllText(delta, "0");
            Assert.Contains("immediately after Space", Observe());
            File.WriteAllText(delta, "private");
            Assert.DoesNotContain("immediately after Space", Observe());
            Assert.DoesNotContain("private-screen-marker", summary);
            File.AppendAllText(path, "tampered");
            Assert.Empty(Observe());
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void ObservedInputs_GivenShiftedFields_UsesOnlyBoundContractValuePresence()
    {
        var directory = Directory.CreateTempSubdirectory("factory-gui-");
        try
        {
            var path = Path.Combine(directory.FullName, "AC-2-9.txt");
            const string text = "title |garden project |2031-04-22 iso date|high private-screen-marker";
            File.WriteAllText(path, text);
            string Observe() => DesktopRepair.ObservedInputs(directory.FullName, "AC-2", 9,
                ReviewEvidence.Digest(text)[7..], ["orchard", "garden", "2031-04-22", "high"]);
            string summary = Observe();
            Assert.Contains("input 1 not recognized, input 2 seen, input 3 seen, input 4 seen", summary);
            Assert.DoesNotContain("private-screen-marker", summary);
            var delta = Path.ChangeExtension(path, ".delta");
            File.WriteAllText(delta, "4");
            Assert.Contains("Almost no visible transition", Observe());
            File.WriteAllText(delta, "10001");
            Assert.DoesNotContain("pixels changed", Observe());
            File.WriteAllText(delta, "leak");
            Assert.DoesNotContain("leak", Observe());
            var flags = Path.ChangeExtension(path, ".before");
            File.WriteAllText(flags, "1111");
            Assert.Contains("before Enter (input order, 1=recognized): 1111", Observe());
            Assert.Contains("save rejection from an invisible row", Observe());
            Assert.Contains("title was recognized BEFORE Enter", Observe());
            File.WriteAllText(flags, "1011");
            Assert.Contains("first column", Observe());
            Assert.DoesNotContain("check initial focus", Observe());
            Assert.DoesNotContain("private-screen-marker", Observe());
            File.WriteAllText(flags, "0000");
            Assert.Contains("open command reaches a handler", Observe());
            File.WriteAllText(flags, "0bad");
            Assert.DoesNotContain("before Enter", Observe());
            const string doubled = "title hhiigghh project ggaarrddeenn";
            File.WriteAllText(path, doubled);
            var duplication = DesktopRepair.ObservedInputs(directory.FullName, "AC-2", 9,
                ReviewEvidence.Digest(doubled)[7..], ["garden", "high"]);
            Assert.Contains("duplicated keystrokes", duplication);
            Assert.DoesNotContain("ggaarrddeenn", duplication);
            File.AppendAllText(path, "orchard");
            Assert.Empty(Observe());
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(null, false, true)]
    [InlineData("repeat-template", false, true)]
    [InlineData("repeat-clean", false, false)]
    [InlineData("log-analysis", false, false)]
    [InlineData("maintenance", true, false)]
    [InlineData("migration", true, false)]
    [InlineData("historical-repair", true, true)]
    [InlineData("historical-repair", false, false)]
    [InlineData("unknown", false, false)]
    public void DesktopProfiles_DoNotFallThroughToProductSpecificAssets(string? profile, bool imported, bool allowed)
    {
        Assert.Equal(allowed, RealModelImplementationRunner.AllowsCompiledDesktop(profile, imported));
    }

    [Fact]
    public void RecoveryAdvice_GivenPersistentRed_PrioritizesSubsystemOverPatchConflicts()
    {
        const string red = "patch-context-not-found; check=101; injected-secret";
        var advice = RealModelImplementationRunner.RecoveryAdvice([red, red, red]);
        Assert.Contains("Three sessions", advice);
        Assert.DoesNotContain("injected-secret", advice);
        Assert.DoesNotContain("Three sessions", RealModelImplementationRunner.RecoveryAdvice([red, "check=0", red]));
    }

    [Fact]
    public void DesktopRoot_SeparatesBrokenMetadataFromDisconnectedTests()
    {
        var root = Path.GetFullPath(".");
        string Metadata(params string[] kinds) => System.Text.Json.JsonSerializer.Serialize(new {
            packages = new[] { new { targets = kinds.Select(kind => new { kind = new[] { kind },
                src_path = Path.Combine(root, "src", "main.rs"), test = true }) } }
        });
        Assert.True(RealModelImplementationRunner.HasSingleDesktopRoot(root, Metadata("bin", "test")));
        Assert.False(RealModelImplementationRunner.HasSingleDesktopRoot(root, Metadata("lib", "bin")));
        Assert.False(RealModelImplementationRunner.HasSingleDesktopRoot(root, Metadata("bin", "bin")));
        Assert.Null(RealModelImplementationRunner.HasSingleDesktopRoot(root, "{"));
    }
}
