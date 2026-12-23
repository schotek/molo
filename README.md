# Molo

SSH hosts and terminals for Omarchy. Molo keeps a searchable list of hosts and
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

Terminals of one host share a connection, so only the first one logs in. It
stays open for a minute after the last one closes.

## Tunnels

The Tunnels side of the list switches them on and off. Each one runs as a
systemd user service (`molo-tunnel-<id>`), so it stays up after the window
closes, until it is switched off, the connection drops, or you log out. A
dropped tunnel shows why and isn't started again by itself. One whose direction
was guessed by the import asks before it starts.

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
| Ctrl+Shift+N / Ctrl+Shift+E | New host / edit the selected one |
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

Needs `cmake`, Qt 6 (base, declarative, svg), `libsecret` and `qmltermwidget`.

    bin/build
    bin/test
    cmake --install build --prefix ~/.local
