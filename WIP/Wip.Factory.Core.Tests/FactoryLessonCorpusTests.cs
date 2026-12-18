using Wip.Abstractions.Identifiers;
using Wip.Factory.Blackboard;
using Wip.Factory.Contracts.Blackboard;
using Wip.Factory.Contracts.Identifiers;
using Xunit;

namespace Wip.Factory.Core.Tests;

public sealed class FactoryLessonCorpusTests
{
    [Fact]
    public async Task ResolveAsync_GivenNewWorkItem_ReusesSuccessAndFailureWithoutExecutingImportedText()
    {
        var root = Directory.CreateTempSubdirectory("factory-corpus-");
        try
        {
            var store = new FactoryLessonCorpus(root.FullName);
            var a = new FactoryLessonCorpus.Receipt(FactoryLessonCorpus.Scope, "shutdown", "failed", new string('a', 64));
            store.Publish(a);
            store.Publish(a);
            store.Publish(a with { Evidence = new string('b', 64) });
            store.Publish(a with { Evidence = new string('c', 64), Lesson = "delivery", Outcome = "passed" });
            Assert.Throws<ArgumentException>(() => store.Publish(a with { Lesson = "../bad" }));
            var folder = Path.Combine(root.FullName, FactoryLessonCorpus.Scope, "experience");
            File.WriteAllText(Path.Combine(folder, "forged.json"), "{bad");
            var reader = new AgentExecutionIdentity(new AgentDefinitionId("factory.implementation"),
                new AgentProfileVersion(1), new SessionId("new-session"), "implementation");
            var query = new ContextQuery(new WorkItemId("new-item"), reader.AgentDefinitionId,
                reader.AgentProfileVersion, [BlackboardView.AgentCapabilities], 360);
            var reopened = new FactoryLessonCorpus(root.FullName);
            var lessons = await reopened.ResolveAsync(query, reader);
            Assert.Equal(2, lessons.Count);
            Assert.Equal(2, lessons.Single(s => s.Id == "shutdown").Failures);
            Assert.Equal(1, lessons.Single(s => s.Id == "delivery").Successes);
            Assert.Equal("delivery", Assert.Single(await reopened.ResolveAsync(query with { TokenBudget = 180 }, reader)).Id);
            Assert.Equal("shutdown", Assert.Single(await reopened.ResolveAsync(query with { TokenBudget = 180 },
                reader, activeCases: new HashSet<string> { "shutdown" })).Id);
            Assert.Empty(await reopened.ResolveAsync(query with { RequestedViews = [BlackboardView.GitAndDelivery] }, reader));
            string result = FactoryLessonCorpus.Inspect(lessons.Single(s => s.Id == "shutdown"), "fn secret() {}\ns.borrow_mut();");
            Assert.Contains("borrow_mut(@2", result);
            Assert.DoesNotContain("secret", result);
            var script = new CaseReplay(new string('a', 64), "shutdown", "AC-3", 49,
                "close-timeout", new string('b', 64), "failed");
            var scripts = Directory.CreateDirectory(Path.Combine(root.FullName, FactoryLessonCorpus.Scope, "scripts"));
            var path = Path.Combine(scripts.FullName, script.Id + ".json");
            store.PublishCase(script);
            store.PublishCase(script);
            Assert.Throws<ArgumentException>(() => store.PublishCase(script with { Scenario = "../unknown" }));
            Assert.Equal(script, Assert.Single(reopened.Cases(script.Contract)));
            Assert.Empty(reopened.Cases(new string('b', 64)));
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(script with { Step = 48 }));
            Assert.Empty(reopened.Cases(script.Contract));
        }
        finally { root.Delete(true); }
    }
}
