using System.Security.Cryptography;
using System.Text.Json;

namespace Wip.Factory.Host.Factory;

/// <summary>Inspect a frozen package without executing its commands or authorizing any delivery.</summary>
internal static class WebIntake
{
    internal static readonly string[] Inputs =
        ["GOAL.md", "contracts/work.json", "contracts/cases.json", "SOURCE_INVENTORY.md", "ACCEPTANCE.md"];

    private static string Identifier(JsonElement element)
    {
        var id = element.GetString();
        return !string.IsNullOrWhiteSpace(id) ? id : throw new InvalidDataException();
    }

    private static void NoDuplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in element.EnumerateObject())
            {
                if (!names.Add(member.Name)) throw new InvalidDataException();
                NoDuplicates(member.Value);
            }
        }
        if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) NoDuplicates(item);
    }

    internal static Dictionary<string, string> Validate(byte[] work, byte[] cases)
    {
        using var plan = JsonDocument.Parse(work);
        using var catalog = JsonDocument.Parse(cases);
        var root = plan.RootElement;
        NoDuplicates(root);
        NoDuplicates(catalog.RootElement);
        if (root.GetProperty("proposedClass").GetString() != SupportedAppClass.RustWebLocal ||
            !root.GetProperty("localOnly").GetBoolean()) throw new InvalidDataException();
        var graph = new HashSet<string>(StringComparer.Ordinal);
        var matrix = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in root.GetProperty("work").EnumerateArray())
        {
            var id = Identifier(node.GetProperty("id"));
            foreach (var dep in node.GetProperty("requires").EnumerateArray())
                if (!graph.Contains(Identifier(dep))) throw new InvalidDataException();
            if (!graph.Add(id) || node.GetProperty("cases").GetArrayLength() == 0) throw new InvalidDataException();
            foreach (var item in node.GetProperty("cases").EnumerateArray())
                if (!matrix.TryAdd(Identifier(item), id)) throw new InvalidDataException();
        }
        var remaining = new HashSet<string>(matrix.Keys, StringComparer.Ordinal);
        foreach (var item in catalog.RootElement.GetProperty("cases").EnumerateArray())
        {
            var id = Identifier(item.GetProperty("id"));
            if (!remaining.Remove(id) || matrix[id] != Identifier(item.GetProperty("work")))
                throw new InvalidDataException();
        }
        if (remaining.Count != 0 || matrix.Count == 0) throw new InvalidDataException();
        return matrix;
    }

    public static async Task<int> InspectAsync(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 2)
        {
            await error.WriteLineAsync("usage: factory web-plan <directory> <expected-sha256>");
            return FactoryCli.Usage;
        }
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var payloads = new List<byte[]>();
            foreach (var input in Inputs)
            {
                var bytes = await File.ReadAllBytesAsync(Path.Combine(args[0], input));
                if (bytes.Length == 0) throw new InvalidDataException();
                hash.AppendData(bytes);
                payloads.Add(bytes);
            }
            var digest = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (args[1] != digest) throw new InvalidDataException();
            var matrix = Validate(payloads[1], payloads[2]);
            await output.WriteLineAsync(JsonSerializer.Serialize(new
            {
                supportedClass = SupportedAppClass.RustWebLocal,
                contract = digest,
                matrix,
                executor = "factory web-produce",
                state = "requires-independent-capability-proof"
            }));
            return FactoryCli.Ok;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or
                                  InvalidDataException or InvalidOperationException or KeyNotFoundException)
        {
            await error.WriteLineAsync("web-plan-refused");
            return FactoryCli.Refused;
        }
    }
}
