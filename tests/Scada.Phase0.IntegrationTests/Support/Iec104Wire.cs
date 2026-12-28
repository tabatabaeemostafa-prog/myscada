using System.Net.Sockets;

namespace Scada.Phase0.IntegrationTests.Support;

/// <summary>Minimal IEC 60870-5-104 APCI framing helpers for raw-socket tests.</summary>
internal static class Iec104Wire
{
    public const byte StartByte = 0x68;

    // U-frame control octets (first control byte).
    public const byte StartDtAct = 0x07;
    public const byte StartDtCon = 0x0B;
    public const byte StopDtAct = 0x13;
    public const byte StopDtCon = 0x23;
    public const byte TestFrAct = 0x43;
    public const byte TestFrCon = 0x83;

    public static byte[] CreateUFrame(byte control)
        => [StartByte, 0x04, control, 0x00, 0x00, 0x00];

    public static byte[] CreateIFrame(int sendSequenceNumber, int receiveSequenceNumber, byte[] asdu)
    {
        int apduLength = 4 + asdu.Length;
        if (apduLength > 253)
            throw new ArgumentOutOfRangeException(nameof(asdu), "APDU length exceeds 253");

        var frame = new byte[2 + apduLength];
        frame[0] = StartByte;
        frame[1] = (byte)apduLength;
        frame[2] = (byte)((sendSequenceNumber << 1) & 0xFE);
        frame[3] = (byte)((sendSequenceNumber >> 7) & 0xFF);
        frame[4] = (byte)((receiveSequenceNumber << 1) & 0xFE);
        frame[5] = (byte)((receiveSequenceNumber >> 7) & 0xFF);
        Array.Copy(asdu, 0, frame, 6, asdu.Length);
        return frame;
    }

    public static string Describe(byte[] asdu)
    {
        if (asdu.Length < 6)
            return $"short ASDU ({asdu.Length} bytes)";

        // [TypeId][VSQ][COT|T|P/N][OA][CA lo][CA hi]...
        return $"TypeId={asdu[0]} VSQ=0x{asdu[1]:X2} COT={asdu[2] & 0x3F} test={(asdu[2] & 0x80) != 0} negative={(asdu[2] & 0x40) != 0} OA={asdu[3]} CA={asdu[4] | (asdu[5] << 8)}";
    }

    /// <summary>Reads one APDU. Returns null on a clean EOF before any header byte.</summary>
    public static async Task<Apdu?> ReadApduAsync(Stream stream, CancellationToken ct)
    {
        byte[] header = new byte[2];
        if (!await ReadExactAsync(stream, header, ct).ConfigureAwait(false))
            return null;

        if (header[0] != StartByte)
            throw new InvalidDataException($"Expected IEC104 start byte 0x68 but got 0x{header[0]:X2}");

        int length = header[1];
        if (length < 4)
            throw new InvalidDataException($"APDU length {length} is shorter than the 4-octet control field");

        byte[] body = new byte[length];
        if (!await ReadExactAsync(stream, body, ct).ConfigureAwait(false))
            throw new EndOfStreamException("Connection closed inside an APDU");

        byte[] raw = new byte[2 + length];
        raw[0] = header[0];
        raw[1] = header[1];
        Array.Copy(body, 0, raw, 2, length);

        if ((body[0] & 0x01) == 0)
        {
            // I-format: bit 0 of the first control octet is 0.
            int sendSeq = (body[0] >> 1) | (body[1] << 7);
            int receiveSeq = (body[2] >> 1) | (body[3] << 7);
            byte[] asdu = body[4..];
            return new Apdu(ApduKind.I, 0, sendSeq, receiveSeq, asdu, raw);
        }

        if (body[0] == 0x01)
        {
            // S-format.
            int receiveSeq = (body[2] >> 1) | (body[3] << 7);
            return new Apdu(ApduKind.S, body[0], -1, receiveSeq, [], raw);
        }

        if ((body[0] & 0x03) == 0x03)
        {
            // U-format.
            return new Apdu(ApduKind.U, body[0], -1, -1, [], raw);
        }

        throw new InvalidDataException($"Unrecognized IEC104 control field first octet 0x{body[0]:X2}");
    }

    public static async Task WriteAsync(Stream stream, byte[] bytes, CancellationToken ct)
    {
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read, buffer.Length - read), ct).ConfigureAwait(false);
            if (n == 0)
            {
                if (read == 0)
                    return false;
                throw new EndOfStreamException("Connection closed in the middle of an APDU");
            }

            read += n;
        }

        return true;
    }
}

internal enum ApduKind
{
    I,
    S,
    U,
}

internal sealed record Apdu(ApduKind Kind, byte Control, int SendSeq, int ReceiveSeq, byte[] Asdu, byte[] Raw);

/// <summary>Loopback-only raw TCP listener that runs a handler per accepted connection. Used to fake a remote peer.</summary>
internal sealed class RawTcpTestServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Func<NetworkStream, CancellationToken, Task> _onClient;
    private readonly Task _acceptLoop;
    private readonly object _gate = new();
    private readonly List<Task> _clientTasks = new();
    private int _accepted;

    public RawTcpTestServer(Func<NetworkStream, CancellationToken, Task> onClient)
    {
        _onClient = onClient;
        _listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }

    public int Accepted => Volatile.Read(ref _accepted);

    public System.Collections.Concurrent.ConcurrentQueue<Exception> HandlerErrors { get; } = new();

    private async Task AcceptLoopAsync()
    {
        var ct = _cts.Token;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                Interlocked.Increment(ref _accepted);
                var task = Task.Run(() => HandleClientAsync(client, ct), CancellationToken.None);
                lock (_gate)
                    _clientTasks.Add(task);
            }
        }
        finally
        {
            try
            {
                _listener.Stop();
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                await _onClient(stream, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                HandlerErrors.Enqueue(ex);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try
        {
            _listener.Stop();
        }
        catch (SocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }

        try
        {
            await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
        catch (OperationCanceledException)
        {
        }

        Task[] pending;
        lock (_gate)
            pending = _clientTasks.ToArray();
        try
        {
            await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
        catch (OperationCanceledException)
        {
        }

        _cts.Dispose();
    }
}
