using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Wip.Factory.Wip.Delivery;
using Xunit;

namespace Wip.Factory.Agents.Tests;

public sealed class DeliveryEnvironmentTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "wip-factory-delivery-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    private static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Fact]
    public async Task DeliveryEnvironment_GivenFailedCandidate_RollsBackToPreviousReleasedArtifact()
    {
        var root1 = Path.Combine(_root, "v1");
        var root2 = Path.Combine(_root, "v2");
        Directory.CreateDirectory(root1);
        Directory.CreateDirectory(root2);
        await File.WriteAllTextAsync(Path.Combine(root1, "index.html"), "<html>release 1</html>");
        await File.WriteAllTextAsync(Path.Combine(root2, "index.html"), "<html>release 2</html>");

        var port1 = FreePort();
        var port2 = FreePort();
        using var environment = new LocalProcessDeliveryEnvironment();

        static DeliveryCandidate Server(int version, int port, string root) => new(
            Version: version,
            Command: "python",
            Arguments:
            [
                "-m", "http.server", port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--bind", "127.0.0.1", "--directory", root
            ],
            HealthUrl: $"http://127.0.0.1:{port}/",
            StartupTimeout: TimeSpan.FromSeconds(25));

        // Version 1 genuinely serves HTTP and becomes live.
        var released1 = await environment.ReleaseAsync(Server(1, port1, root1));
        Assert.True(released1.Released, released1.Detail);
        Assert.Equal(1, environment.LiveVersion);
        Assert.True((await environment.ProbeAsync()).Healthy);

        // Version 2 also becomes live, so version 1 is now the previous release.
        var released2 = await environment.ReleaseAsync(Server(2, port2, root2));
        Assert.True(released2.Released, released2.Detail);
        Assert.Equal(2, environment.LiveVersion);

        // A broken candidate must not become live and must not disturb the live version.
        var broken = new DeliveryCandidate(
            Version: 3,
            Command: "python",
            Arguments: ["-c", "raise SystemExit(1)"],
            HealthUrl: $"http://127.0.0.1:{FreePort()}/",
            StartupTimeout: TimeSpan.FromSeconds(5));

        var failed = await environment.ReleaseAsync(broken);
        Assert.False(failed.Released);
        Assert.StartsWith(LocalProcessDeliveryEnvironment.ProbeFailedCategory, failed.Detail, StringComparison.Ordinal);
        Assert.Equal(2, environment.LiveVersion);
        Assert.DoesNotContain(3, environment.ReleasedVersions);

        // The rollback is genuinely exercised: version 1 is restarted and re-probed, and version 2's
        // process is gone.
        var rollback = await environment.RollBackAsync();
        Assert.True(rollback.RolledBack, rollback.Detail);
        Assert.Equal(1, rollback.RestoredVersion);
        Assert.Equal(1, environment.LiveVersion);

        var afterRollback = await environment.ProbeAsync();
        Assert.True(afterRollback.Healthy, afterRollback.Detail);
        Assert.Equal(1, afterRollback.Version);

        using var probeV2 = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        await Assert.ThrowsAnyAsync<Exception>(async () =>
            await probeV2.GetAsync($"http://127.0.0.1:{port2}/"));
    }

    [Fact]
    public async Task DeliveryEnvironment_GivenNoisyCandidate_DrainsBothPipesBeforeReadiness()
    {
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(Path.Combine(_root, "index.html"), "ready");
        var port = FreePort();
        using var environment = new LocalProcessDeliveryEnvironment();
        var candidate = new DeliveryCandidate(1, "python",
            [
                "-c",
                "import sys,runpy; sys.stdout.write('x'*1048576); sys.stdout.flush(); " +
                "sys.stderr.write('y'*1048576); sys.stderr.flush(); " +
                "sys.argv=['http.server',*sys.argv[1:]]; runpy.run_module('http.server',run_name='__main__')",
                port.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--bind", "127.0.0.1", "--directory", _root
            ],
            $"http://127.0.0.1:{port}/", TimeSpan.FromSeconds(25));

        var result = await environment.ReleaseAsync(candidate);
        Assert.True(result.Released, result.Detail);
        Assert.Equal(1, environment.LiveVersion);
        Assert.True((await environment.ProbeAsync()).Healthy);
    }

    [Fact]
    public async Task DeliveryEnvironment_GivenCancelledStartup_StopsUnadoptedChild()
    {
        Directory.CreateDirectory(_root);
        var marker = Path.Combine(_root, "pid.txt");
        // Hold an endpoint that never supplies HTTP readiness, rather than relying on an unused port.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var environment = new LocalProcessDeliveryEnvironment();
        using var cancel = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var candidate = new DeliveryCandidate(1, "python",
            ["-c", "import os,pathlib,sys,time; p=pathlib.Path(sys.argv[1]); tmp=p.with_suffix('.tmp'); tmp.write_text(str(os.getpid())); tmp.replace(p); time.sleep(60)", marker],
            $"http://127.0.0.1:{port}/", TimeSpan.FromSeconds(25));
        var release = environment.ReleaseAsync(candidate, cancel.Token).AsTask();
        Process? child = null;
        try
        {
            int pid;
            while (!File.Exists(marker) || !int.TryParse(await File.ReadAllTextAsync(marker, deadline.Token), out pid))
            {
                await Task.Delay(50, deadline.Token);
            }

            child = Process.GetProcessById(pid);
            Assert.False(child.HasExited);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => { await release; });
            Assert.True(child.HasExited, "Cancelled release left its child process alive.");
            Assert.Null(environment.LiveVersion);
            Assert.Empty(environment.ReleasedVersions);
        }
        finally
        {
            cancel.Cancel();
            try { await release; }
            catch (OperationCanceledException) { }
            if (child is not null)
            {
                if (!child.HasExited)
                {
                    child.Kill(entireProcessTree: true);
                    await child.WaitForExitAsync();
                }
                child.Dispose();
            }
        }
    }
}
