using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Wip.Factory.Host.Factory;

/// <summary>
/// A frozen HTTP or desktop acceptance contract (v0.3 §4.1). Scenarios are ordered and stable; the canonical bytes are
/// digest-pinned at intake so an agent cannot quietly reinterpret what "done" means.
/// </summary>
public sealed record AcceptanceContract(
    int SchemaVersion,
    string SupportedClass,
    IReadOnlyList<HttpScenario> Scenarios)
{
    public IReadOnlyList<DesktopScenario>? Desktop { get; init; }

    public const string InvalidCategory = "contract-invalid";
    public const string UnsupportedFormCategory = "contract-unsupported-form";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Canonical form: the exact bytes a digest covers.</summary>
    public string ToCanonicalJson() => Desktop is null
        ? JsonSerializer.Serialize(this, SerializerOptions)
        : JsonSerializer.Serialize(new { SchemaVersion, SupportedClass, Desktop }, SerializerOptions);

    [JsonIgnore]
    public string Digest => "sha256:" + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(ToCanonicalJson()))).ToLowerInvariant();

    public static string DigestOf(string canonicalJson)
        => "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalJson))).ToLowerInvariant();

    public static (AcceptanceContract? Contract, IReadOnlyList<string> Errors) Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            return (null, [$"{InvalidCategory}:json:{exception.Message}"]);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, [$"{InvalidCategory}:root-must-be-an-object"]);
            }

            var errors = new List<string>();

            if (!root.TryGetProperty("schemaVersion", out var schema) || schema.ValueKind != JsonValueKind.Number)
            {
                errors.Add($"{InvalidCategory}:schemaVersion");
            }

            var supportedClass = root.TryGetProperty("supportedClass", out var sc) && sc.ValueKind == JsonValueKind.String
                ? sc.GetString() ?? string.Empty
                : string.Empty;

            if (supportedClass == SupportedAppClass.RustDesktop)
            {
                try
                {
                    var form = JsonSerializer.Deserialize<DesktopForm>(json, DesktopOptions);
                    if (form is not { SchemaVersion: 1, Desktop.Count: > 0 and <= 64 } ||
                        form.Desktop.Where((s, i) => s is null || !s.Valid(i)).Any())
                        return (null, ["contract-invalid:desktop"]);
                    return (new AcceptanceContract(1, supportedClass, []) { Desktop = form.Desktop }, []);
                }
                catch (JsonException)
                {
                    return (null, ["contract-invalid:desktop-form"]);
                }
            }

            if (!string.Equals(supportedClass, SupportedAppClass.AspNetCoreHttpNet10, StringComparison.Ordinal))
            {
                errors.Add($"{InvalidCategory}:supportedClass");
            }

            var scenarios = new List<HttpScenario>();
            if (!root.TryGetProperty("scenarios", out var array) || array.ValueKind != JsonValueKind.Array || array.GetArrayLength() == 0)
            {
                errors.Add($"{InvalidCategory}:scenarios");
            }
            else
            {
                foreach (var element in array.EnumerateArray())
                {
                    var scenario = ParseScenario(element, errors);
                    if (scenario is not null)
                    {
                        scenarios.Add(scenario);
                    }
                }
            }

            if (scenarios.Select(static s => s.Id).Distinct(StringComparer.Ordinal).Count() != scenarios.Count)
            {
                errors.Add($"{InvalidCategory}:duplicate-scenario-id");
            }

            if (errors.Count > 0)
            {
                return (null, errors);
            }

            return (new AcceptanceContract(schema.GetInt32(), supportedClass, scenarios), []);
        }
    }

    private sealed record DesktopForm(int SchemaVersion, string SupportedClass, IReadOnlyList<DesktopScenario> Desktop);
    private static readonly JsonSerializerOptions DesktopOptions = new(SerializerOptions)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    private static HttpScenario? ParseScenario(JsonElement element, List<string> errors)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{InvalidCategory}:scenario-not-an-object");
            return null;
        }

        var id = element.TryGetProperty("id", out var idValue) && idValue.ValueKind == JsonValueKind.String
            ? idValue.GetString() ?? string.Empty
            : string.Empty;

        var method = element.TryGetProperty("method", out var methodValue) && methodValue.ValueKind == JsonValueKind.String
            ? methodValue.GetString()?.ToUpperInvariant() ?? string.Empty
            : string.Empty;

        var path = element.TryGetProperty("path", out var pathValue) && pathValue.ValueKind == JsonValueKind.String
            ? pathValue.GetString() ?? string.Empty
            : string.Empty;

        if (id.Length == 0 || method.Length == 0 || path.Length == 0)
        {
            errors.Add($"{InvalidCategory}:scenario-missing-id-method-or-path");
            return null;
        }

        if (!path.StartsWith('/'))
        {
            errors.Add($"{UnsupportedFormCategory}:path-must-be-relative:{id}");
            return null;
        }

        if (path.Contains("://", StringComparison.Ordinal))
        {
            errors.Add($"{UnsupportedFormCategory}:absolute-url-not-allowed:{id}");
            return null;
        }

        if (!element.TryGetProperty("expect", out var expect) || expect.ValueKind != JsonValueKind.Object
            || !expect.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.Number)
        {
            errors.Add($"{InvalidCategory}:scenario-expect-status:{id}");
            return null;
        }

        JsonElement? requestJson = null;
        if (element.TryGetProperty("request", out var request)
            && request.ValueKind == JsonValueKind.Object
            && request.TryGetProperty("json", out var json))
        {
            requestJson = json.Clone();
        }

        JsonElement? subset = null;
        if (expect.TryGetProperty("jsonSubset", out var jsonSubset)
            && jsonSubset.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
        {
            subset = jsonSubset.Clone();
        }

        var capture = new Dictionary<string, string>(StringComparer.Ordinal);
        if (element.TryGetProperty("capture", out var captures) && captures.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in captures.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String)
                {
                    errors.Add($"{UnsupportedFormCategory}:capture-must-be-a-string-expression:{id}");
                    return null;
                }

                capture[property.Name] = property.Value.GetString() ?? string.Empty;
            }
        }

        return new HttpScenario(id, method, path, requestJson, status.GetInt32(), subset, capture);
    }

}

