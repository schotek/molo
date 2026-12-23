# Molo

SSH hosts, terminals, files and tunnels for Omarchy. Molo keeps a searchable list of hosts and
opens them with the system's `ssh`; passwords live in the desktop's keyring.

## Import

    molo import <folder>

reads a decrypted Termius export (`termius.json`, `secrets.json`,
`known_hosts`). Hosts and tunnels go to `~/.local/share/molo/hosts.json`,
passwords only to the keyring.

## Hosts

Add one with `+`, and change or delete one with `⋯` on its row. Hosts from an
import may share a password; a new password is for the edited host alone unless
the dialog is told to change it for the others too.

While a host is connecting, its place in the window says how far it is. That
makes way as soon as ssh asks or reports something.

Terminals of one host share a connection, so only the first one logs in. It
stays open for a minute after the last one closes.

## Files

`Files` on a host's row, or Ctrl+Shift+O, opens a two-panel file manager in a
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
| F5 | Copy to the folder open in the other panel |
| F7 | New folder |
| F8, Delete | Delete: to the trash on this computer, for good on the server |
| Ctrl+R | Read the folder again |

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

A tunnel whose direction was guessed by the import asks
before it starts, until it is saved in its dialog.

## Bar widget

`plugin/schotek.molo` is an Omarchy bar widget: how many tunnels are on, and a
panel that searches hosts and tunnels, connects and switches.

    ln -s "$PWD/plugin/schotek.molo" ~/.config/omarchy/plugins/
    omarchy bar put schotek.molo --section centerEnd --index 0

## Shortcuts

| Keys | Action |
|---|---|
| Ctrl+Shift+F / Ctrl+Shift+P | Search hosts / tunnels |
| Enter | Connect to the selected host, or go to its terminal; switch the selected tunnel |
| Shift+Enter | Connect beside the current terminal |
| Ctrl+Shift+N / Ctrl+Shift+E | New host or tunnel / edit the selected one |
| Ctrl+Shift+O | Files of the host |
| Ctrl+Shift+T | Same host in a new tab |
| Ctrl+Shift+D / Ctrl+Shift+S | Split side by side / top and bottom |
| Ctrl+Shift+arrows | Move between split terminals |
| Ctrl+Tab / Ctrl+Shift+Tab | Next / previous tab |
| Ctrl+Shift+C / Ctrl+Shift+V | Copy / paste in the terminal |
| Ctrl+Shift+R | Connect again |
| Ctrl+Shift+W | Close the terminal |
| Ctrl+Shift+H | Show or hide the shortcuts |
| Ctrl+Shift+Q | Quit |

## Build

Needs `cmake`, Qt 6 (base, declarative, svg), `libsecret` and `qmltermwidget`. The
tests also use the `sftp-server` of `openssh`.

    bin/build
    bin/test
    cmake --install build --prefix ~/.local
