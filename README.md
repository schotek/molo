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

## Shortcuts

| Keys | Action |
|---|---|
| Ctrl+Shift+F | Search hosts |
| Enter | Connect to the selected host, or go to its terminal |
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
