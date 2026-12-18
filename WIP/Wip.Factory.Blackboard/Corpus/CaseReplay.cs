using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wip.Factory.Blackboard;

/// <summary>One mined counterexample. The script contains only operations, never
/// field contents, candidate messages, paths or executable source.</summary>
public sealed record CaseReplay(string Contract, string Lesson, string Scenario, int Step, string Cause,
    string Evidence, string Result)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Id => FactoryLessonCorpus.Digest(string.Join("|", Contract, Lesson, Scenario,
        Step.ToString(System.Globalization.CultureInfo.InvariantCulture), Cause, Evidence, Result));

    [System.Text.Json.Serialization.JsonIgnore]
    public bool Valid =>
        Regex.IsMatch(Contract ?? "", @"\A[0-9a-f]{64}\z") &&
        Lesson is "dispatch" or "shutdown" or "validation" or "layout" or "edit" &&
        Result is "recovered" or "failed" or "unresolved" && Step is >= 0 and <= 127 &&
        Cause is "observation-mismatch" or "close-timeout" &&
        (Lesson == "shutdown") == (Cause == "close-timeout") &&
        Regex.IsMatch(Scenario ?? "", @"\AAC-[1-9][0-9]?\z") &&
        Regex.IsMatch(Evidence ?? "", @"\A[a-f0-9]{64}\z");

    public static IEnumerable<CaseReplay> Load(string directory, string contract)
    {
        if (!Directory.Exists(directory) || !Regex.IsMatch(contract, @"\A[0-9a-f]{64}\z")) yield break;
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*.json"))
        {
            if (file.Length is < 1 or > 768 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            CaseReplay? item;
            try { item = JsonSerializer.Deserialize<CaseReplay>(File.ReadAllBytes(file.FullName)); }
            catch (JsonException) { continue; }
            if (item is null || !item.Valid || item.Contract != contract || file.Name != item.Id + ".json") continue;
            yield return item;
        }
    }
}
