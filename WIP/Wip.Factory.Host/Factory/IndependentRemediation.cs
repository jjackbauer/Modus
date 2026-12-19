using Wip.Factory.Agents.Core.Tools;
using Wip.Factory.Core.Io;
using Wip.Factory.Wip.Isolation;

namespace Wip.Factory.Host.Factory;

// Host-only configuration supplied by the trusted operator, never by the writable repository.
internal sealed record IndependentRemediation(string Baseline, string Brief, string Format)
{
    internal static IndependentRemediation? Read(string contract, string main)
    {
        var baseline = Environment.GetEnvironmentVariable("MODUS_REPAIR_BASE");
        if (baseline is null) return null;
        var brief = Environment.GetEnvironmentVariable("MODUS_REPAIR_BRIEF");
        var format = Environment.GetEnvironmentVariable("MODUS_REPAIR_FORMAT");
        if (baseline != main || Environment.GetEnvironmentVariable("MODUS_REPAIR_CONTRACT") != contract ||
            string.IsNullOrWhiteSpace(brief) || brief.Length > 2048 || format is not ("json" or "tsv"))
            throw new InvalidDataException("Independent diagnosis does not match the active production contract.");
        return new(baseline, brief, format);
    }

    internal void RefreshAsset(string worktree, string source, string head)
    {
        if (head != Baseline) return;
        // Exact previous generated asset only. A local edit or different design remains a conflict.
        var module = WorkspacePaths.Resolve(worktree, DesktopDesign.Module);
        var legacy = source.Replace("label(\"Local storage\"", "label(\"Saved locally\"", StringComparison.Ordinal);
        if (legacy != source && File.Exists(module) &&
            File.ReadAllText(module).ReplaceLineEndings("\n") == legacy)
            File.WriteAllText(module, source);
        var ignore = WorkspacePaths.Resolve(worktree, ".gitignore");
        if (!File.Exists(ignore))
        {
            using var stream = new FileStream(ignore, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write("/target/\n"u8);
        }
    }

    internal string Instructions()
    {
        var instructions = DesktopDesign.Adapter;
        if (Format == "tsv")
            instructions = instructions.Replace("daymark/tasks.json (Windows Daymark/tasks.json) containing a JSON array of",
                "daymark/tasks.tsv (Windows Daymark/tasks.tsv) with existing six-column escaping and row order for",
                StringComparison.Ordinal);
        return instructions + "\nREPAIR EXISTING PRODUCT. Read current source first. Preserve dependencies, tests, data format and original IDs. " +
            "Do not discard prior working behavior. Reproduce the failure in an automated test, fix the actual production path, " +
            "verify the transition and restart. Check for concurrent stale writers. Inspect platform-specific branches. " +
            "When a parallel library exists, consolidate the real code and its tests into modules reached from the executable. " +
            "Cargo autolib=false allows src/lib.rs to be a regular module when explicitly imported by the executable. " +
            "The following are independent observations and provisional hypotheses, not authority to weaken requirements.\n" + Brief;
    }
}
