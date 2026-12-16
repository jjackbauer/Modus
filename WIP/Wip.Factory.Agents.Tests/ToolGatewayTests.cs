using Microsoft.Extensions.DependencyInjection;
using Wip.Builder;
using Wip.Abstractions.Capabilities;
using Wip.Abstractions.Identifiers;
using Wip.Factory.Agents.Core.Tools;
using Wip.Factory.Wip.Isolation;
using Xunit;

namespace Wip.Factory.Agents.Tests;

/// <summary>PA-08 supporting tests: the tool gateway refuses unsafe access and fails closed.</summary>
public sealed class ToolGatewayTests
{
    private static (string Root, CapabilityContext Context) Worktree()
    {
        var root = Path.Combine(Path.GetTempPath(), "factory-tools-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return (root, new CapabilityContext(new SessionId("session-tools"), root));
    }

    [Fact]
    public async Task ToolGateway_GivenRecursiveRustGlob_FindsNestedFilesWithinWorkspace()
    {
        var (root, context) = Worktree();
        Directory.CreateDirectory(Path.Combine(root, "src", "views"));
        await File.WriteAllTextAsync(Path.Combine(root, "src", "views", "sample.rs"), "needle");
        await File.WriteAllTextAsync(Path.Combine(root, "other.rs"), "needle");
        var search = new SearchTextTool();
        var result = await search.ExecuteAsync(new SearchTextRequest("needle", "src/**/*.rs"), context, CancellationToken.None);
        Assert.Equal("src/views/sample.rs:1: needle", Assert.Single(result.Matches));
        var all = await search.ExecuteAsync(new SearchTextRequest("needle", "**/*.rs"), context, CancellationToken.None);
        Assert.Equal(2, all.Matches.Count);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("[private-pattern", true)]
    public async Task ToolGateway_GivenInvalidSearchPattern_RejectsWithFixedNonSensitiveCategory(string pattern, bool regex)
    {
        var (root, context) = Worktree();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "sample.rs"), "needle");
            var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await new SearchTextTool().ExecuteAsync(new SearchTextRequest(pattern, "*.rs", Regex: regex), context, default));
            Assert.StartsWith("search-invalid-pattern:", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("private-pattern", error.Message, StringComparison.Ordinal);
            var result = await new SearchTextTool().ExecuteAsync(new SearchTextRequest("needle", "*.rs"), context, default);
            Assert.Single(result.Matches);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ToolGateway_GivenLongRustFile_CanReadBeyondFirstObservation()
    {
        var (root, context) = Worktree();
        await File.WriteAllTextAsync(Path.Combine(root, "sample.rs"), new string('x', 22000) + "\r\nneedle\nend");
        var request = System.Text.Json.JsonSerializer.Deserialize<ReadFileRequest>(
            """{"path":"sample.rs","startLine":2,"maxCharacters":6}""", System.Text.Json.JsonSerializerOptions.Web);
        var result = await new ReadFileTool().ExecuteAsync(request!, context, CancellationToken.None);
        Assert.Equal("needle", result.Content);
        Assert.True(result.Truncated);
        Assert.Equal(22012, result.TotalCharacters);
    }

    // Trial 49793965503 repeatedly exhausted patch-context and inspection budgets.
    // All tokens read from the same source revision must either apply together
    // or leave the file unchanged; a successful first edit cannot stale the rest.
    [Theory]
    [InlineData("batch", true)]
    [InlineData("single", true)]
    [InlineData("stale", false)]
    [InlineData("mixed-revision", false)]
    [InlineData("overlap", false)]
    [InlineData("wrong-file", false)]
    [InlineData("mixed", false)]
    public async Task ToolGateway_GivenApplyPatchConflict_UsesCompactTokensForAtomicSameRevisionEdits(string variant, bool accepted)
    {
        var (root, context) = Worktree();
        var path = Path.Combine(root, "sample.rs");
        const string original = "fn a() {\r\n    duplicate();\r\n}\r\nfn b() {\r\n    duplicate();\r\n}\r\n";
        await File.WriteAllTextAsync(path, original);
        await File.WriteAllTextAsync(Path.Combine(root, "other.rs"), original);
        var options = System.Text.Json.JsonSerializerOptions.Web;
        var reader = new ReadFileTool();
        var first = await reader.ExecuteAsync(new ReadFileRequest("sample.rs", 200, 2, 1), context, default);
        var second = await reader.ExecuteAsync(new ReadFileRequest("sample.rs", 200, 5, 1), context, default);
        string Token(ReadFileResult observed) => System.Text.Json.JsonSerializer.SerializeToElement(observed, options)
            .GetProperty("rangeToken").GetString()!;
        var a = Token(first);
        var b = Token(second);
        if (variant == "overlap") b = a;
        if (variant is "stale" or "mixed-revision") await File.AppendAllTextAsync(path, "// later revision\r\n");
        if (variant == "mixed-revision") a = Token(await reader.ExecuteAsync(new ReadFileRequest("sample.rs", 200, 2, 1), context, default));
        var before = await File.ReadAllTextAsync(path);
        var target = variant == "wrong-file" ? "other.rs" : "sample.rs";
        var batch = new[] { new { rangeToken = a, newText = "    fixed_a();\r\n" },
            new { rangeToken = b, newText = "    fixed_b();\r\n" } };
        var json = variant == "single"
            ? System.Text.Json.JsonSerializer.Serialize(new { path = target, rangeToken = a, newText = "    fixed_a();\r\n" })
            : variant == "mixed"
                ? System.Text.Json.JsonSerializer.Serialize(new { path = target, oldText = "duplicate();", newText = "bad", rangeEdits = batch })
                : System.Text.Json.JsonSerializer.Serialize(new { path = target, rangeEdits = batch });
        var request = System.Text.Json.JsonSerializer.Deserialize<PatchHunkRequest>(json, options)!;
        var tool = new ApplyPatchTool();
        if (accepted)
        {
            var result = await tool.ExecuteAsync(request, context, default);
            Assert.Equal(variant == "single" ? 1 : 2, result.HunkCount);
            Assert.Equal(variant == "single"
                ? "fn a() {\r\n    fixed_a();\r\n}\r\nfn b() {\r\n    duplicate();\r\n}\r\n"
                : "fn a() {\r\n    fixed_a();\r\n}\r\nfn b() {\r\n    fixed_b();\r\n}\r\n", await File.ReadAllTextAsync(path));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await tool.ExecuteAsync(request, context, default));
            Assert.Equal(before, await File.ReadAllTextAsync(path));
            Assert.Equal(original, await File.ReadAllTextAsync(Path.Combine(root, "other.rs")));
        }
    }

    [Fact]
    public async Task ToolGateway_GivenApplyPatchConflict_CanApplyDigestBoundRangeWithoutGuessingContext()
    {
        var (root, context) = Worktree();
        var path = Path.Combine(root, "sample.rs");
        const string original = "fn a() {\r\n    duplicate();\r\n}\r\nfn b() {\r\n    duplicate();\r\n}\r\n";
        await File.WriteAllTextAsync(path, original);
        var options = System.Text.Json.JsonSerializerOptions.Web;
        var read = System.Text.Json.JsonSerializer.Deserialize<ReadFileRequest>(
            """{"path":"sample.rs","startLine":5,"lineCount":1,"maxCharacters":200}""", options)!;
        var observed = await new ReadFileTool().ExecuteAsync(read, context, CancellationToken.None);
        Assert.Equal("    duplicate();\r\n", observed.Content);
        var record = System.Text.Json.JsonSerializer.SerializeToElement(observed, options);
        var rangeSha256 = record.GetProperty("rangeSha256").GetString();
        Assert.Matches("^sha256:[0-9a-f]{64}$", rangeSha256!);
        PatchHunkRequest Patch(int startLine, string newText) =>
            System.Text.Json.JsonSerializer.Deserialize<PatchHunkRequest>(
                System.Text.Json.JsonSerializer.Serialize(new { path = "sample.rs", startLine,
                    lineCount = 1, rangeSha256, newText }), options)!;
        var tool = new ApplyPatchTool();
        await File.WriteAllTextAsync(Path.Combine(root, "other.rs"), original);
        var differentFile = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await tool.ExecuteAsync(Patch(5, "    fixed();\r\n") with { Path = "other.rs" }, context, CancellationToken.None));
        Assert.Contains(ApplyPatchTool.ContextNotFoundCategory, differentFile.Message, StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllTextAsync(Path.Combine(root, "other.rs")));
        // A read may be shorter than requested. A partial line must never carry an edit digest.
        var truncated = await new ReadFileTool().ExecuteAsync(read with { MaxCharacters = 2 }, context, CancellationToken.None);
        Assert.Equal("  ", truncated.Content);
        Assert.True(truncated.Truncated);
        Assert.False(System.Text.Json.JsonSerializer.SerializeToElement(truncated, options).TryGetProperty("rangeSha256", out _));
        var mixed = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await tool.ExecuteAsync(Patch(5, "    fixed();\r\n") with { OldText = "duplicate();" }, context, CancellationToken.None));
        Assert.Contains(ApplyPatchTool.UnsupportedFormCategory, mixed.Message, StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllTextAsync(path));
        // A digest observed for one occurrence cannot authorize another identical occurrence.
        var wrong = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await tool.ExecuteAsync(Patch(2, "    fixed();\r\n"), context, CancellationToken.None));
        Assert.Contains(ApplyPatchTool.ContextNotFoundCategory, wrong.Message, StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllTextAsync(path));
        await tool.ExecuteAsync(Patch(5, "    fixed();\r\n"), context, CancellationToken.None);
        const string expected = "fn a() {\r\n    duplicate();\r\n}\r\nfn b() {\r\n    fixed();\r\n}\r\n";
        Assert.Equal(expected, await File.ReadAllTextAsync(path));
        var stale = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await tool.ExecuteAsync(Patch(5, "    stale();\r\n"), context, CancellationToken.None));
        Assert.Contains(ApplyPatchTool.ContextNotFoundCategory, stale.Message, StringComparison.Ordinal);
        Assert.Equal(expected, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task ToolGateway_GivenLongRustFile_RequestedRangeNearEofReturnsActualDigestBoundLines()
    {
        var (root, context) = Worktree();
        var file = Path.Combine(root, "short.rs");
        const string original = "mod store;\r\nmod task_model;\r\npub use store::*;\r\n";
        await File.WriteAllTextAsync(file, original);
        var read = new ReadFileTool();
        var observed = await read.ExecuteAsync(new ReadFileRequest("short.rs", 200, 2, 20), context, CancellationToken.None);
        Assert.Equal("mod task_model;\r\npub use store::*;\r\n", observed.Content);
        Assert.Equal(2, observed.StartLine);
        Assert.Equal(2, observed.LineCount);
        Assert.False(observed.Truncated);
        Assert.Matches("^sha256:[0-9a-f]{64}$", observed.RangeSha256!);
        var tool = new ApplyPatchTool();
        var wrong = new PatchHunkRequest("short.rs", null)
        {
            StartLine = 2, LineCount = 20, RangeSha256 = observed.RangeSha256, NewText = "mod other;\r\n"
        };
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await tool.ExecuteAsync(wrong, context, CancellationToken.None));
        Assert.Contains(ApplyPatchTool.ContextNotFoundCategory, refused.Message, StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllTextAsync(file));
        await tool.ExecuteAsync(wrong with { LineCount = observed.LineCount }, context, CancellationToken.None);
        Assert.Equal("mod store;\r\nmod other;\r\n", await File.ReadAllTextAsync(file));

        var eof = await read.ExecuteAsync(new ReadFileRequest("short.rs", 200, 10, 20), context, CancellationToken.None);
        Assert.Empty(eof.Content);
        Assert.Null(eof.RangeSha256);
        var bounded = await read.ExecuteAsync(new ReadFileRequest("short.rs", 14, 1, 20), context, CancellationToken.None);
        Assert.Equal("mod store;\r\n", bounded.Content);
        Assert.Equal(1, bounded.LineCount);
        Assert.NotNull(bounded.RangeSha256);
        Assert.True(bounded.Truncated);
    }

    [Fact]
    public async Task ToolGateway_GivenCargoWorkspace_SearchesRustByDefaultAndRespectsExplicitGlob()
    {
        var (root, context) = Worktree();
        await File.WriteAllTextAsync(Path.Combine(root, "Cargo.toml"), "[package]");
        await File.WriteAllTextAsync(Path.Combine(root, "sample.rs"), "one\nneedle");
        await File.WriteAllTextAsync(Path.Combine(root, "sample.cs"), "needle");
        Directory.CreateDirectory(Path.Combine(root, "target"));
        await File.WriteAllTextAsync(Path.Combine(root, "target", "generated.rs"), "needle");
        var search = new SearchTextTool();
        var hits = await search.ExecuteAsync(new SearchTextRequest("needle"), context, CancellationToken.None);
        Assert.Equal("sample.rs:2: needle", Assert.Single(hits.Matches));
        var other = await search.ExecuteAsync(new SearchTextRequest("needle", "*.cs"), context, CancellationToken.None);
        Assert.Equal("sample.cs:1: needle", Assert.Single(other.Matches));
        var listed = await new ListFilesTool().ExecuteAsync(new ListFilesRequest("."), context, default);
        Assert.DoesNotContain("target/generated.rs", listed.Entries);
    }


    [Fact]
    public async Task ToolGateway_GivenLargeSourceInventory_ReturnsBoundedValidWireObservation()
    {
        var (root, context) = Worktree();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "Cargo.toml"), "[package]");
            for (int i = 0; i < 200; i++)
                await File.WriteAllTextAsync(Path.Combine(root, $"source-{i:D3}-{new string('x', 80)}.rs"), "needle");
            var result = await new ListFilesTool().ExecuteAsync(new ListFilesRequest(".", 1000), context, default);
            var serialized = System.Text.Json.JsonSerializer.Serialize(result, System.Text.Json.JsonSerializerOptions.Web);
            Assert.True(serialized.Length <= 7600, $"List observation exceeded the wire bound: {serialized.Length}");
            Assert.True(result.Truncated);
            Assert.NotEmpty(result.Entries);
            Assert.Equal(result.Entries.OrderBy(static name => name, StringComparer.Ordinal), result.Entries);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ToolGateway_GivenCanceledSourceInventory_StopsBeforeTraversal()
    {
        var (root, context) = Worktree();
        try
        {
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await new ListFilesTool().ExecuteAsync(new ListFilesRequest("."), context, canceled.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await new SearchTextTool().ExecuteAsync(new SearchTextRequest("needle"), context, canceled.Token));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ToolGateway_GivenOversizedSearchMatch_RetainsLocationInsideWireBound()
    {
        var (root, context) = Worktree();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "long.rs"), "needle " + new string('<', 10000));
            var result = await new SearchTextTool().ExecuteAsync(new SearchTextRequest("needle", "*.rs"), context, default);
            var serialized = System.Text.Json.JsonSerializer.Serialize(result, System.Text.Json.JsonSerializerOptions.Web);
            Assert.True(serialized.Length <= 7600, $"Search observation exceeded the wire bound: {serialized.Length}");
            Assert.True(result.Truncated);
            Assert.StartsWith("long.rs:1: ", Assert.Single(result.Matches), StringComparison.Ordinal);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ToolGateway_GivenLinkedDirectory_DoesNotDiscloseForeignInventory()
    {
        var (root, context) = Worktree();
        var (foreign, _) = Worktree();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(foreign, "foreign-probe.rs"), "needle");
            await File.WriteAllTextAsync(Path.Combine(root, "Cargo.toml"), "[package]");
            await File.WriteAllTextAsync(Path.Combine(root, "local.rs"), "needle");
            var link = Path.Combine(root, "linked");
            if (OperatingSystem.IsWindows())
            {
                // A directory junction is supported on the actual Windows CI volume
                // without relying on the symbolic-link creation privilege.
                var info = new System.Diagnostics.ProcessStartInfo("cmd.exe")
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
                };
                foreach (var argument in new[] { "/d", "/c", "mklink", "/J", link, foreign })
                    info.ArgumentList.Add(argument);
                using var process = System.Diagnostics.Process.Start(info)!;
                await process.WaitForExitAsync();
                Assert.Equal(0, process.ExitCode);
            }
            else Directory.CreateSymbolicLink(link, foreign);
            var inventory = await new ListFilesTool().ExecuteAsync(new ListFilesRequest("."), context, default);
            Assert.DoesNotContain(inventory.Entries, name => name.Contains("foreign-probe", StringComparison.Ordinal));
            var search = await new SearchTextTool().ExecuteAsync(new SearchTextRequest("needle"), context, default);
            Assert.Equal("local.rs:1: needle", Assert.Single(search.Matches));
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await new ListFilesTool().ExecuteAsync(new ListFilesRequest("linked"), context, default));
        }
        finally
        {
            var link = Path.Combine(root, "linked");
            if (Directory.Exists(link)) Directory.Delete(link);
            Directory.Delete(root, true);
            Directory.Delete(foreign, true);
        }
    }

    // Trial 49780449747 disabled the library test target, so Cargo exited zero
    // without executing the model's unit tests. Preserve the true process exit
    // while making the absence of tests explicit to the implementing agent.
    [Theory]
    [InlineData(false, "no-tests")]
    [InlineData(true, "passed")]
    public async Task ToolGateway_GivenCargoWorkspace_DistinguishesZeroTestsFromSuccessfulTests(bool enabled, string expected)
    {
        var (root, context) = Worktree();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "Cargo.toml"),
                "[package]\nname = \"test-observation\"\nversion = \"0.1.0\"\nedition = \"2021\"\n[lib]\ntest = "
                + (enabled ? "true" : "false") + "\n");
            Directory.CreateDirectory(Path.Combine(root, "src"));
            await File.WriteAllTextAsync(Path.Combine(root, "src", "lib.rs"),
                "#[test] fn actual_test() { assert_eq!(2 + 2, 4); }\n");
            await File.WriteAllTextAsync(Path.Combine(root, "src", "main.rs"), "fn main() {}\n");
            var result = await RunCommandTool.ForCargo().ExecuteAsync(new RunCommandRequest("test", []), context, default);
            var wire = System.Text.Json.JsonSerializer.SerializeToElement(result, System.Text.Json.JsonSerializerOptions.Web);
            Assert.Equal(0, wire.GetProperty("exitCode").GetInt32());
            Assert.Equal(expected, wire.GetProperty("cargoTestOutcome").GetString());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // Trial 49782734256 repeatedly failed E0308 on FLTK mutable reference calls.
    // Short rustc output omitted the expected/found type and local declaration.
    // Trial 49785364116 called Cargo repeatedly before any manifest was written.
    // No invocation may occur; absence is a recoverable workspace observation,
    // while an invalid or forbidden command still remains a refusal.
    [Fact]
    public async Task ToolGateway_GivenCargoWorkspace_ReportsMissingManifestWithoutStartingProcess()
    {
        var (root, context) = Worktree();
        try
        {
            var tool = RunCommandTool.ForCargo();
            var observed = await tool.ExecuteAsync(new RunCommandRequest("test", []), context, default);
            var wire = System.Text.Json.JsonSerializer.SerializeToElement(observed, System.Text.Json.JsonSerializerOptions.Web);
            Assert.Equal(System.Text.Json.JsonValueKind.Null, wire.GetProperty("exitCode").ValueKind);
            Assert.False(wire.GetProperty("isolationApplied").GetBoolean());
            Assert.Equal("not-started:manifest-missing", wire.GetProperty("commandState").GetString());
            Assert.Equal("not-run", wire.GetProperty("cargoTestOutcome").GetString());
            Assert.Contains("Cargo.toml", observed.StandardError, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(root, "target")));
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await tool.ExecuteAsync(new RunCommandRequest("run", []), context, default));
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await tool.ExecuteAsync(new RunCommandRequest("test", ["--unlocked"]), context, default));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CompilerContext_GivenAmbiguousPartialEq_ReportsCompetingImplementationsAndRequiredType()
    {
        using var diagnostic = System.Text.Json.JsonDocument.Parse("""
            {"children":[
              {"level":"note","message":"multiple `impl`s satisfying `usize: PartialEq<_>` found in the following crates: `core`, `serde_json`:\n- impl PartialEq for usize;\n- impl PartialEq<Value> for usize;","spans":[]},
              {"level":"note","message":"required for `Vec<usize>` to implement `PartialEq<Vec<_>>`","spans":[]},
              {"level":"note","message":"unrelated arbitrary note /private/path","spans":[]}
            ]}
            """);
        var context = RunCommandTool.RelatedCompilerContext(diagnostic.RootElement);
        Assert.Contains("multiple `impl`s satisfying `usize: PartialEq<_>`", context, StringComparison.Ordinal);
        Assert.Contains("required for `Vec<usize>` to implement `PartialEq<Vec<_>>`", context, StringComparison.Ordinal);
        Assert.DoesNotContain("/private/path", context, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ToolGateway_GivenCargoWorkspace_PreservesCompilerTypeContextWithoutSourceComments()
    {
        var (root, context) = Worktree();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "Cargo.toml"),
                "[package]\nname = \"type-observation\"\nversion = \"0.1.0\"\nedition = \"2021\"\n");
            Directory.CreateDirectory(Path.Combine(root, "src"));
            await File.WriteAllTextAsync(Path.Combine(root, "src", "main.rs"),
                "fn label(value: &mut String) { value.clear(); } // private-marker\n"
                + "fn main() { let value = String::new(); label(&value); } // private-marker\n");
            var result = await RunCommandTool.ForCargo().ExecuteAsync(new RunCommandRequest("test", []), context, default);
            Assert.Equal(101, result.ExitCode);
            Assert.Contains("E0308", result.StandardError, StringComparison.Ordinal);
            Assert.Contains("expected mutable reference", result.StandardError, StringComparison.Ordinal);
            Assert.Contains("found reference", result.StandardError, StringComparison.Ordinal);
            Assert.Contains("fn label(value: &mut String)", result.StandardError, StringComparison.Ordinal);
            Assert.DoesNotContain("private-marker", result.StandardError, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ToolGateway_GivenCargoWorkspace_KeepsLargeCompilerFailureAsValidBoundedJson()
    {
        var (root, context) = Worktree();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "Cargo.toml"),
                "[package]\nname = \"compiler-observation\"\nversion = \"0.1.0\"\nedition = \"2021\"\n");
            Directory.CreateDirectory(Path.Combine(root, "src"));
            await File.WriteAllTextAsync(Path.Combine(root, "src", "main.rs"), "fn main() {\n" +
                string.Join("\n", Enumerable.Range(0, 180).Select(i => $"missing_symbol_{i:D3}_with_long_name();")) + "\n}\n");

            var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
            var builder = new global::Wip.Builder.WipBuilder(services);
            var id = new CapabilityId("factory.tool.run-command");
            builder.AddTool<RunCommandTool, RunCommandRequest, RunCommandResult>(id, "bounded Cargo",
                new CapabilityVersion("1.0.0"));
            services.AddTransient<RunCommandTool>(_ => RunCommandTool.ForCargo());
            await using var provider = services.BuildServiceProvider();
            var invoker = new global::Wip.Runtime.Runtime.RuntimeToolInvoker(provider, builder.CapabilityDescriptors);
            var result = await invoker.InvokeAsync(new global::Wip.Abstractions.Chat.ToolCall("compile", id.Value,
                System.Text.Json.JsonSerializer.SerializeToElement(new { subcommand = "test", arguments = Array.Empty<string>() })),
                context, CancellationToken.None);

            Assert.False(result.IsError, result.Content);
            using var observation = System.Text.Json.JsonDocument.Parse(result.Content);
            var data = observation.RootElement;
            Assert.Equal(101, data.GetProperty("exitCode").GetInt32());
            Assert.True(data.GetProperty("isolationApplied").GetBoolean());
            Assert.False(data.GetProperty("terminatedByWallTime").GetBoolean());
            Assert.Contains("E0425", data.GetProperty("standardError").GetString()!, StringComparison.Ordinal);
            Assert.Contains("missing_symbol_000", data.GetProperty("standardError").GetString()!, StringComparison.Ordinal);
            Assert.InRange(result.Content.Length, 1, 8000);
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ToolGateway_GivenCargoWorkspace_LargeReadRangeSurvivesRuntimeWireBoundWithExactEditToken()
    {
        // The real runtime truncates oversized serialized observations. A long UTF-8 source
        // range must be reduced on whole-line boundaries before serialization, not cut mid-JSON.
        var (root, context) = Worktree();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "Cargo.toml"), "[package]");
            Directory.CreateDirectory(Path.Combine(root, "src"));
            const string relative = "src/app.rs";
            var path = Path.Combine(root, "src", "app.rs");
            var source = string.Concat(Enumerable.Range(0, 80).Select(i =>
                "// " + i.ToString("D2") + " " + new string('\u00e9', 96) + " \"quote\"\r\n"));
            await File.WriteAllTextAsync(path, source);
            var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
            var builder = new global::Wip.Builder.WipBuilder(services);
            var id = new CapabilityId("factory.tool.read-file");
            builder.AddTool<ReadFileTool, ReadFileRequest, ReadFileResult>(id, "bounded source", new CapabilityVersion("1.0.0"));
            await using var provider = services.BuildServiceProvider();
            var invoker = new global::Wip.Runtime.Runtime.RuntimeToolInvoker(provider, builder.CapabilityDescriptors);
            var result = await invoker.InvokeAsync(new global::Wip.Abstractions.Chat.ToolCall("range", id.Value,
                System.Text.Json.JsonSerializer.SerializeToElement(new { path = relative, startLine = 1, lineCount = 80, maxCharacters = 16000 })),
                context, default);
            Assert.False(result.IsError, result.Content);
            using var document = System.Text.Json.JsonDocument.Parse(result.Content);
            var observation = document.RootElement;
            Assert.InRange(result.Content.Length, 1, 8000);
            Assert.True(observation.GetProperty("truncated").GetBoolean());
            int lines = observation.GetProperty("lineCount").GetInt32();
            Assert.InRange(lines, 1, 79);
            Assert.Equal(1, observation.GetProperty("startLine").GetInt32());
            var exact = observation.GetProperty("content").GetString()!;
            Assert.Equal(string.Concat(source.Split('\n').Take(lines).Select(line => line + "\n")), exact);
            var digest = observation.GetProperty("rangeSha256").GetString()!;
            Assert.Matches("^sha256:[0-9a-f]{64}$", digest);
            await new ApplyPatchTool().ExecuteAsync(new PatchHunkRequest(relative, null)
            { StartLine = 1, LineCount = lines, RangeSha256 = digest, NewText = "// repaired\r\n" }, context, default);
            Assert.Equal("// repaired\r\n" + source[exact.Length..], await File.ReadAllTextAsync(path));

            // Even a non-range observation must remain parseable without an edit authorization.
            var fragment = await invoker.InvokeAsync(new global::Wip.Abstractions.Chat.ToolCall("fragment", id.Value,
                System.Text.Json.JsonSerializer.SerializeToElement(new { path = relative, maxCharacters = 200000 })),
                context, default);
            Assert.False(fragment.IsError, fragment.Content);
            using var fragmentJson = System.Text.Json.JsonDocument.Parse(fragment.Content);
            Assert.InRange(fragment.Content.Length, 1, 8000);
            Assert.True(fragmentJson.RootElement.GetProperty("truncated").GetBoolean());
            Assert.False(fragmentJson.RootElement.TryGetProperty("rangeSha256", out _));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ToolGateway_GivenCargoWorkspace_MissingSourceIsAnObservationWithoutAnEditToken()
    {
        var (root, context) = Worktree();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "src"));
            await File.WriteAllTextAsync(Path.Combine(root, "src", "empty.rs"), string.Empty);
            var tool = new ReadFileTool();
            foreach (var path in new[] { "src/ui.rs", "src/views/missing.rs" })
            {
                var result = await tool.ExecuteAsync(new ReadFileRequest(path, 200, 1, 5), context, default);
                var observed = System.Text.Json.JsonSerializer.SerializeToElement(result, System.Text.Json.JsonSerializerOptions.Web);
                Assert.False(observed.GetProperty("exists").GetBoolean());
                Assert.Equal(path, result.Path);
                Assert.Empty(result.Content);
                Assert.Null(result.RangeSha256);
                Assert.False(File.Exists(Path.Combine(root, path)), "A read must never create a missing file.");
            }
            var empty = await tool.ExecuteAsync(new ReadFileRequest("src/empty.rs", 200, 1, 5), context, default);
            Assert.True(System.Text.Json.JsonSerializer.SerializeToElement(empty, System.Text.Json.JsonSerializerOptions.Web).GetProperty("exists").GetBoolean());
            Assert.Null(empty.RangeSha256);
            var denied = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await tool.ExecuteAsync(new ReadFileRequest("../missing.rs"), context, default));
            Assert.Contains(WorkspacePaths.OutsideWorktreeCategory, denied.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ToolGateway_GivenAbsolutePath_IsRefused()
    {
        var (_, context) = Worktree();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new ReadFileTool().ExecuteAsync(new ReadFileRequest(@"C:\Windows\win.ini"), context, CancellationToken.None));

        Assert.Contains(WorkspacePaths.OutsideWorktreeCategory, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ToolGateway_GivenTraversalPath_IsRefused()
    {
        var (_, context) = Worktree();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new ReadFileTool().ExecuteAsync(new ReadFileRequest("../../etc/passwd"), context, CancellationToken.None));

        Assert.Contains(WorkspacePaths.OutsideWorktreeCategory, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ToolGateway_GivenApplyPatchConflict_RefusesAtomically()
    {
        var (root, context) = Worktree();
        var file = Path.Combine(root, "Program.cs");
        await File.WriteAllTextAsync(file, "class A\n{\n    int X = 1;\n}\n");

        var conflict = """
            @@ -1,2 +1,2 @@
             class B
            -{
            +{
            """;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new ApplyPatchTool().ExecuteAsync(new PatchHunkRequest("Program.cs", conflict), context, CancellationToken.None));

        Assert.Contains(ApplyPatchTool.ContextNotFoundCategory, error.Message, StringComparison.Ordinal);
        // Atomic: the file is untouched.
        Assert.Equal("class A\n{\n    int X = 1;\n}\n", await File.ReadAllTextAsync(file));
    }

    [Theory]
    [InlineData("header")]
    [InlineData("")]
    [InlineData("+literal")]
    [InlineData("-literal")]
    public async Task ToolGateway_GivenUnifiedContext_PreservesEveryCharacter(string contextLine)
    {
        var (root, context) = Worktree();
        var file = Path.Combine(root, "sample.txt");
        await File.WriteAllTextAsync(file, $"{contextLine}\nbefore\nend\n");
        var diff = $"@@ -1,3 +1,3 @@\n {contextLine}\n-before\n+after\n end\n";
        var result = await new ApplyPatchTool().ExecuteAsync(
            new PatchHunkRequest("sample.txt", diff), context, CancellationToken.None);
        Assert.Equal(1, result.HunkCount);
        Assert.Equal($"{contextLine}\nafter\nend\n", await File.ReadAllTextAsync(file));
    }

    [Theory]
    [InlineData("unique", "updated", true)]
    [InlineData("repeat", "updated", false)]
    [InlineData("missing", "updated", false)]
    [InlineData("", "updated", false)]
    [InlineData("unique", "unique", false)]
    public async Task ToolGateway_GivenUnifiedContext_ExactEditRequiresOneMatchAndAChange(
        string oldText, string newText, bool accepted)
    {
        var (root, context) = Worktree();
        var file = Path.Combine(root, "sample.rs");
        const string before = "repeat\r\nunique\r\nrepeat\r\n";
        await File.WriteAllTextAsync(file, before);
        var json = System.Text.Json.JsonSerializer.Serialize(new { path = "sample.rs", oldText, newText });
        var request = System.Text.Json.JsonSerializer.Deserialize<PatchHunkRequest>(json, System.Text.Json.JsonSerializerOptions.Web)!;
        var tool = new ApplyPatchTool();
        if (accepted)
        {
            var result = await tool.ExecuteAsync(request, context, default);
            Assert.Equal(1, result.HunkCount);
            Assert.Equal("repeat\r\nupdated\r\nrepeat\r\n", await File.ReadAllTextAsync(file));
        }
        else
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await tool.ExecuteAsync(request, context, default));
            var expected = oldText switch
            {
                "repeat" => "old-text-ambiguous",
                "missing" => "old-text-not-found",
                "unique" => "old-text-unchanged",
                _ => ApplyPatchTool.UnsupportedFormCategory
            };
            Assert.Contains(expected, error.Message, StringComparison.Ordinal);
            Assert.Equal(before, await File.ReadAllTextAsync(file));
        }
    }

    [Fact]
    public async Task ToolGateway_GivenMatchingPatch_AppliesAllHunks()
    {
        var (root, context) = Worktree();
        var file = Path.Combine(root, "Program.cs");
        await File.WriteAllTextAsync(file, "class A\n{\n    int X = 1;\n}\n");

        var patch = """
            @@ -3,1 +3,1 @@
            -    int X = 1;
            +    int X = 2;
            """;

        var result = await new ApplyPatchTool().ExecuteAsync(new PatchHunkRequest("Program.cs", patch), context, CancellationToken.None);

        Assert.Equal(1, result.HunkCount);
        Assert.Contains("int X = 2;", await File.ReadAllTextAsync(file), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ToolGateway_GivenSearchText_RespectsMatchCap()
    {
        var (root, context) = Worktree();
        for (var i = 0; i < 10; i++)
        {
            await File.WriteAllTextAsync(Path.Combine(root, $"F{i}.cs"), "// needle\n");
        }

        var result = await new SearchTextTool().ExecuteAsync(
            new SearchTextRequest("needle", MaxMatches: 3), context, CancellationToken.None);

        Assert.Equal(3, result.Matches.Count);
        Assert.True(result.Truncated);
    }

    [Fact]
    public async Task ToolGateway_GivenReadFile_TruncatesAndReportsTruncation()
    {
        var (root, context) = Worktree();
        await File.WriteAllTextAsync(Path.Combine(root, "big.txt"), new string('x', 5000));

        var result = await new ReadFileTool().ExecuteAsync(new ReadFileRequest("big.txt", MaxCharacters: 100), context, CancellationToken.None);

        Assert.Equal(100, result.Content.Length);
        Assert.True(result.Truncated);
        Assert.Equal(5000, result.TotalCharacters);
    }

    [Fact]
    public async Task ToolGateway_GivenSubcommandOutsideAllowlist_IsRefused()
    {
        var (_, context) = Worktree();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new RunCommandTool().ExecuteAsync(new RunCommandRequest("nuget", ["push", "x.nupkg"]), context, CancellationToken.None));

        Assert.Contains(RunCommandTool.SubcommandNotAllowedCategory, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ToolGateway_GivenShellMetacharacters_TreatsThemAsLiterals()
    {
        var (root, context) = Worktree();
        var marker = Path.Combine(root, "escaped.txt");

        // If the argument were handed to a shell, this would create the marker file. It is an argument
        // vector, so MSBuild simply fails to find a project by that name.
        var result = await new RunCommandTool().ExecuteAsync(
            new RunCommandRequest("build", [$"; touch {marker}"]), context, CancellationToken.None);

        Assert.False(File.Exists(marker), "a shell metacharacter was interpreted");
        Assert.True(result.ExitCode is null or not 0, "the metacharacter argument should not succeed as a project");
        Assert.True(result.IsolationApplied);
    }
    [Fact]
    public async Task ToolGateway_GivenNoWorktree_FailsWithoutWriting()
    {
        var context = new CapabilityContext(new SessionId("session-none"), string.Empty);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await new WriteWorkspaceFileTool().ExecuteAsync(new WriteFileRequest("a.txt", "x"), context, CancellationToken.None));

        Assert.Contains(WriteWorkspaceFileTool.NoWorktreeCategory, error.Message, StringComparison.Ordinal);
    }
}
