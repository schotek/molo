# Molo for macOS

[Project overview](../README.md) · [Build](#build) · [Backups](#backups) · [MCP](#mcp) · [Tests and distribution](#tests-and-distribution)

## Build

Use macOS 27 or later, Xcode with the macOS 27 SDK, and Homebrew in its
default location. Run these commands from the repository root.

    brew install libsodium
    bin/build-macos
    open build/Molo.app

The script builds for the current Mac. It chooses the sole Apple Development
identity when available and otherwise signs ad hoc. Set `SIGN` to select an
identity explicitly, or `SIGN=-` to force ad hoc signing. Drag `build/Molo.app`
to Applications to install it.

## Connect to a host

Press **⌘N** in **Hosts** to save an SSH destination. To bring over existing
connections, [import a backup](#backups).

Open tabs are listed at the top of the sidebar. Use the toolbar arrows to
switch tabs. The centre field shows the active address and filters the
selected **Hosts** or **Tunnels** list as you type. Return opens the first
match. Use **+** on the right or **⌘T** to pick a host for a new terminal tab.
Click a host to open a terminal or use its menu for SFTP.

The terminal uses [SwiftTerm](https://github.com/migueldeicaza/SwiftTerm)
with the system OpenSSH tools, SSH agent, config and known hosts.

## Tunnels

Choose **Tunnels** and press **⌘N** to save a new tunnel. To start or stop
forwarding, use the switch next to the tunnel. Click the name to see the SSH
prompt and connection status. Closing the tab stops the tunnel. Closing
the main window leaves tunnels running until you quit Molo. Use the menu
bar icon to search hosts, switch tunnels or reopen the window. A dot on a
collapsed folder indicates connected, pending or failed tunnels.

After a working tunnel drops, Molo waits for its SSH port to become reachable
with increasing delays up to one minute, then tries to reconnect without
opening the browser again. An unsuccessful login requires a manual restart.
Local tunnels can open a browser automatically after SSH confirms forwarding.
For automatic opening Molo probes TLS on the forwarded port. If detection
fails, destination ports ending in 443 default to HTTPS and others to HTTP.
Use the globe menu in the status bar to choose either protocol manually.

After login, a tunnel tab displays receive and send rates over the last
minute and byte totals since the connection began. Regular terminal tabs
show rates in the status bar for the shared SSH connection, including
other tabs and transfers using that connection. Molo reads macOS nettop
counters for the SSH transport, including SSH overhead. If the socket is
unavailable (for example with an external proxy), rates show a dash.

## Folders and monitoring

Use **Move to Folder** in the host menu to create or choose a folder.
The folder menu renames it or removes the grouping while keeping its hosts
and tunnels. The two lists remember collapsed folders independently.
**⌘⇧F** searches hosts and **⌘⇧P** searches tunnels, including collapsed
groups. Search ignores case and diacritics.

The strip under a visible Linux terminal shows CPU, RAM, swap and disk use.
Click it for the CPU model, load averages and disk details. A read-only
shell command samples Linux `/proc` and `df` once a second over the existing
shared SSH connection. No statistics appear on unsupported hosts.

**Molo → Settings** (**⌘,**) controls statistics and optional availability
checks. Availability is off by default. When enabled with the window active,
Molo resolves SSH aliases locally and checks each direct SSH port once a
minute without logging in. Servers may log the connection. Green means
the port answered, red means the connection failed and an empty circle
means pending or unknown, including hosts using ProxyJump or ProxyCommand.

## Terminals and files

**⌘⇧D** opens a second SSH terminal beside the first and **⌘⇧S** opens
one below it. Use a different host’s menu to put that host in the second
pane. The same shortcuts change the orientation of a split. Drag the divider
to resize, use the text size menu in each pane, or close just one pane with
its bottom close button. Closing the tab ends both sessions.

The folder button beside a host or **⌘⇧O** in its SSH tab opens **Files**.
The Mac is on the left, the server on the right. Double-click folders or
type a path and press Return. Select files or folders and use **Upload**
or **Download**. The progress bar shows the current file, speed and estimated
time left for that file. A successful batch shows its total size, elapsed
time and average speed for ten seconds.

Drop files or folders from Finder onto the server panel to upload them to
the displayed directory. If names collide in either direction, **Keep Both**
numbers incoming copies before the extension. **Skip Conflicts** transfers only
the remaining items. Choose **Cancel** in the conflict dialog to stop the
whole batch before copying starts.

Folder copies skip links and special files. Cancelling a transfer leaves
completed files and folders in place. Local deletions use the Trash.
Remote deletion is permanent and only empty directories can be removed.

Double-click a file or press Space or F3 to preview it with Quick Look.
Remote previews use a private, read-only temporary copy that Molo removes
when the preview closes. Press Escape to close the preview.

With the file list focused, Tab switches panels, Return opens the selected item, Backspace goes
up a folder and / focuses the path field. F2 renames, F5 copies to the
other panel, F7 creates a folder and F8 or Forward Delete asks for deletion
confirmation. Depending on your keyboard settings, hold Fn for function keys.

Open a terminal first to verify a new host key or enter a second factor.
The SSH terminal shares its connection with other terminals and SFTP for
the same host, and keeps it available for 60 seconds after the last session.
**Open SFTP** still opens the interactive command-line client.

The **Terminal** menu lists shortcuts including ⌘⇧T for a second terminal,
⌘⇧ plus an arrow for pane focus, ⌘⇧K to type a saved password, ⌘⇧R to retry
an exited session and ⌘⇧W to close the tab. Control-Tab cycles tabs.

For ordinary files, **Replace Files** stages the entire new file before
renaming it over the original. This can change ownership and permissions.
Remote replacement requires the OpenSSH POSIX rename extension. Directory,
link and ambiguous name conflicts cannot be replaced.

## Host credentials and server keys

**Edit Host** can save a new password in Keychain, share another host’s
identity or detach the current password. A replacement applies to just this
host unless you opt to change it for all hosts sharing the identity.
Changing the destination resets its original password association and AI access.

**Check Server Key** on the host menu or below a failed session compares
saved fingerprints with the keys offered by a direct SSH server. Verify
the selected fingerprint with the administrator over an independent channel
before accepting. Only Molo’s `known_hosts` is updated. Reconnect afterwards.
ProxyJump, ProxyCommand and HostKeyAlias need manual verification.

## Command line

The executable inside the app is `Molo.app/Contents/MacOS/Molo`. Use
`--help` for commands, `list` for IDs, `connect HOST`, `files HOST`,
`sftp HOST` or `tunnel ID` to open a session.

## MCP

Configure an MCP client to launch the executable over stdio. For an app
installed in Applications, the client configuration looks like this.

```json
{
  "mcpServers": {
    "molo": {
      "command": "/Applications/Molo.app/Contents/MacOS/Molo",
      "args": ["mcp"]
    }
  }
}
```

For one-off checks from a noninteractive shell, pipe a finite batch of
JSON-RPC lines through `bin/mcp-macos`. It starts the app via LaunchServices
without a Terminal window and returns the replies after EOF. The normal
approval and Keychain dialogs remain available. Set `MOLO_APP` to use an
installed bundle instead of `build/Molo.app`. Interactive MCP clients should
use the executable directly.

Enable each host explicitly in **Edit Host**. The client can read files
and directory listings on permitted hosts without confirmation. Treat
sensitive files on those hosts as accessible to that client. Commands,
writes, uploads, downloads and tunnel changes require a separate native
approval each time. Escape or five minutes without a response denies the
request. MCP tunnel status and controls are scoped to that client process.
Its tunnels stop at EOF. Open an ordinary terminal first for new host keys.

## Backups

Use **Tabs and Actions → Import** to choose a Linux or Mac version 1
`.molo` backup, `hosts.json` or a decrypted Termius folder. Review the
counts before importing. Matching IDs are kept unless you choose to replace
them. Importing never removes other hosts or tunnels. Trust server keys
only from a backup you trust. Molo keeps its own `known_hosts` alongside
`hosts.json` in `~/Library/Application Support/molo` (or `MOLO_DATA_DIR`).
When present, Molo uses this file and the standard user known-hosts files
in place of any custom `UserKnownHostsFile` setting.

SSH, SFTP and tunnels use OpenSSH's askpass helper to supply a saved
Keychain password once per session. A refused password, second factor or
key passphrase is requested in the terminal. **Type Password** is still
available for manual entry, for example at a sudo prompt. It does not
press Return. Passwords typed into the terminal are never saved.

**Tabs and Actions → Export** writes a `.molo` file with hosts, tunnels, Molo's server
keys and optionally saved passwords. Encryption is on by default. Anyone
with an unencrypted copy can read the included passwords. SSH private
keys and the system known-hosts files are never exported.

## Tests and distribution

Run the release tests with the optional loopback traffic test enabled from
the repository root. The SFTP tests use a local server and temporary files.

```sh
MOLO_TEST_LOOPBACK=1 swift test --package-path macos -c release
bin/package-macos
```

`bin/package-macos` builds an architecture-specific DMG in `build/`. A local
development signature is intended for testing. For a public build, set
`SIGN` to the full Developer ID Application identity and `NOTARY_PROFILE` to
an existing notarytool Keychain profile. Only when that profile is supplied
does the script submit the image to Apple, staple and validate the ticket.
