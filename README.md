# Molo

SSH hosts and terminals for Omarchy. Molo keeps a searchable list of hosts and
opens them with the system's `ssh`; passwords live in the desktop's keyring.

## Import

    molo import <folder>

reads a decrypted Termius export (`termius.json`, `secrets.json`,
`known_hosts`). Hosts and tunnels go to `~/.local/share/molo/hosts.json`,
passwords only to the keyring.

## Shortcuts

| Keys | Action |
|---|---|
| Ctrl+Shift+F | Search hosts |
| Enter | Connect to the selected host |
| Ctrl+Shift+C / Ctrl+Shift+V | Copy / paste in the terminal |
| Ctrl+Shift+R | Connect again |
| Ctrl+Shift+W | Disconnect |
| Ctrl+Shift+H | Show or hide the shortcuts |
| Ctrl+Shift+Q | Quit |

## Build

Needs `cmake`, Qt 6 (base, declarative, svg), `libsecret` and `qmltermwidget`.

    bin/build
    bin/test
    cmake --install build --prefix ~/.local
