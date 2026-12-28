#!/bin/bash
# A throwaway OpenSSH server for the spike and the tests: Windows' own sshd.exe,
# run as this user on 127.0.0.1:2222 with keys of its own. No admin rights needed;
# only public-key logins of this user work. Usage: tools/test-sshd.sh <dir>
set -euo pipefail
dir="$(cd "${1:?a directory for keys and config}" && pwd -W 2>/dev/null || pwd)"
openssh=/c/Windows/System32/OpenSSH
keygen="$openssh/ssh-keygen.exe"
rm -f "$dir"/host_* "$dir"/client_*
"$keygen" -q -t ed25519 -N "" -f "$dir/host_ed25519"
"$keygen" -q -t rsa -b 3072 -N "" -f "$dir/host_rsa"
"$keygen" -q -t ed25519 -N "" -f "$dir/client_ed25519"
"$keygen" -q -t rsa -b 3072 -N "" -m PEM -f "$dir/client_rsa_pem"
cat "$dir/client_ed25519.pub" "$dir/client_rsa_pem.pub" > "$dir/authorized_keys"
cat > "$dir/sshd_config" <<EOF
Port 2222
ListenAddress 127.0.0.1
HostKey $dir/host_ed25519
HostKey $dir/host_rsa
AuthorizedKeysFile $dir/authorized_keys
PidFile $dir/sshd.pid
PasswordAuthentication no
PubkeyAuthentication yes
StrictModes no
AllowTcpForwarding yes
Subsystem sftp C:/Windows/System32/OpenSSH/sftp-server.exe
EOF
exec "$openssh/sshd.exe" -D -e -f "$dir/sshd_config"
