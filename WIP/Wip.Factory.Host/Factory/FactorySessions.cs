using Microsoft.Extensions.DependencyInjection;
using Wip.Builder;
using Wip.Factory.Adaptation;
using Wip.Factory.Contracts.Plugins;
using Wip.Factory.Contracts.Profiles;
using Wip.Factory.Contracts.Telemetry;
using Wip.Factory.Wip.Fanout;
using Wip.Runtime.Runtime;
using Wip.Abstractions.Identifiers;
using Wip.Abstractions.Sessions;

namespace Wip.Factory.Host.Factory;

/// <summary>Composition shared by workspace editing, reflection and tool-free product roles.</summary>
internal sealed class SessionStore : ISessionStore
{
    internal FactoryAgentDispatcher CreateDispatcher(IAgentProfileRegistry registry,
        IEnumerable<FactoryAgentDefinition> definitions, ICapabilityCatalog catalog,
        IServiceProvider services, WipBuilder builder, IAgentSessionTraceStore? traces = null)
    {
        var runtime = new WipRuntimeOrchestrator(this, new NoOpPublisher());
        return new FactoryAgentDispatcher(registry, definitions, catalog, new AgentProfilePermissionResolver(),
            new WipRuntimeAgentExecutorPort(runtime), services.GetRequiredService<IServiceScopeFactory>(), builder, traces);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SessionSnapshot> _snapshots = new(StringComparer.Ordinal);

    public ValueTask SaveAsync(SessionSnapshot snapshot, CancellationToken cancellationToken)
    {
        _snapshots[snapshot.SessionId.Value] = snapshot;
        return ValueTask.CompletedTask;
    }

    public ValueTask<SessionSnapshot?> LoadAsync(SessionId sessionId, CancellationToken cancellationToken)
        => ValueTask.FromResult(_snapshots.TryGetValue(sessionId.Value, out var snapshot) ? snapshot : null);
}

internal sealed class NoOpPublisher : ISessionEventPublisher
{
    public ValueTask PublishAsync(SessionEvent sessionEvent, CancellationToken cancellationToken)
        => ValueTask.CompletedTask;
}
