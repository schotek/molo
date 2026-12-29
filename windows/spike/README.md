# Windows, phase 0

Throwaway code that answers the questions the Windows port depends on before
phase 1 starts. Nothing here is meant to ship. The decision it serves: a native
**WinUI 3** client, shipped as **.msix** through the Microsoft Store, that works on
a stock Windows install, so it can't rely on the optional OpenSSH client.

| Folder | What it is |
| --- | --- |
| `SshProbe/` | Console probe: SSH.NET doing everything Molo does over one login |
| `MoloSpike/` | WinUI 3 app: xterm.js in WebView2 on an SSH.NET shell, tray icon, packaged as MSIX |
| `MoloSpikeCli/` | The console half of the package, `molo-spike.exe` by its execution alias |
| `tools/` | A test sshd, icons from `share/molo.svg`, a screenshot, and register/launch/stop for the loose package |

## Results (2026-12-28, Windows 11 26100, x64)

| Question | Answer |
| --- | --- |
| SSH without `ssh.exe` | **Yes.** SSH.NET 2026.0.1 (MIT): ed25519 and RSA PEM keys, curve25519, sntrup761 and mlkem768x25519 offered, chacha20-poly1305 and AES-GCM, OpenSSH certificates in the API |
| One login for everything (what ControlMaster gives on Linux) | **Yes.** Two pty terminals, an exec channel, SFTP and a local tunnel ran at once over one session. SFTP needs SSH.NET's internal `SftpSession` on the shared session, reached with Krafs.Publicizer |
| Traffic of a connection | **Yes, without admin rights.** SSH.NET connects through a loopback relay that counts the bytes (`SshProbe/Relay.cs`) |
| ProxyJump | **Yes.** The inner session goes through a port the jump session forwards, and its traffic is counted too |
| `.molo` crypto | **Yes.** scrypt in C# (RFC 7914 vector passes), 0.8 s for Molo's N=2^17, r=8, p=1; AES-256-GCM is in .NET |
| Terminal | **Yes.** xterm.js 6.0.0 in WebView2, from the package via a virtual host and a strict CSP; typing, output and Czech UTF-8 checked end to end. No ConPTY: the bytes go straight to the SSH channel |
| Window closed, tunnels on | **Yes.** The window hides, the tray icon stays (H.NotifyIcon.WinUI), the session and its tunnel kept answering |
| One instance | **Yes.** A second start brings the first window up (`AppInstance` redirection) |
| CLI and MCP from the package | **Yes.** `molo-spike.exe` (`AppExecutionAlias`, console subsystem) runs with the package identity and its LocalState, talks to the app over a named pipe open to this user only, and keeps stdio clean for MCP: UTF-8, `\n`, no BOM |
| Start at login | **Declared and readable.** `StartupTask` reports `Disabled` until the user turns it on |
| MSIX for x64 and ARM64 | **Builds** with `dotnet build`, unsigned, about 96 MB each |

Run it again:

    tools/test-sshd.sh <empty dir>            # leaves sshd on 127.0.0.1:2222
    dotnet run -c Release --project SshProbe -- 127.0.0.1 2222 $USERNAME <that dir>

The test sshd runs as the signed-in user, in the desktop session. Every **exec**
channel then starts a console of its own, which Windows hands to the default terminal:
with Windows Terminal set as that, each command opens a window that fails with
0x800700e8. SFTP does the same, since sftp-server is started through cmd; only a
terminal (pty) and a forward (ProxyJump) don't. Use it for logins and host keys, and
everything with a channel against a Linux server, or sshd as the Windows service
(which needs admin to set up).
It is no server for CI.

## What phase 1 has to take into account

- **SSH.NET internals.** `BaseClient.Session`, `ServiceFactory.CreateSftpSession` and
  `ISftpSession` are internal. Pin the exact SSH.NET version, keep a test on every
  one of them, and ask upstream for a public API (or keep a small fork).
- **Cipher order.** SSH.NET offers aes-ctr first; Molo moves ctr and cbc to the end
  (done in the probe, which then negotiates aes128-gcm).
- **What system ssh did for us** has to be written: `~/.ssh/config` (Host, HostName,
  User, Port, IdentityFile, ProxyJump), Molo's own `known_hosts` with the user's read
  too, and an **SSH agent client**: SSH.NET has none, and the Windows agent speaks on
  `\\.\pipe\openssh-ssh-agent`.
- **File names.** SSH.NET's SFTP takes paths as strings in one encoding, while Molo's
  C++ treats remote names as bytes. Names that aren't UTF-8 need a decision.
- **Windows servers** answer SFTP with paths such as `/C:/Users/name`, and their
  terminals repaint through ConPTY (fine in xterm.js, but not plain text).
- **Package size.** The Windows App SDK metapackage brings onnxruntime and DirectML
  (about 40 MB) that Molo doesn't use. Reference only the parts needed, or depend on
  the Windows App SDK framework package, which the Store installs, and trim.
- **The loopback relay** accepts one connection and then closes its port. Another
  local process could take that one connection first: it would get nothing but TCP to
  the server, and the host key check still stands, but the code should say so.
- **The pipe** must stay restricted to the current user (done here with an ACL).

## Not verified yet

- Password and keyboard-interactive logins, so also second factors: the test sshd
  runs as a normal user and can only do public keys. **Needs a Linux test server.**
- mlkem768x25519 and sntrup761 against a server that has them (the local sshd,
  OpenSSH for Windows 9.5, settled on curve25519).
- The agent (the Windows agent service is off and needs admin to start), and user
  certificates.
- Server statistics on Linux: the exec channel works, the `/proc` script is unchanged.
- **WACK** (`appcert.exe` needs an elevated prompt) and Store submission, including
  the justification for `runFullTrust`.
- How it looks: screenshots from this session came out blank, so nobody has looked
  at the window yet. Mica, the title bar and the terminal's colours need a human eye.
- Windows 10 1809, the oldest version the manifest allows.
