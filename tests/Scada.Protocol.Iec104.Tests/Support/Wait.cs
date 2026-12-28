using System.Diagnostics;

namespace Scada.Protocol.Iec104.Tests.Support;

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

            await Task.Delay(10).ConfigureAwait(false);
        }
    }
}
