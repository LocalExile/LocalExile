using System.Net;
using System.Net.Sockets;
using GameServer.Core.Protocol.Login;

namespace GameServer.Gateway.Tests;

internal sealed class CaptureWire : IDisposable
{
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly TcpClient writer = new();
    readonly TcpClient reader;
    readonly byte[] key = Enumerable.Range(1, 64).Select(i => (byte)i).ToArray();
    public ConnectionCiphers ServerCiphers { get; }
    public NetworkStream Stream => writer.GetStream();

    public CaptureWire()
    {
        ServerCiphers = new ConnectionCiphers(key, isClient: false);
        listener.Start();
        var accepting = listener.AcceptTcpClientAsync();
        writer.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        reader = accepting.GetAwaiter().GetResult();
    }

    /// <summary>The same socket, with <paramref name="beforeWrite"/> run ahead of every write.</summary>
    public NetworkStream Hooked(Func<Task> beforeWrite) => new HookedStream(writer.Client, beforeWrite);

    sealed class HookedStream(Socket socket, Func<Task> beforeWrite) : NetworkStream(socket)
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            beforeWrite().GetAwaiter().GetResult();
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            beforeWrite().GetAwaiter().GetResult();
            base.Write(buffer);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancel) =>
            WriteAsync(buffer.AsMemory(offset, count), cancel).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancel = default)
        {
            await beforeWrite();
            await base.WriteAsync(buffer, cancel);
        }
    }

    /// <summary>Reads and drops what is sent from here on, for a test that sends more than the socket holds.</summary>
    public void Drain() => _ = reader.GetStream().CopyToAsync(System.IO.Stream.Null)
        .ContinueWith(copy => copy.Exception, TaskContinuationOptions.OnlyOnFaulted);

    public byte[] FinishAndDecrypt()
    {
        writer.Client.Shutdown(SocketShutdown.Send);
        using var ms = new MemoryStream();
        reader.GetStream().CopyTo(ms);
        byte[] data = ms.ToArray();
        new ConnectionCiphers(key, isClient: true).Receive.Process(data);
        return data;
    }

    public void Dispose() { reader.Dispose(); writer.Dispose(); listener.Stop(); }
}
