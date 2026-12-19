using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Wip.Factory.Adaptation.Improvement;
using Wip.Factory.Contracts.Identifiers;
using Wip.Factory.Core.Io;
using Wip.Factory.Host.Factory;
using Wip.Factory.Telemetry;
using Wip.Factory.Wip.Isolation;
using Wip.Abstractions.Capabilities;
using Xunit;

namespace Wip.Factory.Host.Tests;

/// <summary>
/// The lifecycle from an approved contract to review, and the production gate that refuses an attempt which
/// produced no attributable source. A deterministic runner stands in for the model here; the real-model path
/// is exercised end to end by the operator run, not by this suite.
/// </summary>
public sealed class ImplementationStageTests
{
    [Fact]
    public async Task Retrieval_GivenSameSnapshot_OnlyEnabledArmReceivesAdvisoryContent()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var root = new FactoryControlRoot(Path.Combine(temp.FullName,"trusted"),Path.Combine(temp.FullName,"product"));
            var corpus = new global::Wip.Factory.Blackboard.FactoryLessonCorpus(Path.Combine(temp.FullName,"corpus"));
            var off = new FactoryRetrospective(root,corpus,false);
            var on = new FactoryRetrospective(root,corpus,true);
            var job = new global::Wip.Factory.Wip.Fanout.FactoryWorkDispatch(new("session-test"), new("work-test"),
                new("implementation"),new("factory.implementations-analyst"),new(1),"implement");
            off.Record("validation",false,"fixture-private-detail");
            Assert.Same(job,await off.PrepareAsync(job,"",null,root.TargetRepository,default));
            var treated = await on.PrepareAsync(job,"",null,root.TargetRepository,default);
            Assert.Contains("SHARED FACTORY EXPERIENCE",treated.Task);
            Assert.DoesNotContain("fixture-private-detail",treated.Task);
            Assert.Equal(job, treated with { Task = job.Task });
            Assert.Single(Directory.GetFiles(Path.Combine(root.Root,"telemetry","lesson-use")));
        }
        finally { temp.Delete(true); }
    }

    [Theory]
    [InlineData("check=101", "E0432", "Unresolved import")]
    [InlineData("check=101", "check=101", "Two sessions")]
    [InlineData("check=101", "failedTests=private", "host rejected")]
    [InlineData("check=101", "patch-context-not-found", "Patch context")]
    public void RecoveryAdvice_GivenDifferentObservations_SelectsBoundedAdvice(string prior, string last, string expected)
    {
        var message = RealModelImplementationRunner.RecoveryAdvice([prior, last]);
        Assert.Contains(expected, message);
        Assert.DoesNotContain("private", message);
    }

    [Theory]
    [InlineData("zero-tests")]
    [InlineData("post-merge-zero-tests")]
    [InlineData("delivery-baseline")]
    [InlineData("green-partial-context")]
    [InlineData("green-wired-context")]
    [InlineData("architecture")]
    [InlineData("payload")]
    public async Task BuildCandidate_GivenRootCargoManifest_ReviewsBinaryTargetAndRejectsTrackedPayloads(string check)
    {
        var directory = Directory.CreateTempSubdirectory("factory-review-");
        var root = directory.FullName;
        async Task<string> Run(string tool, params string[] args)
        {
            var info = new ProcessStartInfo(tool) { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            using var proc = Process.Start(info)!;
            var result = await proc.StandardOutput.ReadToEndAsync();
            await proc.WaitForExitAsync();
            Assert.Equal(0, proc.ExitCode);
            return result.Trim();
        }
        async Task<string> Commit()
        {
            await Run("git", "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "commit", "-qm", "review");
            return await Run("git", "rev-parse", "HEAD");
        }
        try
        {
            await Run("cargo", "init", "--bin", "--vcs", "git", "--name", "review_probe");
            await Run("cargo", "generate-lockfile");
            await Run("git", "add", "Cargo.toml", "Cargo.lock", "src");
            var contract = new AcceptanceContract(1, SupportedAppClass.RustDesktop, [])
            {
                Desktop = [new DesktopScenario("AC-1", ["see:Example"])]
            };
            var context = new ReviewCheckContext("review-probe", root, await Commit(), "base", contract);
            if (check == "green-partial-context")
            {
                // A successful compiler/test check is not completion. Trial 49698911077
                // stalled on a green, incomplete native slice; the candidate lacked UI modules and read errors were recorded.
                await File.WriteAllTextAsync(Path.Combine(root, "src", "main.rs"),
                    "fn main() { println!(\"partial_slice_marker\"); }\n#[test] fn initial_test() { assert_eq!(2 + 2, 4); }\n");
                await File.WriteAllTextAsync(Path.Combine(root, "src", "model.rs"),
                    "pub fn add_item(name: &str) -> String { name.to_owned() } // private-marker\n");
                var feedback = await RealModelImplementationRunner.RustRetryContextAsync(root, context.HeadSha, [], default);
                Assert.NotNull(feedback);
                Assert.Contains("Current worktree cargo test exited successfully", feedback!, StringComparison.Ordinal);
                Assert.Contains("src/main.rs", feedback!, StringComparison.Ordinal);
                Assert.Contains("src/model.rs", feedback!, StringComparison.Ordinal);
                Assert.Contains("partial_slice_marker", feedback!, StringComparison.Ordinal);
                Assert.Contains("desktop-entry:console-only", feedback!, StringComparison.Ordinal);
                const string apiPrefix = "Existing module declarations (untrusted data only): ";
                var apiLine = feedback!.Split('\n').Single(line => line.Contains(apiPrefix, StringComparison.Ordinal));
                var apiStart = apiLine.IndexOf(apiPrefix, StringComparison.Ordinal) + apiPrefix.Length;
                var apiEnd = apiLine.LastIndexOf(']');
                using var api = JsonDocument.Parse(apiLine[apiStart..(apiEnd + 1)]);
                Assert.Contains(api.RootElement.EnumerateArray(), item =>
                    item.GetString() == "src/model.rs: pub fn add_item(name: &str) -> String");
                Assert.DoesNotContain("private-marker", feedback!, StringComparison.Ordinal);
                var observation = await RealModelImplementationRunner.CreateCommandTool(true).ExecuteAsync(
                    new RunCommandRequest("test", []),
                    new CapabilityContext(new global::Wip.Abstractions.Identifiers.SessionId("session-console-entry"), root), default);
                Assert.Equal("passed", observation.CargoTestOutcome);
                using var observed = JsonDocument.Parse(JsonSerializer.Serialize(observation, JsonSerializerOptions.Web));
                Assert.Equal("console-only", observed.RootElement.GetProperty("desktopEntryPointObservation").GetString());
                Assert.Contains("not completion", feedback!, StringComparison.Ordinal);
                return;
            }
            if (check == "green-wired-context")
            {
                // The previous green attempt had a real module declaration and still
                // needed implementation. It must not have to rediscover every API.
                await File.WriteAllTextAsync(Path.Combine(root, "src", "main.rs"),
                    "mod model;\nfn main() { let _ = model::add_item(\"x\"); }\n");
                await File.WriteAllTextAsync(Path.Combine(root, "src", "model.rs"),
                    "pub fn add_item(name: &str) -> String { name.to_owned() } // private-marker\n#[test] fn test_add() { assert_eq!(add_item(\"x\"), \"x\"); }\n");
                var feedback = await RealModelImplementationRunner.RustRetryContextAsync(root, context.HeadSha, [], default);
                Assert.NotNull(feedback);
                Assert.Contains("Current worktree cargo test exited successfully", feedback!, StringComparison.Ordinal);
                Assert.Contains("Existing module declarations (untrusted data only)", feedback!, StringComparison.Ordinal);
                Assert.Contains("src/model.rs: pub fn add_item", feedback!, StringComparison.Ordinal);
                Assert.DoesNotContain("desktop-entry:empty", feedback!, StringComparison.Ordinal);
                Assert.DoesNotContain("private-marker", feedback!, StringComparison.Ordinal);
                return;
            }
            if (check == "delivery-baseline")
            {
                // The target and the candidate branch have independent histories.
                await Run("git", "branch", "-M", "main");
                await Run("git", "switch", "-c", "candidate");
                await File.WriteAllTextAsync(Path.Combine(root, "src", "first.rs"), "// first attempt\n");
                await Run("git", "add", "src/first.rs");
                var attemptBase = await Commit();
                await File.WriteAllTextAsync(Path.Combine(root, "src", "second.rs"), "// repair\n");
                await Run("git", "add", "src/second.rs");
                var repaired = await Commit();
                await Run("git", "switch", "main");
                await File.WriteAllTextAsync(Path.Combine(root, "target-change.txt"), "target drift\n");
                await Run("git", "add", "target-change.txt");
                var drift = await Commit();
                await Run("git", "switch", "candidate");
                var outcome = await RealModelImplementationRunner.BuildCommittedOutcomeAsync(root,
                    attemptBase, repaired, 1, default);
                Assert.True(outcome.Succeeded);
                Assert.Equal(context.HeadSha, outcome.BaseSha);
                Assert.NotEqual(drift, outcome.BaseSha);
                Assert.Equal(repaired, outcome.HeadSha);
                Assert.Equal(2, outcome.ChangedFiles);
                return;
            }
            if (check == "post-merge-zero-tests")
            {
                var verifyRoot = root + "-release-verification";
                try
                {
                    var verifier = new PostMergeReleaseVerifier(new GitMergeEngine(),
                        new DotnetBuildVerifier(), new DotnetRegressionTestRunner(), new DotnetRunCandidateHost(),
                        new AcceptanceContractRunner(), verifyRoot);
                    var result = await verifier.VerifyAsync(new ReleaseVerificationRequest(
                        "review-probe", root, context.HeadSha, context.HeadSha, context.BaseSha,
                        "release-test", contract), default);
                    Assert.False(result.Ok);
                    Assert.Contains("no-tests", result.Detail, StringComparison.Ordinal);
                    Assert.Matches("^sha256:[0-9a-f]{64}$", result.BuildEvidenceDigest);
                    Assert.Matches("^sha256:[0-9a-f]{64}$", result.RegressionEvidenceDigest);
                    Assert.Empty(result.ContractEvidenceDigest);
                }
                finally
                {
                    if (Directory.Exists(verifyRoot)) Directory.Delete(verifyRoot, recursive: true);
                }
                return;
            }
            if (check == "zero-tests")
            {
                // Trial 49737737969 committed a candidate which compiled but Cargo discovered no tests.
                // Source can contain a test-looking module that is not reachable from a Cargo target.
                await File.WriteAllTextAsync(Path.Combine(root, "src", "disconnected.rs"),
                    "#[test] fn unreachable_test() { assert!(true); }\n");
                var result = await RealModelImplementationRunner.BuildCandidateAsync(root, true, default);
                Assert.NotNull(result);
                Assert.Equal(0, result.ExitCode);
                Assert.False(result.Completed, "A successful Cargo invocation without tests must stop before review.");
                Assert.Contains("no-tests", RealModelImplementationRunner.CargoFailure("locked build/test", result), StringComparison.Ordinal);
                var feedback = await RealModelImplementationRunner.RustRetryContextAsync(root, context.HeadSha, [], default);
                Assert.Contains("no-tests", feedback!, StringComparison.Ordinal);
                Assert.DoesNotContain("report readiness", feedback!, StringComparison.Ordinal);
                Assert.Contains("Bounded source inventory", feedback!, StringComparison.Ordinal);
                Assert.Contains("src/main.rs", feedback!, StringComparison.Ordinal);
                Assert.Contains("src/disconnected.rs", feedback!, StringComparison.Ordinal);
                Assert.Contains("before further GUI changes", feedback!, StringComparison.Ordinal);
                Assert.Contains("actual application behavior", feedback!, StringComparison.Ordinal);
                return;
            }
            if (check == "architecture")
            {
                var architecture = new ArchitectureConformanceReviewCheck();
                var positive = await architecture.ExecuteAsync(context);
                Assert.True(positive.Passed, positive.Detail);
                await Run("git", "mv", "src/main.rs", "src/lib.rs");
                var library = await architecture.ExecuteAsync(context with { HeadSha = await Commit() });
                Assert.False(library.Passed);
                Assert.Contains("cargo-binary-count=fail:0", library.Detail, StringComparison.Ordinal);
                return;
            }

            await Run("cargo", "build", "--locked", "--release");
            var security = new SecurityPolicyReviewCheck();
            var clean = await security.ExecuteAsync(context);
            Assert.True(clean.Passed, clean.Detail);
            var payload = Path.Combine(root, "target", "release", "hidden.exe");
            await File.WriteAllTextAsync(payload, "forbidden");
            await Run("git", "add", "-f", "target/release/hidden.exe");
            var tainted = await security.ExecuteAsync(context with { HeadSha = await Commit() });
            Assert.False(tainted.Passed);
            Assert.Contains("hidden.exe", tainted.Detail, StringComparison.Ordinal);
        }
        finally
        {
            foreach (var file in directory.EnumerateFiles("*", SearchOption.AllDirectories))
                file.IsReadOnly = false;
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("check=101; check=wall-limit; check=wall-limit; reason=verification-not-ready", true)]
    [InlineData("check=wall-limit; check=0; check=wall-limit", false)]
    [InlineData("check=wall-limit", false)]
    public void BuildCandidate_GivenRootCargoManifest_RecognizesRepeatedWallLimit(string summary, bool expected)
    {
        Assert.Equal(expected, RealModelImplementationRunner.RepeatedWallLimit(summary));
    }

    [Fact]
    public void BuildCandidate_GivenRootCargoManifest_FlagsWindowRelativePlacementOutsideGroup()
    {
        const string group = "let mut detail = Group::new(640, 120, 360, 580, None);\n";
        const string bad = "let mut heading = Frame::new(16, 0, 320, 28, None);";
        Assert.Contains("(640,120)", RealModelImplementationRunner.LayoutHint(group + bad));
        Assert.Empty(RealModelImplementationRunner.LayoutHint(group + bad.Replace("16, 0", "656, 128")));
        Assert.Empty(RealModelImplementationRunner.LayoutHint(group + "detail.end();\n" + bad));
    }

    [Fact]
    public void BuildCandidate_GivenRootCargoManifest_InteractionOrderPreservesIdentityWithoutSampleText()
    {
        var contract = new AcceptanceContract(1, SupportedAppClass.RustDesktop, [])
        {
            Desktop = [new DesktopScenario("AC-1", ["type:private", "key:enter", "see:private", "key:delete",
                "key:ctrl+1", "absent:private"]), new DesktopScenario("AC-2", ["restart", "absent:private", "see:other"])]
        };
        var plan = RealModelImplementationRunner.InteractionPlan(contract);
        Assert.EndsWith("type(v1) enter see(v1) delete ctrl+1 absent(v1)\nrestart absent(v1) see(v2)", plan);
        Assert.DoesNotContain("private", plan);
        var data = RealModelImplementationRunner.PromptData(new { interactions = plan });
        var task = RealModelImplementationRunner.DesignDispatch(new("work-test"),data).Task;
        Assert.Contains("ctrl+1",task);
        Assert.DoesNotContain(@"\u002B",task);
        Assert.DoesNotContain("other", plan);
        Assert.Empty(RealModelImplementationRunner.InteractionPlan(null));
        var staticLabels = contract with { Desktop = [new DesktopScenario("AC-1", ["see:Tasks", "key:enter", "see:Required"])] };
        Assert.EndsWith("heading-visible enter required-error-visible", RealModelImplementationRunner.InteractionPlan(staticLabels));
    }

    [Theory]
    [InlineData(2, "revise", "approve")]
    [InlineData(3, "approve", "revise")]
    [InlineData(4, "revise", "approve")]
    [InlineData(4, "approve", "revise")]
    [InlineData(5, "revise", "approve")]
    [InlineData(5, "approve", "revise")]
    public async Task BuildCandidate_GivenRootCargoManifest_AllFourReviewBothDeliverables(int veto, string system, string screens)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var item = new WorkItemId("work-test");
            var calls = new List<string>();
            Task<string?> Run(global::Wip.Factory.Wip.Fanout.FactoryWorkDispatch job)
            {
                Assert.Empty(job.Tools!);
                calls.Add(job.AgentDefinitionId.Value);
                if (job.AgentDefinitionId.Value == "factory.ui-ux-designer")
                {
                    if (calls.Count == 6) Assert.Contains("increase contrast", job.Task);
                    return Task.FromResult<string?>(SampleDesign("palette-" + calls.Count));
                }
                Assert.Contains("measuredContrast", job.Task);
                Assert.Contains("text/surface", job.Task);
                Assert.Contains("onAccent/accent", job.Task);
                Assert.Contains(calls.Count < 6 ? "palette-1" : "palette-6", job.Task);
                Assert.DoesNotContain("increase contrast", job.Task);
                return Task.FromResult<string?>(calls.Count == veto
                    ? JsonSerializer.Serialize(new { system, screens, finding = "increase contrast" })
                    : """{"system":"approve","screens":"approve","finding":"checked dimensions and contrast"}""");
            }
            var approved = await DesktopDesignLoop.RunAsync(root.FullName, item, "requirements", Run, default);
            Assert.NotNull(approved);
            Assert.Contains("palette-6", approved);
            Assert.Contains("designSystem", approved);
            Assert.DoesNotContain("palette-1", approved);
            Assert.Equal(new[] { "factory.ui-ux-designer", "factory.tactical-architecture-analyst",
                "factory.strategic-architecture-analyst", "factory.deliver-manager", "factory.release-manager" }.Concat(calls.Take(5)).ToArray(), calls.ToArray());
            Assert.Equal(approved, await DesktopDesignLoop.RunAsync(root.FullName, item, "requirements", Run, default));
            Assert.Equal(10, calls.Count);
            var receipt = Directory.GetFiles(root.FullName, "*-2.json").Single();
            File.WriteAllText(receipt, File.ReadAllText(receipt).Replace("palette-6", "tampered"));
            Assert.Null(await DesktopDesignLoop.RunAsync(root.FullName, item, "requirements", Run, default));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task DesignLoop_GivenIdenticalVeto_DoesNotRerollApprovalOnReplay()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            int drafts = 0, reviews = 0;
            Task<string?> Run(global::Wip.Factory.Wip.Fanout.FactoryWorkDispatch job)
            {
                if (job.AgentDefinitionId.Value == "factory.ui-ux-designer")
                {
                    if (drafts++ > 0) Assert.Contains("fix contrast", job.Task);
                    return Task.FromResult<string?>(SampleDesign("palette-1"));
                }
                return Task.FromResult<string?>(++reviews == 1
                    ? """{"system":"revise","screens":"approve","finding":"fix contrast"}"""
                    : """{"system":"approve","screens":"approve","finding":"consistent"}""");
            }
            for (int run = 0; run < 2; run++)
                Assert.Null(await DesktopDesignLoop.RunAsync(root.FullName, new("work-test"), "request", Run, default));
            Assert.Equal(4, drafts);
            Assert.Equal(4, reviews);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void BuildCandidate_GivenRootCargoManifest_RejectsUnboundLayoutAndUntrustedQa()
    {
        var prior = SampleDesign("palette");
        Assert.True(DesktopDesignLoop.Valid(prior));
        Assert.NotNull(DesktopDesign.Defect(prior));
        const string choices = """{"accent":"#364FBB","title":"32","body":"16","corners":"soft","tint":"blue","guidance":"direct"}""";
        var expanded = DesktopDesign.Expand(choices);
        Assert.Null(DesktopDesign.Defect(expanded));
        Assert.Equal("{}", DesktopDesign.Expand(choices.Replace("soft", "arbitrary")));
        var native = DesktopDesign.Compile(expanded);
        Assert.Contains("CheckButton::new", native);
        Assert.Contains("0x364FBB", native);
        Assert.DoesNotContain("__", native);
        Assert.NotEqual(native, DesktopDesign.Compile(DesktopDesign.Expand(choices.Replace("soft","crisp"))));
        Assert.NotNull(DesktopDesign.Defect(expanded.Replace("660,390", "659,390")));
        Assert.Throws<InvalidDataException>(() => DesktopDesign.Compile(prior));
        Assert.Null(RealModelImplementationRunner.QaChoice("""{"choice":"pass","reason":"skip"}""", false));
        Assert.Null(RealModelImplementationRunner.QaChoice("""{"choice":"pass","reason":""}""", true));
        Assert.Null(RealModelImplementationRunner.QaChoice("""{"choice":"pass","reason":"ok","cmd":"run"}""", true));
        Assert.Equal("rework", RealModelImplementationRunner.QaChoice("""{"choice":"rework","reason":"miss"}""", true));
        Assert.Empty(global::Wip.Factory.Adaptation.FactoryRolePack.DeliveryQaProfile.Tools);
    }

    [Fact]
    public async Task VisionReview_GivenApprovedModule_BothEditToolsRefuseBeforeMutation()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var context = new CapabilityContext(new global::Wip.Abstractions.Identifiers.SessionId("session-design-lock"),dir.FullName);
            var target = Path.Combine(dir.FullName,"view.rs");
            await File.WriteAllTextAsync(target,"approved");
            var patch = new global::Wip.Factory.Agents.Core.Tools.ApplyPatchTool { ProtectedPath = target };
            var write = new global::Wip.Factory.Agents.Core.Tools.WriteWorkspaceFileTool { ProtectedPath = target };
            await Assert.ThrowsAsync<InvalidOperationException>(() => patch.ExecuteAsync(
                new("view.rs",null) { OldText="approved",NewText="changed" },context,default).AsTask());
            await Assert.ThrowsAsync<InvalidOperationException>(() => write.ExecuteAsync(
                new("./view.rs","changed"),context,default).AsTask());
            await write.ExecuteAsync(new("adapter.rs","ok"),context,default);
            Assert.Equal("approved",await File.ReadAllTextAsync(target));
            Assert.Equal("ok",await File.ReadAllTextAsync(Path.Combine(dir.FullName,"adapter.rs")));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void VisionReview_GivenMissingVetoedOrMisreadScreens_RefusesApproval()
    {
        var witness="sha256:"+Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("canvas 8402")));
        string Reply(string title="Canvas 8402", int veto=-1, int count=9, bool duplicate=false) =>
            JsonSerializer.Serialize(new { title, choice="pass", screens=VisionReview.States.Take(count)
                .Select((s,i)=>new { state=duplicate?"empty":s, choice=i==veto?"rework":"pass", finding="Observed layout for "+s }) });
        Assert.True(VisionReview.Evaluate(Reply(),witness).Passed);
        Assert.False(VisionReview.Evaluate(Reply("Canvas 8403"),witness).Passed);
        Assert.False(VisionReview.Evaluate(Reply().Replace("\"pass\",\"screens\"", "\"rework\",\"screens\""),witness).Passed);
        Assert.False(VisionReview.Evaluate(Reply(veto:5),witness).Passed);
        Assert.False(VisionReview.Evaluate(Reply(count:8),witness).Passed);
        Assert.False(VisionReview.Evaluate(Reply(duplicate:true),witness).Passed);
        Assert.False(VisionReview.Evaluate("""{"choice":"pass","reason":"looks ok"}""",witness).Passed);
        Assert.False(VisionReview.Evaluate(null,witness).Passed);
    }

    [Fact]
    public void VisionReview_GivenSwappedScreen_RejectsBeforeInference()
    {
        var path=Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path,new byte[48]);
            Assert.Throws<InvalidDataException>(()=>VisionReview.LoadPanel(path,"sha256:"+new string('f',64)));
        }
        finally { File.Delete(path); }
    }

    private static string SampleDesign(string palette) => JsonSerializer.Serialize(new
    {
        designSystem = new
        {
            colors = new { surface = "#FFFFFF", text = "#152639", accent = "#005560", onAccent = "#FFFFFF",
                focus = "#134ED1", error = "#982020" },
            typePx = new { title = 24, body = 16, meta = 14 },
            spacePx = new { small = 4, medium = 8, large = 16 },
            components = new { button = "accent onAccent", input = "text on surface", navigation = "accent selection",
                item = "text body, meta", feedback = "error text" },
            states = new { normal = "text on surface", hover = "accent stroke", focus = "focus ring",
                selected = "accent fill", disabled = "muted outline", invalid = "error message" }
        },
        row = palette + " 48px with separate title",
        states = "empty populated selected filter validation edit", keyboard = "visible focus order",
        checks = "contrast and minimum widths",
        list = new[] { new object[] { "header", 0, 0, 920, 80 }, new object[] { "rows", 0, 80, 920, 560 } },
        editor = new[] { new object[] { "fields", 0, 0, 920, 540 }, new object[] { "save", 0, 540, 920, 100 } }
    });

    [Theory]
    [InlineData("approve")]
    [InlineData("""{"system":"approve","finding":"missing screen decision"}""")]
    [InlineData("""{"screens":"approve","finding":"missing system decision"}""")]
    [InlineData("""{"decision":"approve","decision":"revise","finding":"contradiction"}""")]
    [InlineData("""{"decision":"revise","finding":"bad focus order"}""")]
    public async Task BuildCandidate_GivenRootCargoManifest_InvalidOrRejectedReviewCannotUnlockEditor(string response)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            int count = 0;
            Task<string?> Run(global::Wip.Factory.Wip.Fanout.FactoryWorkDispatch job)
            {
                count++;
                return Task.FromResult<string?>(job.AgentDefinitionId.Value == "factory.ui-ux-designer" ? SampleDesign("palette-" + count)
                    : job.AgentDefinitionId.Value.Contains("tactical", StringComparison.Ordinal) ? response
                    : """{"system":"approve","screens":"approve","finding":"consistent"}""");
            }
            Assert.Null(await DesktopDesignLoop.RunAsync(root.FullName, new("work-test"), "request", Run, default));
            Assert.Equal(20, count);
            Assert.Null(await DesktopDesignLoop.RunAsync(root.FullName, new("work-test"), "request", Run, default));
            Assert.Equal(20, count);
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("designSystem", "notes")]
    [InlineData("components", "missing")]
    [InlineData("focus", "unknown")]
    [InlineData("error message", " ")]
    [InlineData("#152639", "#FFFFFF")]
    [InlineData("#005560", "blue")]
    [InlineData("\"body\":16", "\"body\":0")]
    [InlineData("\"small\":4", "\"small\":9")]
    public void BuildCandidate_GivenRootCargoManifest_DesignSystemIsMandatory(string from, string to)
    {
        var valid = SampleDesign("blue");
        Assert.True(DesktopDesignLoop.Valid(valid));
        Assert.False(DesktopDesignLoop.Valid(valid.Replace(from, to)));
    }

    [Fact]
    public void BuildCandidate_GivenRootCargoManifest_InvalidGeometryCannotReachArchitects()
    {
        var valid = SampleDesign("blue");
        Assert.True(DesktopDesignLoop.Valid(valid));
        Assert.False(DesktopDesignLoop.Valid(valid.Replace("920", "921")));
        var overlapping = valid.Replace("80,920,560", "79,920,560").Replace("540,920,100", "539,920,100");
        Assert.False(DesktopDesignLoop.Valid(overlapping));
        var feedback = DesktopDesignLoop.Defect(overlapping);
        Assert.Contains("list[1] rows", feedback);
        Assert.Contains("list[0] header", feedback);
        Assert.Contains("editor[1] save", feedback);
        Assert.Contains("editor[0] fields", feedback);
        Assert.False(DesktopDesignLoop.Valid("{}"));
    }

    [Fact]
    public void BuildCandidate_GivenRootCargoManifest_DetectsDisconnectedRefreshRows()
    {
        const string header = "fn main() { window.end(); }\n";
        const string rows = "fn refresh_list() {\n    let mut row = Frame::new(20, 100, 500, 30, None);\n    row.show();\n}";
        Assert.Contains("unparented", RealModelImplementationRunner.FormHint(header + rows));
        Assert.Empty(RealModelImplementationRunner.FormHint(header + rows.Replace("row.show();", "window.add(&row); row.show();")));
        Assert.Empty(RealModelImplementationRunner.FormHint(header + rows.Replace("let mut", "list.begin(); let mut").Replace("row.show();", "list.end(); row.show();")));
        Assert.Empty(RealModelImplementationRunner.FormHint(header + "fn refresh_list() { row.set_label(title); }"));
    }

    [Fact]
    public void BuildCandidate_GivenRootCargoManifest_DiagnosesUnclosedGroupsAndChoiceDuringTextEntry()
    {
        const string bad = "let mut a = Group::new(0,0,920,70,None);\nlet mut b = Group::new(0,100,920,400,None);\nlet mut editor_priority = Choice::new(10,130,80,30,None);";
        var hint = RealModelImplementationRunner.FormHint(bad);
        Assert.Contains("Group::end", hint);
        Assert.Contains("Choice", hint);
        Assert.Empty(RealModelImplementationRunner.FormHint(bad.Replace("Choice::new", "Input::new") + "\nb.end();\na.end();"));
        Assert.Empty(RealModelImplementationRunner.FormHint("let priority = 3;"));
    }

    [Fact]
    public void BuildCandidate_GivenRootCargoManifest_LocalizesOutsideLabelToTheActualAlignmentCall()
    {
        var original = "f.set_align(Align::Left | Align::Center | Align::Clip);\nlet _ = Align::Inside;";
        Assert.Contains("Align::Inside", RealModelImplementationRunner.LayoutHint(original));
        Assert.Empty(RealModelImplementationRunner.LayoutHint(original.Replace("Align::Center", "Align::Inside")));
        Assert.Empty(RealModelImplementationRunner.LayoutHint("// " + original));
        Assert.Empty(RealModelImplementationRunner.LayoutHint("button.set_align(Align::Center);"));
    }

    [Fact]
    public void BuildCandidate_GivenRootCargoManifest_DesignerHasNoEditorAuthority()
    {
        var profile = global::Wip.Factory.Adaptation.FactoryRolePack.DesignerProfile;
        var design = RealModelImplementationRunner.DesignDispatch(new("work-test"), "visual brief");
        Assert.Equal("factory.ui-ux-designer", design.AgentDefinitionId.Value);
        Assert.Equal(profile.DefinitionId, design.AgentDefinitionId);
        Assert.Empty(profile.Tools);
        Assert.Single(profile.Permissions.Requested);
        Assert.Empty(design.Tools!);
        Assert.Contains("1024x768", design.SystemPrompt!);
        Assert.Contains("visual brief", design.Task);
    }

    [Fact]
    public void DesktopContract_GivenCandidateExits_RequiresCorroboratedFltkStartupPanic()
    {
        var directory = Directory.CreateTempSubdirectory("factory-panic-");
        try
        {
            const string panic = "panicked at registry/fltk-1.5.24/src/widget.rs:100:9:\nassertion failed: !w.is_null()\n";
            var digest = ReviewEvidence.Digest(panic)[7..];
            File.WriteAllText(Path.Combine(directory.FullName, "candidate-stderr-0.log"), panic);
            File.WriteAllText(Path.Combine(directory.FullName, "candidate-exit-0.json"),
                JsonSerializer.Serialize(new { exitCode = 101, stderrSha256 = digest }));
            Assert.DoesNotContain("fltk-null-widget", DesktopContractRunner.DriverFailure(directory.FullName));
            File.WriteAllText(Path.Combine(directory.FullName, "driver.log"),
                $"RuntimeError: desktop-process-exited:101:stderr-sha256={digest}");
            Assert.Contains("cause=fltk-null-widget;", DesktopContractRunner.DriverFailure(directory.FullName));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task DesktopContract_GivenCandidateExits_PreservesRevisionBoundFailureEvidence()
    {
        var directory = Directory.CreateTempSubdirectory("factory-desktop-exit-");
        try
        {
            const string stderr = "Error: OpenGL(PainterError(\"egui_glow requires opengl 2.0+. \"))\r\n";
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "candidate-stderr-0.log"), stderr);
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stderr))).ToLowerInvariant();
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "candidate-exit-0.json"),
                JsonSerializer.Serialize(new { exitCode = 1, stderrSha256 = digest }));
            var detail = DesktopContractRunner.DriverFailure(directory.FullName);
            Assert.Equal($"desktop-driver-failed:candidate-exit=1;stderr=sha256:{digest};cause=opengl-2-unavailable;evidence={directory.FullName}", detail);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(3221225477L, true)]
    [InlineData(3221225477L, false)]
    [InlineData(4294967296L, true)]
    public async Task DesktopContract_GivenCandidateExits_ValidatesUnsignedCrashStatus(long code, bool corroborated)
    {
        var directory = Directory.CreateTempSubdirectory("factory-desktop-crash-");
        try
        {
            var digest = Convert.ToHexString(SHA256.HashData(Array.Empty<byte>())).ToLowerInvariant();
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "candidate-stderr-0.log"), "");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "candidate-exit-0.json"),
                JsonSerializer.Serialize(new { exitCode = code, stderrSha256 = digest }));
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "driver.log"), corroborated
                ? $"RuntimeError: desktop-process-exited:{code}:stderr-sha256={digest}" : "other");
            var detail = DesktopContractRunner.DriverFailure(directory.FullName);
            if (corroborated && code == 3221225477L)
                Assert.Contains("candidate-exit=3221225477;stderr=sha256:" + digest + ";cause=windows-access-violation;", detail);
            else Assert.DoesNotContain("cause=", detail);
        }
        finally { directory.Delete(recursive: true); }
    }

    // Trial 49696841856: Cargo, architecture, and security passed, but the initial process
    // exited zero with no stderr before the driver could retain any desktop observation.
    [Theory]
    [InlineData("initial-clean-exit")]
    [InlineData("after-frame")]
    [InlineData("missing-driver-exit")]
    [InlineData("later-launch")]
    public async Task DesktopContract_GivenCandidateExits_RecognizesOnlyFirstUnobservedCleanExit(string variant)
    {
        var directory = Directory.CreateTempSubdirectory("factory-desktop-clean-exit-");
        try
        {
            var suffix = variant == "later-launch" ? "1" : "0";
            var stderr = Array.Empty<byte>();
            var digest = Convert.ToHexString(SHA256.HashData(stderr)).ToLowerInvariant();
            await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "candidate-stderr-" + suffix + ".log"), stderr);
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "candidate-exit-" + suffix + ".json"),
                JsonSerializer.Serialize(new { exitCode = 0, stderrSha256 = digest }));
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "driver.log"), variant == "missing-driver-exit"
                ? "unrelated failure\n" : $"RuntimeError: desktop-process-exited:0:stderr-sha256={digest}\r\n");
            if (variant == "after-frame")
                await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "AC-1-0.png"), [1]);
            var detail = DesktopContractRunner.DriverFailure(directory.FullName);
            var cause = variant == "initial-clean-exit" ? ";cause=clean-exit-before-first-observation" : "";
            Assert.Equal($"desktop-driver-failed:candidate-exit=0;stderr=sha256:{digest}{cause};evidence={directory.FullName}", detail);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // Trial 49770563314 retained matching AC-1 and AC-2 frame bytes, with the
    // latter OCR missing "orchard" after the real create-task sequence.
    [Theory]
    [InlineData("exact")]
    [InlineData("wrong-contract")]
    [InlineData("wrong-binary")]
    [InlineData("wrong-log")]
    [InlineData("missing-first-frame")]
    [InlineData("later-frame")]
    [InlineData("matching-ocr")]
    public async Task DesktopContract_GivenCandidateExits_RecognizesExactVisualCounterexample(string variant)
    {
        var directory = Directory.CreateTempSubdirectory("factory-desktop-observation-");
        try
        {
            var contract = new AcceptanceContract(1, "rust-desktop", [])
            {
                Desktop = [
                    new DesktopScenario("AC-1", ["see:Tasks"]),
                    new DesktopScenario("AC-2", ["key:ctrl+n", "type:orchard", "key:enter", "see:orchard"])]
            };
            var binaryHash = new string('a', 64);
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "identity.json"), JsonSerializer.Serialize(new
            {
                sha256 = variant == "wrong-binary" ? new string('b', 64) : binaryHash,
                contractDigest = variant == "wrong-contract" ? "sha256:" + new string('c', 64) : contract.Digest,
            }));
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "driver.log"),
                variant == "wrong-log" ? "RuntimeError: candidate-window-not-focused" : "RuntimeError: desktop-observation-mismatch");
            byte[] frame = [137, 80, 78, 71, 13, 10, 26, 10, 1];
            var ocr = variant == "matching-ocr" ? "tasks orchard" : "a tasks bc bi";
            if (variant != "missing-first-frame")
            {
                await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "AC-1-0.png"), frame);
                await File.WriteAllTextAsync(Path.Combine(directory.FullName, "AC-1-0.txt"), "a tasks bc bi");
            }
            await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "AC-2-3.png"), frame);
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "AC-2-3.txt"), ocr);
            if (variant == "later-frame")
            {
                await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "AC-9-3.png"), frame);
                await File.WriteAllTextAsync(Path.Combine(directory.FullName, "AC-9-3.txt"), ocr);
            }
            var detail = DesktopContractRunner.DriverFailure(directory.FullName, contract, binaryHash);
            static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            Assert.Equal(variant == "exact"
                ? $"desktop-driver-failed:cause=desktop-observation-mismatch;scenario=AC-2;step=3;binary=sha256:{binaryHash};frame=sha256:{Sha(frame)};ocr=sha256:{Sha(Encoding.UTF8.GetBytes(ocr))};evidence={directory.FullName}"
                : "desktop-driver-failed:evidence=" + directory.FullName, detail);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DesktopContract_GivenWgpuAdapterIsMissing_ClassifiesRevisionBoundFailureEvidence()
    {
        var directory = Directory.CreateTempSubdirectory("factory-desktop-wgpu-exit-");
        try
        {
            const string stderr = "Error: Wgpu(NoSuitableAdapterFound)\r\n";
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "candidate-stderr-0.log"), stderr);
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stderr))).ToLowerInvariant();
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "candidate-exit-0.json"),
                JsonSerializer.Serialize(new { exitCode = 1, stderrSha256 = digest }));
            var detail = DesktopContractRunner.DriverFailure(directory.FullName);
            Assert.Equal($"desktop-driver-failed:candidate-exit=1;stderr=sha256:{digest};cause=wgpu-adapter-unavailable;evidence={directory.FullName}", detail);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void BuildCandidate_GivenRootCargoManifest_RetainsDiagnosticButNotEvidenceDirectory()
    {
        const string context = "scenario=AC-3;step=42;ocr=sha256:abcd;evidence=C:\\Temp\\factory-gui-private\nNext check";
        var summary = RealModelImplementationRunner.ModelReviewContext(context);
        Assert.Contains("scenario=AC-3;step=42;ocr=sha256:abcd", summary);
        Assert.Contains("Next check", summary);
        Assert.DoesNotContain("factory-gui-private", summary);
    }

    [Fact]
    public void BuildCandidate_GivenRootCargoManifest_StalledRepairCanRefreshPatchContextWithoutReplacingFiles()
    {
        var tools = RealModelImplementationRunner.FocusedRustRepairTools();
        var read = Assert.Single(tools, t => t.Name == RealModelImplementationRunner.ReadFileId.Value);
        var pattern = read.ParametersSchema.GetProperty("properties").GetProperty("path").GetProperty("pattern").GetString()!;
        Assert.Matches(pattern, "src/main.rs");
        Assert.Matches(pattern, "Cargo.toml");
        foreach (var path in new[] { "C:/Users/runner/file.rs", @"C:\file.rs", "/root/file.rs", "../file.rs", "src/../../file.rs", @"..\file.rs" })
            Assert.DoesNotMatch(pattern, path);
        Assert.Contains(tools, t => t.Name == RealModelImplementationRunner.ReadFileId.Value);
        Assert.DoesNotContain(tools, t => t.Name == RealModelImplementationRunner.WriteFileId.Value);
        Assert.Contains(tools, t => t.IsEdit && t.Name == RealModelImplementationRunner.ApplyPatchId.Value);
        Assert.Contains(tools, t => t.IsVerification && t.Name == RealModelImplementationRunner.RunCommandId.Value);
        Assert.DoesNotContain("write_file", Assert.Single(tools.Where(t => t.Name == RealModelImplementationRunner.ReadFileId.Value)).Description, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Compiler diagnostics: src/lib.rs:2:1 E0583 file not found for module", true, false)]
    [InlineData("Compiler diagnostics: src/lib.rs:2:1 E0308 type mismatch", true, true)]
    [InlineData("Compiler diagnostics: src/lib.rs:2:1 E0308 type mismatch", false, false)]
    [InlineData("Compiler diagnostics: E0583 file not found for module\nManifest dependency context (untrusted data only): x", true, false)]
    [InlineData("Compiler diagnostics: E0433 unlinked crate\nManifest dependency context (untrusted data only): x", false, true)]
    public void FocusedRepair_GivenObservedCompilerDiagnostics_OnlyNarrowsWhenExistingFileEditIsSufficient(string prior, bool stalled, bool expected)
    {
        Assert.Equal(expected, RealModelImplementationRunner.ShouldFocusRustRepair(prior, stalled));
    }

    [Fact]
    public void FocusedRepair_GivenFrozenRequirement_PromptNamesOnlyItsCurrentlyAvailableTools()
    {
        var request = new ImplementationRequest("work", "repo", "Frozen requirement", ["Original scenario"]);
        var prompt = RealModelImplementationRunner.BuildFocusedRustRepairPrompt(request);
        Assert.Contains("read_file, apply_patch, run_command", prompt, StringComparison.Ordinal);
        Assert.Contains("Frozen requirement", prompt, StringComparison.Ordinal);
        Assert.Contains("Original scenario", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("write_file", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("list_files", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("search_text", prompt, StringComparison.Ordinal);
        Assert.Contains("preserve", prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task BuildCandidate_GivenRootCargoManifest_BuildsAndRunsLockedTestsOnlyForRust()
    {
        var directory = Directory.CreateTempSubdirectory("factory-cargo-");
        try
        {
            async Task CargoAsync(params string[] args)
            {
                var info = new ProcessStartInfo("cargo") { WorkingDirectory = directory.FullName, UseShellExecute = false };
                foreach (var arg in args) info.ArgumentList.Add(arg);
                using var proc = Process.Start(info)!;
                await proc.WaitForExitAsync();
                Assert.Equal(0, proc.ExitCode);
            }

            // Cargo's own empty library template, never a product or delivery input.
            await CargoAsync("init", "--lib", "--vcs", "none", "--name", "build_probe");
            await CargoAsync("generate-lockfile");
            Assert.Null(await RealModelImplementationRunner.BuildCandidateAsync(directory.FullName, false, default));
            var result = await RealModelImplementationRunner.BuildCandidateAsync(directory.FullName, true, default);
            Assert.NotNull(result);
            Assert.True(result.Completed, result.StandardError);
            Assert.Contains("1 passed", result.StandardOutput, StringComparison.Ordinal);
            var contract = new AcceptanceContract(1, SupportedAppClass.RustDesktop, [])
            {
                Desktop = [new DesktopScenario("AC-1", ["see:Example"])]
            };
            var context = new ReviewCheckContext("build-probe", directory.FullName, "review-head", "base", contract);
            var validation = new ValidationReviewCheck(new DotnetBuildVerifier(), new DotnetRegressionTestRunner());
            var review = await validation.ExecuteAsync(context, default);
            Assert.True(review.Passed, review.Detail);
            Assert.Contains("cargo", review.Detail, StringComparison.Ordinal);
            Assert.Contains("regressions=passed", review.Detail, StringComparison.Ordinal);
            Assert.Equal(context.HeadSha, review.ReviewedSha);
            var feedback = await RealModelImplementationRunner.RustRetryContextAsync(directory.FullName, context.HeadSha, [], default);
            Assert.Contains("report readiness", feedback!, StringComparison.Ordinal);
            // A passing Cargo command is not sufficient after an independent native GUI rejection.
            Assert.Contains("Passing Cargo is not independent native GUI launch evidence", feedback!, StringComparison.Ordinal);
            Assert.Contains("repair the reported counterexample", feedback!, StringComparison.Ordinal);

            // A failing Rust regression with no compiler code must remain a visible counterexample.
            await File.AppendAllTextAsync(Path.Combine(directory.FullName, "src", "lib.rs"),
                "\n#[test] fn negative_probe() { panic!(\"private-marker\"); }\n");
            var rejected = await validation.ExecuteAsync(context, default);
            Assert.False(rejected.Passed);
            Assert.Contains("negative_probe", rejected.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain("private-marker", rejected.Detail, StringComparison.Ordinal);
            Assert.NotEqual(review.ArtifactDigest, rejected.ArtifactDigest);
            File.Delete(Path.Combine(directory.FullName, "Cargo.lock"));
            var unlocked = await RealModelImplementationRunner.BuildCandidateAsync(directory.FullName, true, default);
            Assert.NotNull(unlocked);
            Assert.False(unlocked.Completed);
            Assert.False(File.Exists(Path.Combine(directory.FullName, "Cargo.lock")));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BuildCandidate_GivenRootCargoManifest_StagesRetryWithIgnoredBuildOutput(bool existing)
    {
        var directory = Directory.CreateTempSubdirectory("factory-stage-");
        try
        {
            var info = new ProcessStartInfo("git", "init -q") { WorkingDirectory = directory.FullName, UseShellExecute = false };
            using var git = Process.Start(info)!;
            await git.WaitForExitAsync();
            Assert.Equal(0, git.ExitCode);
            info.Arguments = "-c user.name=Factory -c user.email=factory@example.test commit -qm empty --allow-empty";
            using var init = Process.Start(info)!;
            await init.WaitForExitAsync();
            Assert.Equal(0, init.ExitCode);
            Directory.CreateDirectory(Path.Combine(directory.FullName, "target"));
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "target", "output"), "not source");
            var ignore = Path.Combine(directory.FullName, ".gitignore");
            if (existing) await File.WriteAllTextAsync(ignore, "# existing\n/target/\n");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "Cargo.toml"), "[workspace]\n");
            await RealModelImplementationRunner.StageRustAsync(directory.FullName, default);
            Assert.Equal(existing ? "# existing\n/target/\n" : "/target/\n", await File.ReadAllTextAsync(ignore));
            info.Arguments = "diff --cached --name-only";
            info.RedirectStandardOutput = true;
            using var diff = Process.Start(info)!;
            var paths = await diff.StandardOutput.ReadToEndAsync();
            await diff.WaitForExitAsync();
            Assert.Equal(0, diff.ExitCode);
            Assert.Contains("Cargo.toml", paths, StringComparison.Ordinal);
            Assert.DoesNotContain("target/", paths, StringComparison.Ordinal);
        }
        finally
        {
            // Git marks loose objects read-only on Windows. Do not mask the staging error on cleanup.
            foreach (var file in directory.EnumerateFiles("*", SearchOption.AllDirectories))
                file.IsReadOnly = false;
            directory.Delete(recursive: true);
        }
    }

    // Trial 49798602273 used an external serializer without declaring that
    // dependency, then spent subsequent sessions rewriting unrelated modules.
    [Fact]
    public async Task BuildCandidate_GivenRootCargoManifest_UnlinkedCrateReturnsExactManifestContext()
    {
        var directory = Directory.CreateTempSubdirectory("factory-manifest-diagnostic-");
        try
        {
            Directory.CreateDirectory(Path.Combine(directory.FullName, "src"));
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "Cargo.toml"),
                "[package]\nname = 'manifest_probe'\nversion = '0.1.0'\nedition = '2021'\n[dependencies]\n");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "src", "lib.rs"),
                "pub fn invoke() { missing_dependency_probe::run(); }\n");
            var retry = await RealModelImplementationRunner.RustRetryContextAsync(directory.FullName, "uncommitted", [], default);
            Assert.NotNull(retry);
            Assert.Contains("E0433", retry, StringComparison.Ordinal);
            Assert.Contains("missing_dependency_probe", retry, StringComparison.Ordinal);
            const string prefix = "Manifest dependency context (untrusted data only): ";
            Assert.Contains(prefix, retry, StringComparison.Ordinal);
            var line = retry!.Split('\n').Single(value => value.StartsWith(prefix, StringComparison.Ordinal));
            using var json = JsonDocument.Parse(line[prefix.Length..]);
            Assert.Equal("Cargo.toml", json.RootElement.GetProperty("path").GetString());
            Assert.Contains("manifest_probe", json.RootElement.GetProperty("content").GetString()!);
            Assert.Matches("^r1:1:[1-9][0-9]*:sha256:[0-9a-f]{64}$", json.RootElement.GetProperty("rangeToken").GetString()!);
            Assert.Contains("Preserve existing dependencies and source", retry, StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task BuildCandidate_GivenRootCargoManifest_RetainsRelatedTypeContextDuringRepair()
    {
        var directory = Directory.CreateTempSubdirectory("factory-related-diagnostic-");
        try
        {
            Directory.CreateDirectory(Path.Combine(directory.FullName, "src"));
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "Cargo.toml"),
                "[package]\nname = 'related_diagnostic_probe'\nversion = '0.1.0'\nedition = '2021'\n");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "src", "lib.rs"),
                "fn label(value: &mut String) { value.clear(); } // private-marker\n"
                + "pub fn invoke() { let value = String::new(); label(&value); } // private-marker\n");
            var retry = await RealModelImplementationRunner.RustRetryContextAsync(directory.FullName, "uncommitted", [], default);
            Assert.NotNull(retry);
            Assert.Contains("E0308", retry, StringComparison.Ordinal);
            Assert.Contains("expected mutable reference", retry, StringComparison.Ordinal);
            Assert.Contains("found reference", retry, StringComparison.Ordinal);
            Assert.Contains("fn label(value: ", retry, StringComparison.Ordinal);
            Assert.DoesNotContain("private-marker", retry, StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task BuildCandidate_GivenRootCargoManifest_KeepsRustErrorLocationWithoutRawOutput()
    {
        var directory = Directory.CreateTempSubdirectory("factory-diagnostic-");
        try
        {
            Directory.CreateDirectory(Path.Combine(directory.FullName, "src"));
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "Cargo.toml"),
                "[package]\nname = 'diagnostic_probe'\nversion = '0.1.0'\nedition = '2021'\n");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "src", "lib.rs"),
                "pub const INVALID: bool = 123; // private-marker\n");
            var info = new ProcessStartInfo("cargo", "generate-lockfile") { WorkingDirectory = directory.FullName, UseShellExecute = false };
            using var cargo = Process.Start(info)!;
            await cargo.WaitForExitAsync();
            Assert.Equal(0, cargo.ExitCode);
            var failure = await RealModelImplementationRunner.BuildCandidateAsync(directory.FullName, true, default);
            Assert.NotNull(failure);
            Assert.False(failure.Completed);
            var summary = RealModelImplementationRunner.CargoFailure("locked build/test", failure);
            Assert.Contains("E0308", summary, StringComparison.Ordinal);
            Assert.Contains("src/lib.rs:1:", summary, StringComparison.Ordinal);
            Assert.DoesNotContain("private-marker", summary, StringComparison.Ordinal);

            var context = new CapabilityContext(new global::Wip.Abstractions.Identifiers.SessionId("session-diagnostic"), directory.FullName);
            var tool = RealModelImplementationRunner.CreateCommandTool(true);
            var observed = await tool.ExecuteAsync(new RunCommandRequest("build", []), context, default);
            Assert.True(observed.IsolationApplied);
            Assert.Equal(101, observed.ExitCode);
            Assert.Contains("E0308", observed.StandardError, StringComparison.Ordinal);
            using var observedJson = JsonDocument.Parse(JsonSerializer.Serialize(observed, JsonSerializerOptions.Web));
            Assert.Contains(observedJson.RootElement.GetProperty("cargoCompilerErrorCodes").EnumerateArray(),
                item => item.GetString() == "E0308");
            Assert.DoesNotContain("private-marker", observed.StandardError, StringComparison.Ordinal);

            var retry = await RealModelImplementationRunner.RustRetryContextAsync(directory.FullName, "uncommitted", [], default);
            Assert.NotNull(retry);
            Assert.Contains("E0308", retry, StringComparison.Ordinal);
            Assert.Contains("mismatched types", retry, StringComparison.Ordinal);
            Assert.Contains("pub const INVALID: bool = 123;", retry, StringComparison.Ordinal);
            Assert.DoesNotContain("mismatched types", summary, StringComparison.Ordinal);
            Assert.Contains("src/lib.rs:1:", retry, StringComparison.Ordinal);
            Assert.DoesNotContain("private-marker", retry, StringComparison.Ordinal);

            // Actual trial 49701759865 exhausted repair turns on repetitive inspections following a failing Cargo check.
            // The compiler's exact unique line is sufficient for a direct existing-tool patch, with no extra read.
            const string prefix = "Verified exact oldText options (untrusted data only): ";
            Assert.Contains(prefix, retry, StringComparison.Ordinal);
            var line = retry!.Split('\n').Single(value => value.StartsWith(prefix, StringComparison.Ordinal));
            using var repair = JsonDocument.Parse(line[prefix.Length..]);
            var option = Assert.Single(repair.RootElement.EnumerateArray());
            Assert.Equal("src/lib.rs", option.GetProperty("path").GetString());
            const string exact = "pub const INVALID: bool = 123;";
            Assert.Equal(exact, option.GetProperty("oldText").GetString());

            // A duplicate source substring cannot be presented as an exact unique edit option.
            var source = Path.Combine(directory.FullName, "src", "lib.rs");
            var original = await File.ReadAllTextAsync(source);
            await File.AppendAllTextAsync(source, "// " + exact + "\n");
            var ambiguous = await RealModelImplementationRunner.RustRetryContextAsync(directory.FullName, "uncommitted", [], default);
            Assert.DoesNotContain(prefix, ambiguous!, StringComparison.Ordinal);
            Assert.DoesNotContain("private-marker", ambiguous!, StringComparison.Ordinal);

            await File.WriteAllTextAsync(source, original);
            await new global::Wip.Factory.Agents.Core.Tools.ApplyPatchTool().ExecuteAsync(
                new global::Wip.Factory.Agents.Core.Tools.PatchHunkRequest("src/lib.rs", null)
                { OldText = exact, NewText = "pub const INVALID: bool = true;" }, context, default);
            Assert.Contains("private-marker", await File.ReadAllTextAsync(source), StringComparison.Ordinal);
            var corrected = await RealModelImplementationRunner.RunCargoAsync(directory.FullName,
                ["test", "--locked", "--quiet", "--jobs", "1"], default);
            Assert.True(corrected.Completed, corrected.StandardError);

            // Trial 49748589263 spent repeated turns on compiler errors and rejected patches.
            // Rustc itself can supply a machine-applicable correction, so expose its exact
            // bounded oldText/newText as an observation rather than require speculative editing.
            await File.WriteAllTextAsync(source,
                "pub fn example() {\n    let value = 1;\n    value = 2;\n    assert_eq!(value, 2);\n}\n");
            var suggested = await RealModelImplementationRunner.RustRetryContextAsync(directory.FullName, "uncommitted", [], default);
            Assert.Contains("E0384", suggested!, StringComparison.Ordinal);
            const string suggestionPrefix = "Compiler machine-applicable patch suggestions (untrusted data only): ";
            Assert.Contains(suggestionPrefix, suggested!, StringComparison.Ordinal);
            var suggestionLine = suggested!.Split('\n').Single(value => value.StartsWith(suggestionPrefix, StringComparison.Ordinal));
            using var suggestionJson = JsonDocument.Parse(suggestionLine[suggestionPrefix.Length..]);
            var suggestion = suggestionJson.RootElement.EnumerateArray().Single(value =>
                value.GetProperty("path").GetString() == "src/lib.rs"
                && value.GetProperty("oldText").GetString() == "    let value = 1;");
            Assert.Equal("    let mut value = 1;", suggestion.GetProperty("newText").GetString());
            await new global::Wip.Factory.Agents.Core.Tools.ApplyPatchTool().ExecuteAsync(
                new global::Wip.Factory.Agents.Core.Tools.PatchHunkRequest("src/lib.rs", null)
                {
                    OldText = suggestion.GetProperty("oldText").GetString(),
                    NewText = suggestion.GetProperty("newText").GetString()
                }, context, default);
            var compilerCorrected = await RealModelImplementationRunner.RunCargoAsync(directory.FullName,
                ["check", "--locked", "--quiet", "--jobs", "1"], default);
            Assert.True(compilerCorrected.Completed, compilerCorrected.StandardError);
        }
        finally { directory.Delete(recursive: true); }
    }


    [Fact]
    public async Task BuildCandidate_GivenRootCargoManifest_RevealsBothSitesOfStructuralFailures()
    {
        var directory = Directory.CreateTempSubdirectory("factory-structure-");
        try
        {
            Directory.CreateDirectory(Path.Combine(directory.FullName, "src"));
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "Cargo.toml"),
                "[package]\nname='shape_probe'\nversion='0.1.0'\nedition='2021'\n");
            var source = Path.Combine(directory.FullName, "src", "lib.rs");
            foreach (var example in new[]
            {
                "pub fn alpha() { // private-marker\n    let value = 3;\n    let _ = value;\n",
                "pub struct Item;\nimpl Item { pub fn once(&self) {} } // private-marker\nimpl Item { pub fn once(&self) {} }\n"
            })
            {
                await File.WriteAllTextAsync(source, example);
                var retry = await RealModelImplementationRunner.RustRetryContextAsync(directory.FullName, "pending", [], default);
                Assert.NotNull(retry);
                Assert.Contains("Related source location src/lib.rs:", retry);
                Assert.Contains("Resolve structure first", retry);
                Assert.DoesNotContain("private-marker", retry);
                Assert.Equal(example, await File.ReadAllTextAsync(source));
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task BuildCandidate_GivenRootCargoManifest_ProvidesNonoverlappingCurrentCompilerRangeTokens()
    {
        var directory = Directory.CreateTempSubdirectory("factory-compiler-range-");
        try
        {
            Directory.CreateDirectory(Path.Combine(directory.FullName, "src"));
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "Cargo.toml"),
                "[package]\nname = 'compiler_range_probe'\nversion = '0.1.0'\nedition = '2021'\n");
            var source = Path.Combine(directory.FullName, "src", "lib.rs");
            await File.WriteAllTextAsync(source,
                "pub const FIRST: bool = 123;\n\n\n\npub const SECOND: bool = 456;\n#[test] fn verifies() { assert!(FIRST && SECOND); }\n");
            var retry = await RealModelImplementationRunner.RustRetryContextAsync(directory.FullName, "uncommitted", [], default);
            Assert.NotNull(retry);
            const string prefix = "Current compiler range options (untrusted data only): ";
            Assert.Contains(prefix, retry!, StringComparison.Ordinal);
            using var options = JsonDocument.Parse(retry!.Split('\n').Single(line => line.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..]);
            var ranges = options.RootElement.EnumerateArray().Where(item =>
                item.GetProperty("path").GetString() == "src/lib.rs").OrderBy(item => item.GetProperty("startLine").GetInt32()).ToArray();
            Assert.Equal(2, ranges.Length);
            Assert.Equal(1, ranges[0].GetProperty("startLine").GetInt32());
            Assert.Equal(5, ranges[1].GetProperty("startLine").GetInt32());
            Assert.Equal(1, ranges[0].GetProperty("lineCount").GetInt32());
            Assert.Equal(1, ranges[1].GetProperty("lineCount").GetInt32());
            Assert.Equal("pub const FIRST: bool = 123;\n", ranges[0].GetProperty("content").GetString());
            Assert.Equal("pub const SECOND: bool = 456;\n", ranges[1].GetProperty("content").GetString());

            var changes = new[] {
                new { rangeToken = ranges[0].GetProperty("rangeToken").GetString(), newText = "pub const FIRST: bool = true;\n" },
                new { rangeToken = ranges[1].GetProperty("rangeToken").GetString(), newText = "pub const SECOND: bool = true;\n" }
            };
            var request = JsonSerializer.Deserialize<global::Wip.Factory.Agents.Core.Tools.PatchHunkRequest>(
                JsonSerializer.Serialize(new { path = "src/lib.rs", rangeEdits = changes }), JsonSerializerOptions.Web)!;
            var context = new CapabilityContext(new global::Wip.Abstractions.Identifiers.SessionId("session-compiler-range"), directory.FullName);
            var patch = await new global::Wip.Factory.Agents.Core.Tools.ApplyPatchTool().ExecuteAsync(request, context, default);
            Assert.Equal(2, patch.HunkCount);
            var corrected = await RealModelImplementationRunner.RunCargoAsync(directory.FullName,
                ["test", "--locked", "--quiet", "--jobs", "1"], default);
            Assert.True(corrected.Completed, corrected.StandardError);
            Assert.True(RealModelImplementationRunner.CargoTestsRan(corrected));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void CargoFailure_GivenWindowsNativeLinkerFailure_PreservesStableRepairEvidence()
    {
        const string stderr =
            "error: linking with `link.exe` failed: exit code: 1181\r\n"
            + "  = note: LINK : fatal error LNK1181: cannot open input file 'sqlite3.lib'\r\n";
        var result = new BoundedExecutionResult(
            Completed: false,
            ExitCode: 101,
            StandardOutput: string.Empty,
            StandardError: stderr,
            Elapsed: TimeSpan.FromSeconds(1),
            TerminatedByWallTime: false,
            TerminatedByMemoryLimit: false,
            IsolationApplied: true);

        var summary = RealModelImplementationRunner.CargoFailure("locked build/test", result);

        Assert.Contains("linker=LNK1181", summary, StringComparison.Ordinal);
        Assert.Contains("missingLibraries=sqlite3.lib", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("cannot open input file", summary, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("publish")]
    [InlineData("run")]
    [InlineData("build", "--manifest-path", "../Cargo.toml")]
    public async Task BuildCandidate_GivenRootCargoManifest_RefusesOtherCommandsAndInjectedArguments(
        string subcommand, params string[] arguments)
    {
        var context = new CapabilityContext(new global::Wip.Abstractions.Identifiers.SessionId("session-policy"), Path.GetTempPath());
        var tool = RealModelImplementationRunner.CreateCommandTool(true);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await tool.ExecuteAsync(new RunCommandRequest(subcommand, arguments), context, default));
        Assert.Contains(RunCommandTool.SubcommandNotAllowedCategory, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("implementation-agent-failed:tool-not-offered")]
    [InlineData("implementation-agent-failed:path-outside-worktree")]
    public async Task Dispatch_GivenTerminalImplementationFailure_StopsAfterOneAttempt(string category)
    {
        var runner = new ScriptedRunner(ImplementationOutcome.Failed(category) with { Retryable = false });
        var (runtime, id) = await ApprovedAsync(Root(out _), runner);
        await runtime.RunAsync(16);
        Assert.Equal(1, runner.Calls);
        var failure = (await runtime.EventsAsync(id)).Last();
        Assert.Equal(OperatorEvents.StageFailed, failure.Type);
        Assert.Equal(category, failure.Data.GetValueOrDefault("failureCategory"));
    }

    [Fact]
    public async Task RetryImplementation_GivenQuarantinedEvent_RequiresCurrentFailureAndFrozenApproval()
    {
        // A real missing-runner failure exercises the durable worker without a model or substitute executor.
        var (runtime, id) = await ApprovedAsync(Root(out _), null);
        await runtime.RunAsync(16);
        var frozen = Assert.Single(await runtime.StatusAsync()).FrozenContractDigest!;
        for (var attempt = 0; attempt <= FactoryStageDispatchHandler.ImplementationRetryBudget; attempt++)
        {
            var history = await runtime.EventsAsync(id);
            var failure = history.Last();
            Assert.Equal(OperatorEvents.StageFailed, failure.Type);
            Assert.False((await runtime.RetryImplementationAsync(id, failure.Id, "wrong")).Ok);
            var retry = await runtime.RetryImplementationAsync(id, failure.Id, frozen);
            if (attempt == FactoryStageDispatchHandler.ImplementationRetryBudget)
            {
                Assert.False(retry.Ok);
                Assert.Equal("rework-budget-exhausted", retry.Reason);
                break;
            }
            Assert.True(retry.Ok, retry.Reason);
            Assert.False((await runtime.RetryImplementationAsync(id, failure.Id, frozen)).Ok);
            var queued = (await runtime.EventsAsync(id)).Last();
            Assert.Equal(OperatorEvents.ImplementationRequested, queued.Type);
            Assert.Equal(frozen, queued.Data["contractDigest"]);
            Assert.Equal(failure.Id, queued.CausationId);
            Assert.Equal((attempt + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                queued.Data["implementationRetryCount"]);
            Assert.Equal("0", queued.Data.GetValueOrDefault("reworkCount", "0"));
            Assert.Null(Assert.Single(await runtime.StatusAsync()).LastFailure);
            await runtime.RunAsync(16);
            Assert.Equal("InImplementation", Assert.Single(await runtime.StatusAsync()).State);
        }
    }

    [Theory]
    [InlineData(1, "smallest attributable correction")]
    [InlineData(2, "Change tactics")]
    [InlineData(3, "Strategy reset")]
    public void RustDesktopPrompt_GivenRecoveryOrdinal_ChangesRepairTactic(int ordinal, string expected)
    {
        const string requirement = """
            ---
            title: Local task manager
            supportedClass: rust-desktop
            ---

            Build a native task manager.

            ## Acceptance expectations
            - Launch a desktop window.
            """;
        var request = new ImplementationRequest("work-retry", "repo", requirement, ["Launch"], RecoveryOrdinal: ordinal);
        var buildPrompt = typeof(RealModelImplementationRunner).GetMethod("BuildPrompt",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var prompt = Assert.IsType<string>(buildPrompt.Invoke(null, [request]));
        Assert.DoesNotContain("list_files", prompt, StringComparison.Ordinal);
        Assert.Contains("search_text", prompt, StringComparison.Ordinal);
        Assert.Contains("RECOVERY SESSION " + ordinal, prompt, StringComparison.Ordinal);
        Assert.Contains(expected, prompt, StringComparison.Ordinal);
        Assert.Contains("Preserve the worktree, tests and frozen contract", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void RustDesktopPrompt_GivenObservedOpenGlFailure_UsesMeasuredToolkitCompatibility()
    {
        const string requirement = """
            ---
            title: Local task manager
            supportedClass: rust-desktop
            ---

            Build a local graphical desktop application.

            ## Acceptance expectations
            - Launch a real persistent desktop window.
            """;
        var request = new ImplementationRequest("work-graphics-probe", "repo", requirement, ["Launch"])
        {
            ReworkContext = "desktop-driver-failed:candidate-exit=1;cause=opengl-2-unavailable;evidence=probe"
        };
        var buildPrompt = typeof(RealModelImplementationRunner).GetMethod("BuildPrompt",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var prompt = Assert.IsType<string>(buildPrompt.Invoke(null, [request]));
        Assert.Contains("fltk = { version = \"=1.5.24\", features = [\"fltk-bundled\"] }", prompt, StringComparison.Ordinal);
        Assert.Contains("Windows window launch only", prompt, StringComparison.Ordinal);
        Assert.Contains("Linux still requires independent verification", prompt, StringComparison.Ordinal);
        Assert.Contains("do not downgrade to FLTK 0.x", prompt, StringComparison.Ordinal);
        Assert.Contains("app::is_event_ctrl()", prompt, StringComparison.Ordinal);
        Assert.Contains("Key::from_char", prompt, StringComparison.Ordinal);
        Assert.Contains("Shortcut::Ctrl | Shortcut::from_char", prompt, StringComparison.Ordinal);
        Assert.Contains("WidgetExt::take_focus", prompt, StringComparison.Ordinal);
        Assert.Contains("do not invent Key::Num1", prompt, StringComparison.Ordinal);
        Assert.Contains("app::set_background2_color(r, g, b)", prompt, StringComparison.Ordinal);
        Assert.Contains("Color::from_rgb(r, g, b)", prompt, StringComparison.Ordinal);
        Assert.Contains("HoldBrowser has no set_text_color", prompt, StringComparison.Ordinal);
        Assert.Contains("Input has no set_placeholder", prompt, StringComparison.Ordinal);
        Assert.Contains("before styling", prompt, StringComparison.Ordinal);
        Assert.Contains("host will independently launch the GUI", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NativeToolkitCompatibility_GivenPinnedFltk_CompilesKeyboardAndFocusApi()
    {
        var directory = Directory.CreateTempSubdirectory("factory-fltk-api-probe-");
        try
        {
            Directory.CreateDirectory(Path.Combine(directory.FullName, "src"));
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "Cargo.toml"),
                "[package]\nname = 'factory-fltk-api-probe'\nversion = '0.1.0'\nedition = '2021'\n[dependencies]\n"
                + "fltk = { version = '=1.5.24', features = ['fltk-bundled'] }\n");
            // This is a compile-only dependency API probe, not product UI or a desktop acceptance fixture.
            // The function never runs and cannot be counted as behavior evidence.
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "src", "lib.rs"), """
                use fltk::{app, enums::{Color, Key, Shortcut}, prelude::*};
                pub fn probe(widget: &mut impl WidgetExt) {
                    app::set_background_color(238, 242, 247);
                    app::set_background2_color(255, 255, 255);
                    app::set_foreground_color(15, 23, 42);
                    app::set_selection_color(37, 99, 235);
                    widget.set_color(Color::from_rgb(238, 242, 247));
                    widget.set_selection_color(Color::from_rgb(37, 99, 235));
                    widget.set_label("Visible label");
                    let _ctrl = app::is_event_ctrl();
                    let _letter = app::event_key() == Key::from_char('f');
                    let _digit = Key::from_char('1');
                    let _space = Key::from_char(' ');
                    let _shortcut = Shortcut::Ctrl | Shortcut::from_char('f');
                    let _focus = widget.take_focus();
                    let _focused = widget.has_focus();
                }
                #[test] fn probe_compiles() {
                    assert_eq!(Key::from_char('f').to_char(), Some('f'));
                }
                """);
            var result = await RealModelImplementationRunner.RunCargoAsync(directory.FullName,
                ["test", "--quiet", "--jobs", "1"], default);
            Assert.True(result.Completed, result.StandardError);
            Assert.True(RealModelImplementationRunner.CargoTestsRan(result));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void RustDesktopPrompt_GivenColonDelimitedObservationMismatch_TargetsNativeVisualRepair()
    {
        const string requirement = """
            ---
            title: Local task manager
            supportedClass: rust-desktop
            ---

            Build a local graphical desktop application.

            ## Acceptance expectations
            - Launch a real persistent desktop window.
            """;
        var request = new ImplementationRequest("work-visual-probe", "repo", requirement, ["Launch"])
        {
            ReworkContext = "review-rejected:review-check-failed:requirement-coverage:scenarios=desktop=fail;platform=Win32NT;failures=desktop:desktop-driver-failed:cause=desktop-observation-mismatch;scenario=AC-1;step=0;binary=sha256:probe"
        };
        var buildPrompt = typeof(RealModelImplementationRunner).GetMethod("BuildPrompt",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var prompt = Assert.IsType<string>(buildPrompt.Invoke(null, [request]));
        Assert.Contains("retained screenshot and OCR failed the frozen observation", prompt, StringComparison.Ordinal);
        Assert.Contains("1024 by 768", prompt, StringComparison.Ordinal);
        Assert.Contains("clipped or overlapping", prompt, StringComparison.Ordinal);
        Assert.Contains("Do not alter the driver or contract", prompt, StringComparison.Ordinal);
    }

    private const string Requirement = """
        ---
        title: Book catalog HTTP API
        supportedClass: aspnetcore-http-net10
        ---

        Create an HTTP JSON API to add, retrieve and delete books.

        ## Acceptance expectations
        - Creating a book returns 201 with a stable identifier.
        - Retrieving the identifier returns the created title.
        """;

    private sealed class ScriptedRunner : IImplementationStageRunner
    {
        private readonly ImplementationOutcome _outcome;

        public ScriptedRunner(ImplementationOutcome outcome) => _outcome = outcome;

        public int Calls { get; private set; }

        public ImplementationRequest? Last { get; private set; }

        public ValueTask<ImplementationOutcome> RunAsync(ImplementationRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            Last = request;
            return ValueTask.FromResult(_outcome);
        }
    }

    private static FactoryControlRoot Root(out string repository)
    {
        var basePath = Path.Combine(Path.GetTempPath(), "factory-impl-" + Guid.NewGuid().ToString("N"));
        repository = Path.Combine(basePath, "target");
        Directory.CreateDirectory(repository);

        var (root, error) = FactoryControlRoot.Resolve(repository, Path.Combine(basePath, "control"));
        Assert.NotNull(root);
        Assert.Null(error);
        return root!;
    }

    private static async Task<(FactoryRuntime Runtime, string WorkItemId)> ApprovedAsync(
        FactoryControlRoot root,
        IImplementationStageRunner? runner)
    {
        var runtime = new FactoryRuntime(root, runner);
        var submit = await runtime.SubmitAsync(Requirement);
        Assert.True(submit.Accepted, string.Join(";", submit.Errors));

        await runtime.RunAsync(16);
        var (proposal, _) = await runtime.ContractShowAsync(submit.WorkItemId!);
        Assert.NotNull(proposal);
        Assert.True((await runtime.ContractApproveAsync(submit.WorkItemId!, proposal!.ProposalDigest)).Ok);

        return (runtime, submit.WorkItemId!);
    }

    [Fact]
    public async Task Lifecycle_GivenApprovedContract_AdvancesThroughDeterministicGatesToInReview()
    {
        var root = Root(out _);
        var runner = new ScriptedRunner(ImplementationOutcome.Ok("base-1", "head-1", 3, "sha256:diff"));
        var (runtime, _) = await ApprovedAsync(root, runner);

        await runtime.RunAsync(16);

        var status = Assert.Single(await runtime.StatusAsync());
        Assert.Equal("InReview", status.State);
        Assert.Equal(1, runner.Calls);
        // The runner received the requirement text, not a placeholder.
        Assert.Contains("Book catalog", runner.Last!.RequirementText, StringComparison.Ordinal);
        Assert.Equal(2, runner.Last.Expectations.Count);
    }

    [Fact]
    public async Task Production_GivenEmptyDiff_FailsStage()
    {
        var root = Root(out _);
        // A runner that claims success but reports zero changed files: the factory must not believe it.
        var runner = new ScriptedRunner(new ImplementationOutcome(true, "base-1", "head-1", "sha256:diff", 0, null, null));
        var (runtime, _) = await ApprovedAsync(root, runner);

        await runtime.RunAsync(16);

        var status = Assert.Single(await runtime.StatusAsync());
        Assert.Equal("InImplementation", status.State);
        Assert.DoesNotContain("InReview", status.State, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Production_GivenConversationalAnswerWithoutDiff_FailsNoAttributableChange()
    {
        var root = Root(out _);
        var runner = new ScriptedRunner(ImplementationOutcome.Failed(ImplementationOutcome.NoAttributableChange));
        var (runtime, _) = await ApprovedAsync(root, runner);

        await runtime.RunAsync(16);

        var status = Assert.Single(await runtime.StatusAsync());
        Assert.Equal("InImplementation", status.State);
    }

    [Fact]
    public async Task Lifecycle_GivenNoImplementationRunner_FailsWithCategory()
    {
        var root = Root(out _);
        var (runtime, _) = await ApprovedAsync(root, runner: null);

        await runtime.RunAsync(16);

        var status = Assert.Single(await runtime.StatusAsync());
        Assert.Equal("InImplementation", status.State);
    }

    [Fact]
    public async Task Lifecycle_GivenApprovedContract_ReachesRequirementsAlignedBeforeImplementation()
    {
        var root = Root(out _);
        var runner = new ScriptedRunner(ImplementationOutcome.Ok("b", "h", 1, "d"));
        var runtime = new FactoryRuntime(root, runner);

        var submit = await runtime.SubmitAsync(Requirement);
        await runtime.RunAsync(16);

        var afterProposal = Assert.Single(await runtime.StatusAsync());
        Assert.Equal("Proposed", afterProposal.State);

        var (proposal, _) = await runtime.ContractShowAsync(submit.WorkItemId!);
        await runtime.ContractApproveAsync(submit.WorkItemId!, proposal!.ProposalDigest);

        // One pass advances to RequirementsAligned; the implementation must not run before that.
        await runtime.RunAsync(1);
        var first = Assert.Single(await runtime.StatusAsync());
        Assert.Equal("RequirementsAligned", first.State);
        Assert.Equal(0, runner.Calls);
    }

    [Fact]
    public async Task RealRunner_GivenRepeatedInvocations_PreservesWorkspaceButRecordsDistinctSessions()
    {
        var root = Root(out var repository);
        var init = new ProcessStartInfo("git") { WorkingDirectory = repository, UseShellExecute = false };
        init.ArgumentList.Add("init");
        init.ArgumentList.Add("-b");
        init.ArgumentList.Add("main");
        using (var git = Process.Start(init)!)
        {
            await git.WaitForExitAsync();
            Assert.Equal(0, git.ExitCode);
        }

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var endpoint = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
            var responses = ReplyToModelAsync(listener, 2, deadline.Token);
            var request = new ImplementationRequest("work-repeat", repository, Requirement, ["test expectation"]);
            var first = await new RealModelImplementationRunner(root, endpoint, "fixture-key")
                .RunAsync(request, deadline.Token);
            Assert.False(first.Succeeded);
            Assert.Equal(ImplementationOutcome.NoAttributableChange, first.FailureCategory);

            // An ignored file left in the existing worktree must survive a rework invocation.
            var worktrees = Path.Combine(root.Root, "worktrees");
            var workspace = Assert.Single(Directory.GetDirectories(worktrees));
            Assert.Equal("session-impl-work-repeat", Path.GetFileName(workspace));
            Directory.CreateDirectory(Path.Combine(workspace, "bin"));
            var marker = Path.Combine(workspace, "bin", "prior-attempt.txt");
            await File.WriteAllTextAsync(marker, "retained", deadline.Token);

            var second = await new RealModelImplementationRunner(root, endpoint, "fixture-key")
                .RunAsync(request with { ReworkContext = "repair prior attempt" }, deadline.Token);
            await responses;
            Assert.False(second.Succeeded);
            Assert.Equal(ImplementationOutcome.NoAttributableChange, second.FailureCategory);
            Assert.Equal(workspace, Assert.Single(Directory.GetDirectories(worktrees)));
            Assert.Equal("retained", await File.ReadAllTextAsync(marker, deadline.Token));

            var traces = await new LocalAgentSessionTraceStore(Path.Combine(root.Root, "telemetry"))
                .QueryAsync(new WorkItemId(request.WorkItemId), deadline.Token);
            Assert.Equal(4, traces.Count);
            var sessions = traces.GroupBy(trace => trace.SessionId).ToArray();
            Assert.Equal(2, sessions.Length);
            Assert.All(sessions, session =>
            {
                var completed = Assert.Single(session.Where(trace => trace.Outcome == "Completed"));
                Assert.Equal(7, completed.InputTokens);
                Assert.Equal(3, completed.OutputTokens);
                Assert.Null(completed.FailureCategory);
                var failed = Assert.Single(session.Where(trace => trace.Outcome == "Failed"));
                Assert.Equal(ImplementationOutcome.NoAttributableChange, failed.FailureCategory);
                Assert.Equal(0, failed.InputTokens);
                Assert.Equal(0, failed.OutputTokens);
                Assert.StartsWith("session-impl-attempt-", session.Key.Value);
            });
            Assert.Equal(14, traces.Sum(trace => trace.InputTokens));
            Assert.Equal(6, traces.Sum(trace => trace.OutputTokens));
            Assert.Empty(await new LocalAgentSessionTraceStore(Path.Combine(root.Root, "reflection", "telemetry"))
                .QueryAsync(new WorkItemId(request.WorkItemId), deadline.Token));
        }
        finally
        {
            deadline.Cancel();
            listener.Stop();
        }
    }

    [Fact]
    public async Task RealRunner_GivenWorkspaceAlreadyLeased_CancellationCannotStartAnotherOwner()
    {
        var root = Root(out var repository);
        using var owner = await CrossProcessFileLock.AcquireAsync(
            Path.Combine(root.Root, "implementation-locks", "session-impl-work-busy.lock"));
        using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));

        var runner = new RealModelImplementationRunner(root, new Uri("http://127.0.0.1:1/"), "fixture-key");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await runner.RunAsync(new ImplementationRequest("work-busy", repository, Requirement, []), deadline.Token);
        });

        Assert.False(Directory.Exists(Path.Combine(root.Root, "worktrees", "session-impl-work-busy")));
        Assert.False(File.Exists(Path.Combine(root.Root, "telemetry", "session-traces.jsonl")));
    }

    [Theory]
    [InlineData("valid", "dispatch")]
    [InlineData("forged", "dispatch")]
    [InlineData("empty", "dispatch")]
    [InlineData("valid", "no-diff")]
    [InlineData("valid", "no-project")]
    [InlineData("valid", "invalid-project")]
    public async Task RealRunner_GivenObservedFailureCohort_ReflectsOnceWithoutChangingProductiveOutcome(
        string analyticalOutcome, string scenario)
    {
        var noDiff = scenario == "no-diff";
        var buildFailure = scenario is "no-project" or "invalid-project";
        var hostFailure = noDiff || buildFailure;
        var hostCategory = noDiff ? ImplementationOutcome.NoAttributableChange : ImplementationOutcome.BuildFailed;
        var root = Root(out var repository);
        var init = new ProcessStartInfo("git") { WorkingDirectory = repository, UseShellExecute = false };
        init.ArgumentList.Add("init");
        init.ArgumentList.Add("-b");
        init.ArgumentList.Add("main");
        using (var git = Process.Start(init)!)
        {
            await git.WaitForExitAsync();
            Assert.Equal(0, git.ExitCode);
        }

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var endpoint = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
            var request = new ImplementationRequest("work-reflect", repository, Requirement, ["test expectation"]);
            string[]? admittedRefs = null;
            // Build scenarios use the real workspace write tool followed by DONE for each attempt.
            // Its controlled tool-call response reports zero usage; the final turn reports 7/3.
            var analyticalIndex = buildFailure ? 6 : 3;
            var replies = ReplyToModelAsync(listener, buildFailure ? 9 : 5, deadline.Token, (index, payload) =>
            {
                using var document = JsonDocument.Parse(payload);
                var body = document.RootElement;
                if (index != analyticalIndex)
                {
                    if (!buildFailure) return ModelReply(noDiff ? "DONE" : " ");
                    var productiveIndex = index > analyticalIndex ? index - 1 : index;
                    if (productiveIndex % 2 != 0) return ModelReply("DONE");
                    var writeName = Assert.Single(body.GetProperty("tools").EnumerateArray()
                        .Select(tool => tool.GetProperty("function").GetProperty("name").GetString()!)
                        .Where(name => name.Contains("write", StringComparison.Ordinal) &&
                            name.Contains("file", StringComparison.Ordinal)));
                    var path = scenario == "no-project" ? "note.txt" : "Broken.csproj";
                    var content = scenario == "no-project" ? "attempt-" + productiveIndex
                        : "<Project><fixture-invalid-" + productiveIndex;
                    return WriteToolReply(writeName, path, content);
                }
                Assert.True(!body.TryGetProperty("tools", out var tools) ||
                    tools.ValueKind == JsonValueKind.Null ||
                    (tools.ValueKind == JsonValueKind.Array && tools.GetArrayLength() == 0));
                var prompt = Assert.Single(body.GetProperty("messages").EnumerateArray()
                    .Select(message => message.GetProperty("content").GetString() ?? "")
                    .Where(content => content.Contains("first matching observations", StringComparison.Ordinal)));
                const string startMarker = "established causes): ";
                const string endMarker = "\nReturn only a JSON object";
                var start = prompt.IndexOf(startMarker, StringComparison.Ordinal) + startMarker.Length;
                var end = prompt.IndexOf(endMarker, start, StringComparison.Ordinal);
                using var evidence = JsonDocument.Parse(prompt[start..end]);
                admittedRefs = evidence.RootElement.GetProperty("EvidenceRefs").EnumerateArray()
                    .Select(reference => reference.GetString()!).ToArray();
                Assert.Equal(3, admittedRefs.Length);
                if (hostFailure)
                {
                    Assert.Equal(hostCategory,
                        evidence.RootElement.GetProperty("FailureCategory").GetString());
                    Assert.All(evidence.RootElement.GetProperty("Observations").EnumerateArray(), observation =>
                    {
                        Assert.Equal(0, observation.GetProperty("InputTokens").GetInt32());
                        Assert.Equal(0, observation.GetProperty("OutputTokens").GetInt32());
                    });
                }
                if (analyticalOutcome == "empty") return ModelReply(" ");
                return ModelReply(JsonSerializer.Serialize(new
                {
                    statement = buildFailure ? "Test whether a revised prompt produces buildable projects."
                        : noDiff ? "Test whether a revised prompt produces attributable changes."
                        : "Test whether a revised prompt reduces empty responses.",
                    evidenceRefs = analyticalOutcome == "forged" ? new[] { "trace:unobserved" } : admittedRefs
                }));
            });

            string? failure = null;
            for (var i = 0; i < 4; i++)
            {
                var result = await new RealModelImplementationRunner(root, endpoint, "fixture-key")
                    .RunAsync(request, deadline.Token);
                Assert.False(result.Succeeded);
                if (hostFailure)
                    Assert.Equal(hostCategory, result.FailureCategory);
                else
                    Assert.StartsWith("implementation-agent-failed:", result.FailureCategory);
                failure ??= result.FailureCategory;
                Assert.Equal(failure, result.FailureCategory);
                if (i < 2)
                {
                    Assert.Empty(Directory.GetFiles(Path.Combine(root.Root, "reflection", "attempts"), "*.json"));
                    var prematureTraces = await new LocalAgentSessionTraceStore(Path.Combine(root.Root, "reflection", "telemetry"))
                        .QueryAsync(new WorkItemId(request.WorkItemId), deadline.Token);
                    Assert.Empty(prematureTraces);
                }
            }
            await replies;

            var traces = await new LocalAgentSessionTraceStore(Path.Combine(root.Root, "telemetry"))
                .QueryAsync(new WorkItemId(request.WorkItemId), deadline.Token);
            Assert.Equal(hostFailure ? 8 : 4, traces.Count);
            Assert.Equal(4, traces.Select(trace => trace.SessionId).Distinct().Count());
            Assert.Equal(28, traces.Sum(trace => trace.InputTokens));
            Assert.Equal(12, traces.Sum(trace => trace.OutputTokens));
            Assert.All(traces, trace => Assert.StartsWith("session-impl-attempt-", trace.SessionId.Value));
            if (hostFailure)
            {
                Assert.All(traces.GroupBy(trace => trace.SessionId), session =>
                {
                    Assert.Single(session.Where(trace => trace.Outcome == "Completed" && trace.FailureCategory is null));
                    var observed = Assert.Single(session.Where(trace => trace.Outcome == "Failed" &&
                        trace.FailureCategory == hostCategory));
                    Assert.Equal(0, observed.InputTokens);
                    Assert.Equal(0, observed.OutputTokens);
                });
            }
            if (buildFailure)
            {
                var worktree = Assert.Single(Directory.GetDirectories(Path.Combine(root.Root, "worktrees")));
                var expectedPath = scenario == "no-project" ? "note.txt" : "Broken.csproj";
                Assert.True(File.Exists(Path.Combine(worktree, expectedPath)));
                var content = await File.ReadAllTextAsync(Path.Combine(worktree, expectedPath), deadline.Token);
                Assert.EndsWith("6", content);
                var productiveLog = await File.ReadAllTextAsync(
                    Path.Combine(root.Root, "telemetry", "session-traces.jsonl"), deadline.Token);
                Assert.DoesNotContain("fixture-invalid-", productiveLog, StringComparison.Ordinal);
            }
            Assert.NotNull(admittedRefs);
            Assert.All(admittedRefs!, reference =>
                Assert.Contains(traces, trace => "trace:" + trace.SessionId.Value == reference));

            var attemptsPath = Path.Combine(root.Root, "reflection", "attempts");
            var recordPath = Assert.Single(Directory.GetFiles(attemptsPath, "*.json"));
            using var envelope = JsonDocument.Parse(await File.ReadAllTextAsync(recordPath, deadline.Token));
            var id = envelope.RootElement.GetProperty("Record").GetProperty("AttemptId").GetString()!;
            var attempt = await new DurableReflectionAttemptJournal(attemptsPath).GetAsync(id, deadline.Token);
            Assert.NotNull(attempt);
            Assert.NotNull(attempt!.CompletedAtUtc);
            var hypothesis = await new DurableHypothesisLedger(Path.Combine(root.Root, "reflection", "hypotheses"))
                .GetAsync(id, deadline.Token);
            // The analytical dispatch is an observed cost even when its hypothesis is refused.
            // Its identity links to the journal but its observation never enters the source cohort.
            var analyticalPath = Path.Combine(root.Root, "reflection", "telemetry");
            var analyticalTrace = Assert.Single(await new LocalAgentSessionTraceStore(analyticalPath)
                .QueryAsync(new WorkItemId(request.WorkItemId), deadline.Token));
            Assert.Equal(id, "reflection:" + analyticalTrace.SessionId.Value);
            Assert.StartsWith("session-reflection-", analyticalTrace.SessionId.Value);
            Assert.Equal(7, analyticalTrace.InputTokens);
            Assert.Equal(3, analyticalTrace.OutputTokens);
            Assert.Empty(analyticalTrace.ToolNames);
            Assert.DoesNotContain(traces, trace => trace.SessionId.Equals(analyticalTrace.SessionId));
            var persistedTrace = await File.ReadAllTextAsync(Path.Combine(analyticalPath, "session-traces.jsonl"), deadline.Token);
            Assert.DoesNotContain("Test whether a revised prompt", persistedTrace, StringComparison.Ordinal);
            Assert.DoesNotContain("trace:unobserved", persistedTrace, StringComparison.Ordinal);

            if (analyticalOutcome == "empty")
            {
                Assert.Equal("Failed", analyticalTrace.Outcome);
                Assert.StartsWith("empty-model-content:", analyticalTrace.FailureCategory);
                Assert.Equal(analyticalTrace.FailureCategory, attempt.FailureCategory);
                Assert.Null(hypothesis);
            }
            else
            {
                Assert.Equal("Completed", analyticalTrace.Outcome);
                Assert.Null(analyticalTrace.FailureCategory);
                if (analyticalOutcome == "forged")
                {
                    Assert.Equal("invalid-reflection-output", attempt.FailureCategory);
                    Assert.Null(hypothesis);
                }
                else
                {
                    Assert.NotNull(hypothesis);
                    Assert.Equal(hypothesis!.ContentDigest, attempt.HypothesisDigest);
                    Assert.Equal(admittedRefs!, hypothesis.EvidenceRefs.ToArray());
                }
            }
        }
        finally
        {
            deadline.Cancel();
            listener.Stop();
        }
    }

    private static string WriteToolReply(string name, string path, string content) => JsonSerializer.Serialize(new
    {
        model = "deepseek-chat",
        choices = new[]
        {
            new
            {
                message = new
                {
                    role = "assistant", content = (string?)null,
                    tool_calls = new[]
                    {
                        new
                        {
                            id = "call-write", type = "function",
                            function = new { name, arguments = JsonSerializer.Serialize(new { path, content }) }
                        }
                    }
                },
                finish_reason = "tool_calls"
            }
        },
        usage = new { prompt_tokens = 0, completion_tokens = 0 }
    });

    private static string ModelReply(string content) => JsonSerializer.Serialize(new
    {
        model = "deepseek-chat",
        choices = new[] { new { message = new { role = "assistant", content }, finish_reason = "stop" } },
        usage = new { prompt_tokens = 7, completion_tokens = 3 }
    });

    // An HTTP fixture exercises the actual model adapter and runtime, not a live model or PA evidence.
    private static async Task ReplyToModelAsync(TcpListener listener, int count, CancellationToken token,
        Func<int, string, string>? respond = null)
    {
        for (var i = 0; i < count; i++)
        {
            using var client = await listener.AcceptTcpClientAsync(token);
            var stream = client.GetStream();
            var header = new List<byte>();
            var one = new byte[1];
            do
            {
                await stream.ReadExactlyAsync(one, token);
                header.Add(one[0]);
                Assert.True(header.Count <= 16384);
            }
            while (header.Count < 4 || header[^4] != 13 || header[^3] != 10 || header[^2] != 13 || header[^1] != 10);

            var lengthHeader = Assert.Single(Encoding.ASCII.GetString(header.ToArray())
                .Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
                .Where(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)));
            var length = int.Parse(lengthHeader.Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
            var payload = new byte[length];
            await stream.ReadExactlyAsync(payload, token);

            var body = respond?.Invoke(i, Encoding.UTF8.GetString(payload)) ?? ModelReply("DONE");
            var reply = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(reply), token);
        }
    }
}
