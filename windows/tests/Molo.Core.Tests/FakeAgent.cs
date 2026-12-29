using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using Renci.SshNet;

namespace Molo.Tests;

// Just enough of an SSH agent on a pipe of its own: lists one key and signs with it.
sealed class FakeAgent : IDisposable {
    readonly PrivateKeyFile key;
    readonly CancellationTokenSource stop = new();
    public string Pipe { get; } = @"\\.\pipe\molo-test-agent-" + Guid.NewGuid().ToString("N")[..8];
    public int Signed;

    public FakeAgent(string keyFile) {
        key = new PrivateKeyFile(keyFile);
        _ = Task.Run(Serve);
    }

    async Task Serve() {
        var name = Pipe[(Pipe.LastIndexOf('\\') + 1)..];
        while (!stop.IsCancellationRequested) {
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            try { await pipe.WaitForConnectionAsync(stop.Token); } catch (OperationCanceledException) { return; }
            var header = new byte[4];
            await pipe.ReadExactlyAsync(header);
            var message = new byte[BinaryPrimitives.ReadUInt32BigEndian(header)];
            await pipe.ReadExactlyAsync(message);
            var answer = new MemoryStream();
            var algorithm = key.HostKeyAlgorithms.First();
            if (message[0] == 11) {
                answer.WriteByte(12);
                U32(answer, 1);
                Str(answer, algorithm.Data);
                Str(answer, Encoding.UTF8.GetBytes("fake"));
            } else if (message[0] == 13) {
                var at = 1;
                var blob = Read(message, ref at);
                var data = Read(message, ref at);
                answer.WriteByte(14);
                Str(answer, algorithm.Sign(data));
                Interlocked.Increment(ref Signed);
            } else {
                answer.WriteByte(5);
            }
            var reply = answer.ToArray();
            var length = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(length, (uint)reply.Length);
            await pipe.WriteAsync(length);
            await pipe.WriteAsync(reply);
            await pipe.FlushAsync();
        }
    }

    static byte[] Read(byte[] m, ref int at) {
        var n = (int)BinaryPrimitives.ReadUInt32BigEndian(m.AsSpan(at));
        var bytes = m.AsSpan(at + 4, n).ToArray();
        at += 4 + n;
        return bytes;
    }
    static void U32(Stream s, uint v) { var b = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); s.Write(b); }
    static void Str(Stream s, byte[] b) { U32(s, (uint)b.Length); s.Write(b); }

    public void Dispose() => stop.Cancel();
}
