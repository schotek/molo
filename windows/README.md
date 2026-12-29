# Molo for Windows

A native WinUI 3 client, shipped as MSIX through the Microsoft Store, that needs
nothing installed first. SSH runs inside Molo (SSH.NET), not through ssh.exe, and
one login per host carries its terminals, files, statistics and tunnels.

| Folder | What it is |
| --- | --- |
| `src/Molo.App` | The WinUI 3 app: the window, terminals (xterm.js in WebView2), dialogs |
| `src/Molo.Core` | Everything without a window: hosts, passwords, backups, SSH, SFTP |
| `tests/Molo.Core.Tests` | xUnit; unit tests, and integration tests against real servers |
| `tools/` | `run-dev.ps1` builds, registers and starts the app; `dev.ps1` drives a Debug build |
| `spike/` | Phase 0, throwaway: what the port depends on, and its results |

## Molo.App

The side list has the hosts with their folders; typing searches them, accents
aside. Tabs sit in the title bar and split side by side or top and bottom, as on
Linux, with the same Ctrl+Shift shortcuts (Ctrl+Shift+H lists them). A terminal
says how far its connection is, and once it ends, why, with a way to connect
again or to look at a server's changed key. Logging in asks in the window: a new
server's key, a password, a key's passphrase, a second factor.

A host's files (Ctrl+Shift+O) open in two panels, this computer on the left,
with the keys of a two-panel manager: F2 renames, F3 views, F5 copies to the
other side, F7 makes a folder, F8 deletes (to the Recycle Bin on this computer).
Files dragged in from Explorer go to the server. Transfers queue up under the
panels, with their speed and what is left, and can be stopped; a download
appears under its name only once it is whole.

Tunnels (Ctrl+Shift+P) run inside Molo, each on a connection of its own, as on
Linux, where systemd runs them. One that was up and lost its connection tries
again, more slowly each time; one that never came up says why. Closing the window
leaves them on, with Molo's icon in the notification area; Molo ends with the
last of them, or from that icon's menu.

Under the panes, a thin line tells how busy the server in front is (processor,
memory, swap, disks) and how fast its connection goes. The numbers come from a
script that runs on the server over the connection its terminals or files have
open, as on Linux; Molo never logs in for them. A tunnel's pane draws what went
through it over the last minute.

Strings come from Linux's catalogs (`src/i18n`) as they are; `src/Molo.App/i18n`
adds what only Windows says.

    tools/run-dev.ps1                 # build (Debug, x64), register from bin, start
    tools/dev.ps1 state               # what the window shows
    tools/dev.ps1 open <host id>      # also: key, type, screen, dialog, press, fill, click

The development pipe is compiled into Debug builds only.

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
| `Ssh/TerminalSession` | One shell on a host's shared connection: output, input, size, how it ended |
| `Tabs/Workspace` | Tabs and their splits, as fractions of the window; focus by direction |
| `Store/HostBook` | The side list, search without accents, saving and deleting hosts and folders |
| `FileManager/` | The two panels' folders, this computer's side, a host's side with its queue of transfers |
| `Stats/StatsReader`, `Stats/ServerStats` | The statistics script, what it prints, and running it over an open connection |
| `Stats/Traffic` | Speed and the last minute, from a connection's counters |
| `Tunnels/TunnelRunner` | The tunnels, each on its own connection; their state, and trying again |
| `Store/HostBookTunnels` | Saving and deleting tunnels, as the dialog does |
| `Text/Translator` | Linux's JSON catalogs, with their plural rules |

SFTP needs internals of SSH.NET, made visible with Krafs.Publicizer; the version
is pinned exactly in `Molo.Core.csproj`, and the tests cover each of them.

## Tests

    dotnet test tests/Molo.Core.Tests

Integration tests are skipped unless their server is given:

| Variable | Server |
| --- | --- |
| `MOLO_TEST_SSH=host:port:user:<keys folder>` | Logins, host keys and tunnels (forwards start no console): `client_ed25519`, and `client_enc` with the passphrase `molo pass`. `spike/tools/test-sshd.sh` starts one on 127.0.0.1:2222. No channels: Windows' sshd started as a user opens a console window for each, SFTP's too |
| `MOLO_TEST_LINUX=host:port:user` | Password logins, terminals, SFTP and ProxyJump; the password as the generic credential `Molo-test/linux` (`cmdkey /generic:Molo-test/linux /user:<user> /pass`). ProxyJump is skipped when the server doesn't forward |
