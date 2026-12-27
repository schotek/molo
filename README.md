# Molo

Molo manages SSH hosts, terminals, SFTP transfers and tunnels on **Omarchy**
and **macOS**. Both apps use the system SSH client and can exchange
encrypted `.molo` backups. Saved passwords live in the desktop keyring on
Linux and in Keychain on the Mac.

| Platform | Get started | Guide |
| --- | --- | --- |
| Omarchy | [Install the Linux package](#install) | [Hosts](#hosts) · [Files](#files) · [Tunnels](#tunnels) · [Shortcuts](#shortcuts) |
| macOS 27+ | [Build the native app](#macos) | [Mac guide](macos/README.md) · [Import a backup](macos/README.md#backups) · [MCP](macos/README.md#mcp) |

![Two terminals of one host, side by side on Omarchy](docs/terminals.png)

## macOS

The native SwiftUI app includes split terminals, Quick Look previews,
drag-and-drop uploads from Finder, live traffic graphs and menu bar controls
for tunnels. Closing the main window keeps tunnels running until you quit Molo.

With Xcode, the macOS 27 SDK and Homebrew installed, run the following
from the repository root.

```sh
brew install libsodium
bin/build-macos
open build/Molo.app
```

Press **⌘N** to add a host or **⌘⇧I** to import existing connections.
See the [Mac guide](macos/README.md) for credentials, keyboard shortcuts,
MCP permissions, testing and DMG packaging.

The rest of this page covers **Omarchy**.

## Install

Each [release](https://github.com/schotek/molo/releases) has a package for `x86_64` and one
for `aarch64` (`uname -m` says which is yours). Download it and install it with pacman, which
brings what Molo needs:

    sudo pacman -U molo-<version>-<arch>.pkg.tar.zst

Molo is then in the app launcher. To have its [widget](#bar-widget) in the bar too:

    ln -s /usr/share/molo/plugin/schotek.molo ~/.config/omarchy/plugins/
    omarchy bar put schotek.molo --section centerEnd --index 0

A new version installs the same way, over the old one; run `omarchy-restart-shell` after it
for the new widget. The packages aren't signed; `SHA256SUMS` in the release has their
checksums. To remove Molo:

    omarchy plugin remove schotek.molo
    sudo pacman -R molo

Hosts stay in `~/.local/share/molo` and passwords in the keyring.

## Export and import

`⋮` beside the search writes hosts, tunnels, their passwords and the keys of
known servers to one `.molo` file, and reads such a file back. The export is
encrypted with a password (scrypt and AES-256-GCM), or in the open, when anybody
who gets the file can read the passwords in it. SSH keys from `~/.ssh` aren't in
it.

An import adds what isn't there yet. Hosts and tunnels that are there already stay
as they are unless you tick that they should be replaced, and nothing is ever
removed. A server whose key is known keeps it.

    molo export <file> [--encrypt]
    molo import <file> [--replace]

do the same in a terminal, and ask for the password there or read it from a pipe.

### From Termius

    molo import <folder>

reads a decrypted Termius export (`termius.json`, `secrets.json`,
`known_hosts`). Hosts and tunnels go to `~/.local/share/molo/hosts.json`,
passwords only to the keyring.

Molo is an independent project. It isn't made, endorsed or supported by Termius, whose name
is used here only to say what the import reads.

## Hosts

Add one with `+`, and change or delete one with `⋯` on its row. Hosts from an
import may share a password; a new password is for the edited host alone unless
the dialog is told to change it for the others too.

Hosts can be sorted into folders: with the right mouse button on a host, or in its dialog. A click
on a folder hides its hosts or shows them again, and `⋯` on it renames or removes it. A folder is
there as long as a host is in it, and removing one leaves its hosts in the list. Searching looks
into closed folders too, and finds hosts by the name of their folder.

Tunnels are in the folder of the host they go through. Theirs close on their own; a dot on a
closed one says that a tunnel in it is on, and a red one that it has failed.

While a host is connecting, its place in the window says how far it is. That
makes way as soon as ssh asks or reports something.

When a server shows another key than the one it is known by, ssh refuses to connect. `Check the
key…` under the terminal then shows both fingerprints, and trusts the new key once you agree. That
is right after a server was reinstalled; if you don't know why the key changed, compare it on the
server first. Only the key you were shown is taken on, and only in Molo's own `known_hosts`.

Terminals of one host share a connection, so only the first one logs in. It
stays open for a minute after the last one closes.

`☰` at the end of the tabs, or the right mouse button in a terminal, has what can be done with
it: copy the selected text, paste, split, and change the size of the text. It also types the
host's stored password where the cursor is, for `sudo` and the like. Enter stays with you, so
look first that something asks for a password: anywhere else it can be read on the screen. A
program that uses the mouse itself, such as `htop`, leaves both selecting and the menu to the
mouse with Shift.

`Show which hosts are available` in the settings (`⋮` beside the search) puts a dot at each host:
green when it answers, red when it doesn't, hollow when the way there leads through another
server. Once a minute, while the window is in use, Molo opens a connection to each one's SSH port
and closes it again, without logging in. It is off at first, because servers may note that.

The edge of the list drags to make it wider or narrower; a double click puts it back.

A thin line under the terminal says how busy the server is, every second: its processor,
memory, swap and disks. Point at one for more. The numbers come over the connection that is
open already, from a small command that runs there as long as the host is in front. A server
that isn't Linux, or runs no commands, has none of them.

At the end of the line is how fast the connection receives (↓) and sends (↑). That is all of
the host's shared connection: its terminals and files together, with what SSH itself adds. It
is counted on this computer. When the way there leads through another server (`ProxyJump` or
`ProxyCommand`), it can't be told and shows a dash.

## Files

The folder on a host's row, or Ctrl+Shift+O, opens a two-panel file manager in a
tab: this computer on the left, the host over SFTP on the right. It shares the
connection of the host's terminals. Nobody can answer a question there, so a
server that is new, or that asks for a code, wants a terminal first.

| Keys | Action |
|---|---|
| Tab | The other panel |
| Enter / Backspace | Open the folder / folder above |
| / | Type a path |
| Space, Insert, Ctrl+click | Pick out, for more files at once |
| F2 | Rename |
| F3 | View the file, in the same preview that Space opens in Omarchy's file manager |
| F5 | Copy to the folder open in the other panel |
| F7 | New folder |
| F8, Delete | Delete: to the trash on this computer, for good on the server |
| Ctrl+R | Read the folder again |

![The file manager: this computer on the left, the server on the right](docs/files.png)

To view a file of the server, Molo fetches a copy into a temporary folder that only you can
read. The copy can't be written to, and is gone once you view another file or close the files.

Under the panels, each transfer shows how much is done, how fast it goes, how
long is left and, for a folder, which file it is at. Afterwards it says how long
it took and the average speed, and goes away after ten seconds unless something
went wrong or was left out.

Files can also be dropped on the host's panel from another program. Nothing is
overwritten without asking. A download appears under its name only once it is
whole; an upload that replaces a file writes into it, which keeps its owner and
rights, so one that breaks off leaves it incomplete. Links inside a folder are
left out.

## Tunnels

![Tunnels with their switches, and the traffic of one of them](docs/tunnels.png)

The Tunnels side of the list switches them on and off; `+` and `⋯` add, change
and delete them. Each one runs as a
systemd user service (`molo-tunnel-<id>`), so it stays up after the window
closes, until it is switched off or you log out. One that worked and dropped
connects again by itself, a minute apart at most. One that never worked, or that
the server refuses to log in, stays off and shows why, because repeated wrong
logins get people locked out.

Once a tunnel is on, what it leads to opens in the default browser, over https
if the port speaks it. Turn that off in the tunnel's dialog where there is no web
page, such as for a database. It doesn't open again when a dropped tunnel is back.

A click on a tunnel switches it on and opens a tab with its traffic: graphs of what it
received and sent over the last minute, and how much it was since it connected. The graphs
start when the tab is opened. Closing it leaves the tunnel on, and a click on the tunnel
opens it again. The switch on its row turns it off, which closes the tab too. When a tunnel
fails, its tab stays and says why.

A tunnel whose direction was guessed by the import asks
before it starts, until it is saved in its dialog.

## AI (MCP)

`molo mcp` is a [Model Context Protocol](https://modelcontextprotocol.io) server
on stdin and stdout, so an AI client can use your servers. For Claude Code:

    claude mcp add --scope user molo -- molo mcp

It reaches only hosts with `Allow AI to use it` ticked in their dialog, which no
host has at first, not even after an import. The list marks those that have it with `AI`. It can list them and their tunnels,
list folders and read files without asking. Before it runs a command, writes a
file, copies something either way or switches a tunnel, a window shows exactly
what is to happen; Esc denies, Ctrl+Enter allows, and no answer in five minutes is a
no. It never hands out passwords.

![The question before a command is run](docs/approve.png)

What it reads goes to the AI, so think twice about a host with secrets in its
files. A server that is new wants a terminal in Molo first.

## Bar widget

`plugin/schotek.molo` is an Omarchy bar widget: how many tunnels are on, and a
panel that searches hosts and tunnels, connects and switches. [Install](#install) says how to
put it there from the package; from a checkout it is

    ln -s "$PWD/plugin/schotek.molo" ~/.config/omarchy/plugins/
    omarchy bar put schotek.molo --section centerEnd --index 0

![The panel under the widget](docs/widget.png)

## Shortcuts

| Keys | Action |
|---|---|
| Ctrl+Shift+F / Ctrl+Shift+P | Search hosts / tunnels |
| Enter | Connect to the selected host, or go to its terminal; switch the selected tunnel |
| Shift+Enter | Connect beside the current terminal |
| Ctrl+Shift+N / Ctrl+Shift+E | New host or tunnel / edit the selected one |
| Ctrl+Shift+O | Files of the host |
| Ctrl+Shift+X / Ctrl+Shift+I | Export / import |
| Ctrl+, | Settings |
| Ctrl+Shift+T | Same host in a new tab |
| Ctrl+Shift+D / Ctrl+Shift+S | Split side by side / top and bottom |
| Ctrl+Shift+arrows | Move between split terminals |
| Ctrl+Tab / Ctrl+Shift+Tab | Next / previous tab |
| Ctrl+Shift+C / Ctrl+Shift+V | Copy / paste in the terminal |
| Ctrl+Shift+K | Type the stored password, without Enter |
| Ctrl++ / Ctrl+- / Ctrl+0 | Bigger / smaller / usual text |
| Ctrl+Shift+R | Connect again |
| Ctrl+Shift+W | Close the terminal |
| Ctrl+Shift+H | Show or hide the shortcuts |
| Ctrl+Shift+Q | Quit |

## Build

Needs `cmake`, Qt 6 (base, declarative, svg), `libsecret`, `openssl` and `qmltermwidget`. The
tests also use the `sftp-server` of `openssh`.

    bin/build
    bin/test
    cmake --install build --prefix ~/.local

A build in `~/.local` goes before the package; `xargs rm < build/install_manifest.txt` removes it.

`packaging/arch` has the `PKGBUILD`. Pushing a tag `v<version>`, the same as in `CMakeLists.txt`,
builds both packages on GitHub and publishes them as a release.