/// <summary>One ordered HTTP scenario.</summary>
public sealed record HttpScenario(
    string Id,
    string Method,
    string Path,
    JsonElement? RequestJson,
    int ExpectedStatus,
    JsonElement? JsonSubset,
    IReadOnlyDictionary<string, string> Capture);

/// <summary>Per-scenario evidence. No secrets; response bodies are reduced to digests and captured names.</summary>
public sealed record ScenarioResult(
    string Id,
    bool Passed,
    int? ObservedStatus,
    string? Reason,
    string? ResponseDigest);

/// <summary>Outcome of executing a frozen contract against a running candidate.</summary>
public sealed record ContractRunResult(
    bool Passed,
    IReadOnlyList<ScenarioResult> Scenarios,
    string ContractDigest)
{
    internal JsonElement? VisualEvidence { get; init; }
    internal string? CaptureDirectory { get; init; }

    [JsonIgnore]
    public string FailureSummary => string.Join(
        "; ",
        Scenarios.Where(static s => !s.Passed).Select(static s => $"{s.Id}:{s.Reason}"));
}

public sealed record DesktopScenario(string Id, IReadOnlyList<string> Steps)
{
    internal bool Valid(int index) =>
        Id == $"AC-{index + 1}" && Steps is { Count: > 0 and <= 128 } && Steps.All(ValidStep) &&
        (index != 0 || Steps[0].StartsWith("see:", StringComparison.Ordinal)) &&
        Steps[^1].StartsWith("see:", StringComparison.Ordinal);

    private static bool ValidStep(string? step)
    {
        if (step == "restart") return true;
        if (step is null) return false;
        var parts = step.Split(':', 2);
        if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[1]) || parts[1].Length > 100) return false;
        return parts[0] switch
        {
            "key" => parts[1] is "enter" or "esc" or "tab" or "space" or "delete" or "up" or "down"
                or "ctrl+a" or "ctrl+n" or "ctrl+e" or "ctrl+f" or "ctrl+1" or "ctrl+2" or "ctrl+3",
            "see" or "absent" or "type" => parts[1].All(static c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '.'),
            _ => false
        };
    }
}
