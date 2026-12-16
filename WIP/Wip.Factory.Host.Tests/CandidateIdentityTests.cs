using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Wip.Factory.Host.Factory;
using Wip.Factory.ListenerFixture;
using Xunit;

namespace Wip.Factory.Host.Tests;

/// <summary>
/// FAC-P1-01 / K-09: a listener is the candidate only when the OS listener table names the launched process or one
/// of its descendants. These tests exercise the real Windows prover against real processes.
/// </summary>
public sealed class CandidateIdentityTests
{
    private static Process StartChild(string arguments)
        => Process.Start(new ProcessStartInfo("powershell")
        {
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("could not start the child process");

    private static Process StartSleeper() => StartChild("-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 60\"");

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    // Trial 49780449690: an existing listener was incorrectly recognized as a
    // descendant of a freshly created unrelated launcher. Windows process
    // snapshots can retain old parent IDs after the original parent has exited.
    [Theory]
    [InlineData("ordered", true)]
    [InlineData("recycled-root", false)]
    [InlineData("recycled-intermediate", false)]
    [InlineData("missing", false)]
    public void Candidate_GivenPidReuse_RequiresChronologicalLiveAncestry(string variant, bool expected)
    {
        var epoch = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var parents = new Dictionary<int, int> { [300] = 200, [200] = 100 };
        var starts = new Dictionary<int, DateTime>
        {
            [100] = epoch,
            [200] = epoch.AddSeconds(1),
            [300] = epoch.AddSeconds(2),
        };
        if (variant == "recycled-root") starts[100] = epoch.AddSeconds(3);
        if (variant == "recycled-intermediate") starts[200] = epoch.AddSeconds(3);
        if (variant == "missing") starts.Remove(200);
        DateTime? Started(int pid) => starts.TryGetValue(pid, out var start) ? start : null;
        Assert.Equal(expected, WindowsTcpListenerIdentityProver.IsChronologicalProcessTree(300, 100, parents, Started));
    }

    [Fact]
    public void Candidate_GivenUnrelatedProcessStealsPort_RefusesIdentity()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var sleeper = StartSleeper();
        try
        {
            var proof = new WindowsTcpListenerIdentityProver().Prove(port, sleeper.Id);

            Assert.False(proof.Verified);
            Assert.Equal(ListenerIdentity.ForeignListener, proof.Proof);
            Assert.Equal(Environment.ProcessId, proof.ListenerProcessId);
        }
        finally
        {
            Kill(sleeper);
            sleeper.Dispose();
            listener.Stop();
        }
    }

    [Fact]
    public void Candidate_GivenLauncherAliveButWrongListener_RefusesIdentity()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var unrelatedLauncher = StartSleeper();
        try
        {
            Assert.False(unrelatedLauncher.HasExited);

            var proof = new WindowsTcpListenerIdentityProver().Prove(port, unrelatedLauncher.Id);

            Assert.False(proof.Verified);
            Assert.Contains("not the launcher", proof.Detail, StringComparison.Ordinal);
        }
        finally
        {
            Kill(unrelatedLauncher);
            unrelatedLauncher.Dispose();
            listener.Stop();
        }
    }

    [Fact]
    public async Task Candidate_GivenOwnedProcessTreeOnAllocatedPort_ProvesIdentity()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // The fixture is built with the test assembly. No shell or external script startup is needed.
        // The OS still allocates the port inside the actual child process.
        var (helper, port) = await StartListenerAsync();
        try
        {
            Assert.True(WaitForListener(port, TimeSpan.FromSeconds(5)), "the announced child listener is not reachable");

            var proof = new WindowsTcpListenerIdentityProver().Prove(port, Environment.ProcessId);

            Assert.True(proof.Verified, proof.Detail);
            Assert.Equal(helper.Id, proof.ListenerProcessId);
            Assert.NotEqual(Environment.ProcessId, proof.ListenerProcessId);
            Assert.StartsWith(WindowsTcpListenerIdentityProver.ProofKind, proof.Proof, StringComparison.Ordinal);
            Assert.True(WindowsTcpListenerIdentityProver.IsInProcessTree(proof.ListenerProcessId, Environment.ProcessId));
        }
        finally
        {
            Kill(helper);
            helper.Dispose();
        }
    }

    [Fact]
    public async Task Candidate_GivenRealChildListenerAndUnrelatedLauncher_RefusesIdentity()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var (helper, port) = await StartListenerAsync();
        Process? unrelated = null;
        try
        {
            unrelated = StartSleeper();
            Assert.True(WaitForListener(port, TimeSpan.FromSeconds(5)), "the child listener is not reachable");
            var proof = new WindowsTcpListenerIdentityProver().Prove(port, unrelated.Id);
            Assert.False(proof.Verified);
            Assert.Equal(ListenerIdentity.ForeignListener, proof.Proof);
            Assert.Equal(helper.Id, proof.ListenerProcessId);
        }
        finally
        {
            if (unrelated is not null)
            {
                Kill(unrelated);
                unrelated.Dispose();
            }
            Kill(helper);
            helper.Dispose();
        }
    }

    private static async Task<(Process Process, int Port)> StartListenerAsync()
    {
        // Use the test runtime configuration explicitly; the child uses only the shared framework.
        var runtimeConfig = Path.ChangeExtension(typeof(CandidateIdentityTests).Assembly.Location, ".runtimeconfig.json");
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        var start = new ProcessStartInfo(string.IsNullOrWhiteSpace(host) ? "dotnet" : host)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[] { "exec", "--runtimeconfig", runtimeConfig, typeof(ListenerProgram).Assembly.Location })
            start.ArgumentList.Add(argument);

        var helper = Process.Start(start) ?? throw new InvalidOperationException("could not start the child listener");
        var stderr = helper.StandardError.ReadToEndAsync();
        try
        {
            var announced = await helper.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
            if (!int.TryParse(announced, out var port) || port is <= 0 or > 65535 || helper.HasExited)
                throw new InvalidOperationException($"invalid child port announcement: '{announced}'; exited={helper.HasExited}");
            return (helper, port);
        }
        catch (Exception exception)
        {
            Kill(helper);
            var diagnostic = stderr.IsCompletedSuccessfully ? stderr.Result : "(stderr unavailable)";
            var exitCode = helper.HasExited ? helper.ExitCode.ToString() : "(still running)";
            helper.Dispose();
            throw new InvalidOperationException(
                $"Child listener did not become ready: exit={exitCode}; stderr={diagnostic}", exception);
        }
    }

    [Fact]
    public void Candidate_GivenNoListenerOnPort_RefusesIdentity()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var port = FreePort();
        var proof = new WindowsTcpListenerIdentityProver().Prove(port, Environment.ProcessId);

        Assert.False(proof.Verified);
        Assert.Equal(ListenerIdentity.NoListener, proof.Proof);
    }

    private static bool WaitForListener(int port, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                using var client = new TcpClient();
                client.Connect(IPAddress.Loopback, port);
                return true;
            }
            catch (SocketException)
            {
                Thread.Sleep(100);
            }
        }

        return false;
    }
}
