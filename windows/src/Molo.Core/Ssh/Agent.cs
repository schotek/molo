using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Security;

namespace Molo.Ssh;

public sealed record AgentIdentity(string KeyType, byte[] Blob, string Comment) {
    public string Fingerprint => KnownHosts.Fingerprint(Blob);
}

// An SSH agent on a named pipe: Windows' own (openssh-ssh-agent), or another
// that speaks the same protocol there, such as recent Pageant or 1Password.
// The keys never leave it; it signs what Molo hands it.
public sealed class AgentClient(string pipe) {
    const byte Failure = 5, RequestIdentities = 11, IdentitiesAnswer = 12, SignRequest = 13, SignResponse = 14;
    public const uint RsaSha256 = 2, RsaSha512 = 4;
    public const string WindowsPipe = @"\\.\pipe\openssh-ssh-agent";

    public string Pipe { get; } = pipe;

    // IdentityAgent from the config, then SSH_AUTH_SOCK when it names a pipe,
    // then Windows' agent. "none" turns it off.
    public static AgentClient? For(ResolvedHost host) {
        var chosen = host.IdentityAgent;
        if (chosen.Equals("none", StringComparison.OrdinalIgnoreCase))
            return null;
        if (chosen.Equals("SSH_AUTH_SOCK", StringComparison.Ordinal) || chosen.Length == 0)
            chosen = Environment.GetEnvironmentVariable("SSH_AUTH_SOCK") ?? "";
        return new AgentClient(chosen.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase) ? chosen : WindowsPipe);
    }

    // None when nobody answers: an agent that isn't running is no error.
    public IReadOnlyList<AgentIdentity> Identities() {
        try {
            var answer = Ask(RequestIdentities, []);
            if (answer.Length == 0 || answer[0] != IdentitiesAnswer)
                return [];
            var reader = new Reader(answer.AsMemory(1));
            var count = reader.UInt32();
            var found = new List<AgentIdentity>();
            for (var i = 0; i < count; i++) {
                var blob = reader.Bytes();
                var comment = Encoding.UTF8.GetString(reader.Bytes());
                found.Add(new AgentIdentity(new Reader(blob).Text(), blob, comment));
            }
            return found;
        } catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or InvalidDataException) {
            return [];
        }
    }

    // The signature as SSH puts it on the wire: its algorithm's name, then the bytes.
    public byte[] Sign(byte[] blob, byte[] data, uint flags) {
        var request = new MemoryStream();
        Writer.Bytes(request, blob);
        Writer.Bytes(request, data);
        Writer.UInt32(request, flags);
        var answer = Ask(SignRequest, request.ToArray());
        if (answer.Length == 0 || answer[0] != SignResponse)
            throw new IOException(answer.Length > 0 && answer[0] == Failure ? "The agent refused to sign" : "The agent answered something else");
        return new Reader(answer.AsMemory(1)).Bytes();
    }

    byte[] Ask(byte type, byte[] payload) {
        var name = Pipe[(Pipe.LastIndexOf('\\') + 1)..];
        using var stream = new NamedPipeClientStream(".", name, PipeDirection.InOut);
        stream.Connect(1000);
        var message = new byte[5 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(message, (uint)(payload.Length + 1));
        message[4] = type;
        payload.CopyTo(message, 5);
        stream.Write(message);
        stream.Flush();
        var header = new byte[4];
        stream.ReadExactly(header);
        var length = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (length > 256 * 1024)
            throw new InvalidDataException("The agent's answer is too long");
        var answer = new byte[length];
        stream.ReadExactly(answer);
        return answer;
    }

    public IPrivateKeySource KeySource(AgentIdentity identity) => new AgentKeySource(this, identity);

    sealed class AgentKeySource(AgentClient agent, AgentIdentity identity) : IPrivateKeySource {
        public IReadOnlyCollection<HostAlgorithm> HostKeyAlgorithms { get; } = identity.KeyType == "ssh-rsa"
            ? [new AgentAlgorithm("rsa-sha2-512", agent, identity.Blob, RsaSha512), new AgentAlgorithm("rsa-sha2-256", agent, identity.Blob, RsaSha256)]
            : [new AgentAlgorithm(identity.KeyType, agent, identity.Blob, 0)];
    }

    sealed class AgentAlgorithm(string name, AgentClient agent, byte[] blob, uint flags) : HostAlgorithm(name) {
        public override byte[] Data => blob;
        public override byte[] Sign(byte[] data) => agent.Sign(blob, data, flags);
        public override bool VerifySignature(byte[] data, byte[] signature) => throw new NotSupportedException();
    }
}

// SSH's own encoding: big-endian lengths, then bytes.
struct Reader(ReadOnlyMemory<byte> data) {
    int at;
    public uint UInt32() {
        if (at + 4 > data.Length) throw new InvalidDataException("Too short");
        var value = BinaryPrimitives.ReadUInt32BigEndian(data.Span[at..]);
        at += 4;
        return value;
    }
    public byte[] Bytes() {
        var length = (int)UInt32();
        if (length < 0 || at + length > data.Length) throw new InvalidDataException("Too short");
        var bytes = data.Span.Slice(at, length).ToArray();
        at += length;
        return bytes;
    }
    public string Text() => Encoding.UTF8.GetString(Bytes());
}

static class Writer {
    public static void UInt32(Stream s, uint value) {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, value);
        s.Write(b);
    }
    public static void Bytes(Stream s, byte[] bytes) {
        UInt32(s, (uint)bytes.Length);
        s.Write(bytes);
    }
}
