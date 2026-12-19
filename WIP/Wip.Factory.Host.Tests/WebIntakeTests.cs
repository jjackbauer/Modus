using System.Security.Cryptography;
using Wip.Factory.Host.Factory;
using Xunit;

namespace Wip.Factory.Host.Tests;

public class WebIntakeTests
{
    [Theory]
    [InlineData("ok", 0)]
    [InlineData("digest", 2)]
    [InlineData("cycle", 2)]
    [InlineData("missing", 2)]
    [InlineData("duplicate", 2)]
    [InlineData("remote", 2)]
    public async Task WebPlan_GivenPackage_RequiresPinAndCompleteGraph(string variant, int expected)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "contracts"));
            foreach (var path in WebIntake.Inputs) File.WriteAllText(Path.Combine(root.FullName, path), "fixture");
            var plan = """{"localOnly":true,"proposedClass":"rust-web-local","work":[{"id":"a","requires":[],"cases":["smoke"]}]}""";
            if (variant == "cycle") plan = plan.Replace("[]", "[\"a\"]");
            if (variant == "remote") plan = plan.Replace("true", "false");
            if (variant == "duplicate") plan = plan.Replace("true", "false,\"localOnly\":true");
            File.WriteAllText(Path.Combine(root.FullName, WebIntake.Inputs[1]), plan);
            File.WriteAllText(Path.Combine(root.FullName, WebIntake.Inputs[2]),
                variant == "missing" ? """{"cases":[]}""" : """{"cases":[{"id":"smoke","work":"a"}]}""");
            var bytes = WebIntake.Inputs.SelectMany(p => File.ReadAllBytes(Path.Combine(root.FullName, p))).ToArray();
            var pin = variant == "digest" ? "stale" : Convert.ToHexStringLower(SHA256.HashData(bytes));
            var result = await FactoryCli.ExecuteAsync(["factory","web-plan", root.FullName, pin], TextWriter.Null, TextWriter.Null);
            Assert.Equal(expected, result);
        }
        finally { root.Delete(true); }
    }
}
