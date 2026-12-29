# Molo for Windows

A native WinUI 3 client, shipped as MSIX through the Microsoft Store, that needs
nothing installed first. SSH runs inside Molo (SSH.NET), not through ssh.exe, and
one login per host carries its terminals, files, statistics and tunnels.

| Folder | What it is |
| --- | --- |
| `src/Molo.Core` | Everything without a window: hosts, passwords, backups, SSH, SFTP |
| `tests/Molo.Core.Tests` | xUnit; unit tests, and integration tests against real servers |
| `spike/` | Phase 0, throwaway: what the port depends on, and its results |

## Molo.Core

| Part | What it does |
| --- | --- |
| `Store/` | `hosts.json` as on Linux and the Mac; the data folder (the package's LocalState) |
| `Secrets/` | Passwords in Windows Credential Manager, as `Molo/<identity>`, on this computer only |
| `Backups/` | `.molo` export and import (scrypt + AES-256-GCM, version 1), Termius import |
| `Ssh/SshConfig` | `~/.ssh/config`: Host, Match host, Include, ProxyJump, IdentityFile, tokens |
| `Ssh/KnownHosts` | Molo's `known_hosts` first, the user's read too; hashed names, @revoked |
| `Ssh/Agent` | An SSH agent on a named pipe (Windows' own by default) |
| `Ssh/Connector` | Logs in: agent, key files (passphrase only when needed), keyboard-interactive, password (stored first, then asked); checks the server's key; ProxyJump |
| `Ssh/SessionPool` | One connection per host, kept a minute after the last user lets go |
| `Ssh/Relay` | The loopback hop that counts a connection's traffic without admin rights |
| `Ssh/Sftp` | SFTP on the shared connection, with writes and reads kept in flight |

SFTP needs internals of SSH.NET, made visible with Krafs.Publicizer; the version
is pinned exactly in `Molo.Core.csproj`, and the tests cover each of them.

## Tests

    dotnet test tests/Molo.Core.Tests

Integration tests are skipped unless their server is given:

| Variable | Server |
| --- | --- |
| `MOLO_TEST_SSH=host:port:user:<keys folder>` | Public keys only: `client_ed25519`, and `client_enc` with the passphrase `molo pass`. `spike/tools/test-sshd.sh` starts one on 127.0.0.1:2222. It runs no commands: Windows' sshd started as a user opens a console window for each |
| `MOLO_TEST_LINUX=host:port:user` | Password logins and commands; the password as the generic credential `Molo-test/linux` (`cmdkey /generic:Molo-test/linux /user:<user> /pass`) |
