using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Scada.Phase0.IntegrationTests.Support;

internal static class Wait
{
    /// <summary>Polls <paramref name="condition"/> until it is true or the bounded timeout elapses.</summary>
    public static async Task UntilAsync(Func<bool> condition, TimeSpan timeout, string because)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            if (condition())
                return;

            if (sw.Elapsed >= timeout)
                throw new TimeoutException($"Timed out after {timeout.TotalMilliseconds:F0}ms waiting until: {because}");

            await Task.Delay(15).ConfigureAwait(false);
        }
    }

    /// <summary>Reserves then releases an ephemeral loopback port. Best-effort only (small race window).</summary>
    public static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
