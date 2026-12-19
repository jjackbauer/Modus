using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Wip.Factory.Host.Factory;

/// <summary>Run only the installed operator driver, outside the product tree, on a dedicated desktop.</summary>
internal static class DesktopContractRunner
{
    internal static string DriverFailure(string evidence, AcceptanceContract? contract = null, string? binaryHash = null)
    {
        try
        {
            var record = Directory.EnumerateFiles(evidence, "candidate-exit-*.json")
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (record is null)
                return DesktopFailure(evidence, contract, binaryHash) ?? "desktop-driver-failed:evidence=" + evidence;
            using var document = JsonDocument.Parse(File.ReadAllText(record));
            var root = document.RootElement;
            // Python reports Windows process status as a DWORD, including 0xC0000005.
            if (!root.GetProperty("exitCode").TryGetInt64(out var code) || code < int.MinValue || code > uint.MaxValue)
                return "desktop-driver-failed:evidence=" + evidence;
            var digest = root.GetProperty("stderrSha256").GetString();
            if (digest is null || !System.Text.RegularExpressions.Regex.IsMatch(digest, @"\A[0-9a-f]{64}\z"))
                return "desktop-driver-failed:evidence=" + evidence;

            var suffix = Path.GetFileNameWithoutExtension(record)["candidate-exit-".Length..];
            var stderrPath = Path.Combine(evidence, $"candidate-stderr-{suffix}.log");
            if (!File.Exists(stderrPath)) return "desktop-driver-failed:evidence=" + evidence;
            var stderrBytes = File.ReadAllBytes(stderrPath);
            var observedDigest = Convert.ToHexString(SHA256.HashData(stderrBytes)).ToLowerInvariant();
            if (!StringComparer.Ordinal.Equals(observedDigest, digest))
                return "desktop-driver-failed:evidence=" + evidence;

            const string openGlFailure = "Error: OpenGL(PainterError(\"egui_glow requires opengl 2.0+. \"))";
            const string wgpuFailure = "Error: Wgpu(NoSuitableAdapterFound)";
            var stderr = System.Text.Encoding.UTF8.GetString(stderrBytes);
            // A zero exit is not GUI evidence. Distinguish the observed initial clean exit
            // from a later shutdown or an unknown driver failure; the operator may rework it,
            // but it can never satisfy the coverage check.
            var driverLog = Path.Combine(evidence, "driver.log");
            var cleanInitialExit = code == 0 && suffix == "0" && stderrBytes.Length == 0
                && !Directory.EnumerateFiles(evidence, "AC-*.png").Any()
                && File.Exists(driverLog)
                && File.ReadLines(driverLog).LastOrDefault(static line => !string.IsNullOrWhiteSpace(line))
                    == $"RuntimeError: desktop-process-exited:0:stderr-sha256={digest}";
            var accessViolation = code == 0xC0000005L && stderrBytes.Length == 0 && File.Exists(driverLog)
                && File.ReadLines(driverLog).LastOrDefault(static line => !string.IsNullOrWhiteSpace(line))
                    == $"RuntimeError: desktop-process-exited:{code}:stderr-sha256={digest}";
            var nullWidget = code == 101 && suffix == "0" && stderrBytes.Length < 4096
                && !Directory.EnumerateFiles(evidence, "AC-*.png").Any()
                && stderr.Replace('\\', '/').Contains("/fltk-1.5.24/src/widget.rs:100:9:", StringComparison.Ordinal)
                && stderr.Split('\n').Any(line => line.TrimEnd('\r') == "assertion failed: !w.is_null()")
                && File.Exists(driverLog) && File.ReadLines(driverLog).LastOrDefault(line => !string.IsNullOrWhiteSpace(line))
                    == $"RuntimeError: desktop-process-exited:101:stderr-sha256={digest}";
            var stackOverflow = code == 0xC00000FDL && suffix == "0" && stderrBytes.Length is > 0 and < 256
                && !Directory.EnumerateFiles(evidence, "AC-*.png").Any()
                && System.Text.RegularExpressions.Regex.IsMatch(stderr,
                    @"\A\r?\nthread 'main' \([0-9]{1,10}\) has overflowed its stack\r?\n\z")
                && File.Exists(driverLog) && File.ReadLines(driverLog).LastOrDefault(line => !string.IsNullOrWhiteSpace(line))
                    == $"RuntimeError: desktop-process-exited:{code}:stderr-sha256={digest}";
            var cause = stackOverflow ? ";cause=windows-startup-stack-overflow"
                : nullWidget ? ";cause=fltk-null-widget"
                : accessViolation ? ";cause=windows-access-violation"
                : stderr is openGlFailure or openGlFailure + "\n" or openGlFailure + "\r\n"
                ? ";cause=opengl-2-unavailable"
                : stderr is wgpuFailure or wgpuFailure + "\n" or wgpuFailure + "\r\n"
                    ? ";cause=wgpu-adapter-unavailable"
                    : cleanInitialExit ? ";cause=clean-exit-before-first-observation" : string.Empty;
            return $"desktop-driver-failed:candidate-exit={code};stderr=sha256:{digest}{cause};evidence={evidence}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentOutOfRangeException)
        {
            return "desktop-driver-failed:evidence=" + evidence;
        }
    }

    // Bind a failed observation or a timed-out native close to the verified prefix.
    // Candidate stdout/stderr cannot classify either failure.
    private static string? DesktopFailure(string evidence, AcceptanceContract? contract, string? binaryHash)
    {
        if (contract is null || contract.Desktop is not { Count: > 0 } plan || binaryHash is null ||
            plan.Where((scenario, index) => !scenario.Valid(index)).Any())
            return null;
        var log = Path.Combine(evidence, "driver.log");
        var last = File.ReadLines(log).LastOrDefault(static line => !string.IsNullOrWhiteSpace(line));
        bool closing = last == "RuntimeError: desktop-close-timeout";
        if (!closing && last != "RuntimeError: desktop-observation-mismatch")
            return null;
        using var identity = JsonDocument.Parse(File.ReadAllText(Path.Combine(evidence, "identity.json")));
        if (identity.RootElement.GetProperty("contractDigest").GetString() != contract.Digest ||
            identity.RootElement.GetProperty("sha256").GetString() != binaryHash ||
            !System.Text.RegularExpressions.Regex.IsMatch(binaryHash, @"\A[0-9a-f]{64}\z"))
            return null;

        var pngs = Directory.GetFiles(evidence, "AC-*.png").Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        var texts = Directory.GetFiles(evidence, "AC-*.txt").Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        if (pngs.Count == 0 || pngs.Count != texts.Count) return null;
        foreach (var scenario in plan)
        {
            var checks = new List<string>();
            for (int i = 0; i < scenario.Steps.Count; i++)
            {
                static bool Observed(string step) => step.StartsWith("see:", StringComparison.Ordinal)
                    || step.StartsWith("absent:", StringComparison.Ordinal);
                var step = scenario.Steps[i];
                if (!Observed(step)) continue;
                checks.Add(step);
                if (i + 1 < scenario.Steps.Count && Observed(scenario.Steps[i + 1])) continue;
                var prefix = $"{scenario.Id}-{i}";
                if (!pngs.Remove(prefix + ".png") || !texts.Remove(prefix + ".txt")) return null;
                var frame = new FileInfo(Path.Combine(evidence, prefix + ".png"));
                var ocr = new FileInfo(Path.Combine(evidence, prefix + ".txt"));
                if (frame.Length is < 8 or > 16_777_216 || ocr.Length > 65_536 ||
                    frame.Attributes.HasFlag(FileAttributes.ReparsePoint) || ocr.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    return null;
                var frameBytes = File.ReadAllBytes(frame.FullName);
                var ocrBytes = File.ReadAllBytes(ocr.FullName);
                if (!frameBytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                    return null;
                var observedText = System.Text.Encoding.UTF8.GetString(ocrBytes);
                var matches = observedText.Length > 0 && checks.All(check =>
                    observedText.Contains(check[(check.IndexOf(':') + 1)..], StringComparison.OrdinalIgnoreCase)
                    == check.StartsWith("see:", StringComparison.Ordinal));
                checks.Clear();
                if (closing)
                {
                    if (!matches) return null;
                    if (pngs.Count != 0) continue;
                    int next = Array.IndexOf(plan.ToArray(), scenario) + 1;
                    if (i + 1 != scenario.Steps.Count ||
                        next < plan.Count && plan[next].Steps.FirstOrDefault() != "restart") return null;
                }
                else if (matches) continue;
                // The driver stops on its first mismatch. A later capture or an
                // unmatched prefix is inconsistent evidence, and cannot grant rework.
                if (pngs.Count != 0 || texts.Count != 0) return null;
                static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                string cause = closing ? "desktop-close-timeout" : "desktop-observation-mismatch";
                return $"desktop-driver-failed:cause={cause};scenario={scenario.Id};step={i};" +
                    $"binary=sha256:{binaryHash};frame=sha256:{Sha(frameBytes)};ocr=sha256:{Sha(ocrBytes)};evidence={evidence}";
            }
        }
        return null;
    }

    internal static async Task<ContractRunResult> RunAsync(
        AcceptanceContract contract, string worktree, CancellationToken cancellationToken,
        DesktopDesign? design = null, string phase = "review", string priority = "high")
    {
        ContractRunResult Refuse(string reason) => new(false,
            [new ScenarioResult("desktop", false, null, reason, null)], contract.Digest);

        var plan = contract.Desktop;
        if (plan is not { Count: > 0 } || plan.Where((scenario, index) => !scenario.Valid(index)).Any())
            return Refuse("invalid-desktop-plan");

        if (design is not null && (design.Contract != contract.Digest || !DesktopDesign.Matches(worktree,design.SourceHash)))
            return Refuse("approved-design-mismatch");
        var output = Path.Combine(Path.GetFullPath(worktree), "target", "release");
        if (!Directory.Exists(output)) return Refuse("cargo-release-missing");
        var binaries = Directory.GetFiles(output).Where(path => OperatingSystem.IsWindows()
            ? path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            : !Path.HasExtension(path) && (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0).ToArray();
        if (binaries.Length != 1 || File.GetAttributes(binaries[0]).HasFlag(FileAttributes.ReparsePoint))
            return Refuse("expected-one-native-binary");

        var hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(binaries[0], cancellationToken)
            .ConfigureAwait(false))).ToLowerInvariant();
        var evidence = Directory.CreateTempSubdirectory("factory-gui-").FullName;
        await File.WriteAllTextAsync(Path.Combine(evidence, "identity.json"),
            JsonSerializer.Serialize(new { binary = Path.GetFileName(binaries[0]), sha256 = hash,
                contractDigest = contract.Digest, platform = Environment.OSVersion.Platform.ToString() }),
            cancellationToken).ConfigureAwait(false);
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "python" : "python3")
        {
            WorkingDirectory = evidence, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "-I", Path.Combine(AppContext.BaseDirectory, "Factory", "desktop_gui.py"), binaries[0], evidence }
        };
        if (design is not null)
        {
            var binding = JsonSerializer.Serialize(new { design.Digest, design.Design, design.SourceHash,
                design.Head, design.Contract, phase, priority });
            await File.WriteAllTextAsync(Path.Combine(evidence, "approved.json"), binding, cancellationToken);
            start.ArgumentList.Add("visual");
        }
        start.Environment.Remove("DEEPSEEK_API_KEY");
        start.Environment.Remove("DEEPSEEK_BASE_URL");
        using var process = Process.Start(start);
        if (process is null) return Refuse("driver-start-failed");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var stderr = process.StandardError.ReadToEndAsync(deadline.Token);
            await JsonSerializer.SerializeAsync(process.StandardInput.BaseStream, plan,
                JsonSerializerOptions.Web, deadline.Token).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            string detail = await stderr.ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(evidence, "driver.log"), detail, cancellationToken).ConfigureAwait(false);
            var lines = (await stdout.ConfigureAwait(false)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (process.ExitCode != 0 || lines.Length != plan.Count)
                return Refuse(DriverFailure(evidence, contract, hash));

            JsonElement? visual = null;
            string proof = "";
            if (design is not null)
            {
                var report = await File.ReadAllTextAsync(Path.Combine(evidence, "visual.json"), cancellationToken);
                var result = JsonSerializer.Deserialize<JsonElement>(report);
                if (!result.GetProperty("passed").GetBoolean() || result.GetProperty("design").GetString() != design.Digest ||
                    result.GetProperty("phase").GetString() != phase || result.GetProperty("head").GetString() != design.Head ||
                    result.GetProperty("binary").GetString() != hash || result.GetProperty("contract").GetString() != contract.Digest ||
                    result.GetProperty("priority").GetString() != priority || !result.GetProperty("pointer").GetBoolean())
                    return Refuse("visual-proof-mismatch");
                visual = result;
                proof = "|" + ReviewEvidence.Digest(report);
            }
            var results = new List<ScenarioResult>();
            foreach (var scenario in plan)
            {
                var line = lines[results.Count].Trim();
                var fields = line.Split(' ');
                if (fields.Length < 4 || fields[0] != scenario.Id || fields[1] != hash ||
                    !int.TryParse(fields[2], out int pid) || pid <= 0)
                    return Refuse("desktop-identity-mismatch");
                int frame = 3;
                for (int i = 0; i < scenario.Steps.Count; ++i)
                {
                    static bool Observation(string step) => step.StartsWith("see:", StringComparison.Ordinal)
                        || step.StartsWith("absent:", StringComparison.Ordinal);
                    if (!Observation(scenario.Steps[i]) || i + 1 < scenario.Steps.Count && Observation(scenario.Steps[i + 1]))
                        continue;
                    var path = Path.Combine(evidence, $"{scenario.Id}-{i}.png");
                    if (frame >= fields.Length || !File.Exists(path) ||
                        !string.Equals(fields[frame++], Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), StringComparison.OrdinalIgnoreCase))
                        return Refuse("desktop-frame-mismatch");
                }
                if (frame != fields.Length) return Refuse("unexpected-screen-evidence");
                results.Add(new ScenarioResult(scenario.Id, true, null, null, AcceptanceContract.DigestOf(line + proof)));
            }
            await File.WriteAllLinesAsync(Path.Combine(evidence, "frames.log"), lines, cancellationToken).ConfigureAwait(false);
            return new ContractRunResult(true, results, contract.Digest) { VisualEvidence = visual, CaptureDirectory = evidence };
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }
}
