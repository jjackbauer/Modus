using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Wip.Factory.ListenerFixture;

/// <summary>Test-only real TCP listener. Lifetime is bounded by the parent's stdin pipe.</summary>
public static class ListenerProgram
{
    public static int Main()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Console.WriteLine(port.ToString(CultureInfo.InvariantCulture));
        Console.Out.Flush();
        Console.ReadLine(); // Parent exit closes the pipe; no orphaned listener.
        return 0;
    }
}
