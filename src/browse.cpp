#include "browse.h"

#include <QFile>
#include <QHostAddress>
#include <QProcess>
#include <QSslSocket>
#include <cstdio>

#include "ssh.h"

namespace {

// Where to reach the port from here; a wildcard isn't an address to go to.
QString reach(const QString &address) {
    const QHostAddress at(address);
    if (address.isEmpty() || address == "*" || at.isLoopback() || at == QHostAddress(QHostAddress::AnyIPv4) || at == QHostAddress(QHostAddress::AnyIPv6))
        return "localhost";
    return address;
}

bool find(const QString &id, Tunnel *tunnel) {
    Store store;
    QString error;
    if (!Store::load(Store::defaultDirectory(), &store, &error)) {
        fprintf(stderr, "molo: %s\n", qPrintable(error));
        return false;
    }
    for (const Tunnel &one : std::as_const(store.tunnels)) {
        if (one.id == id) {
            *tunnel = one;
            return true;
        }
    }
    fprintf(stderr, "molo: no tunnel with the id %s\n", qPrintable(id));
    return false;
}

} // namespace

QString Browse::url(const Tunnel &tunnel, bool secure) {
    QString host = reach(tunnel.bindAddress);
    if (host.contains(':'))
        host = '[' + host + ']';
    return (secure ? "https://" : "http://") + host + ':' + QString::number(tunnel.bindPort);
}

bool Browse::isSecure(const Tunnel &tunnel) {
    QSslSocket socket;
    // Only whether it speaks TLS matters here; the browser judges the certificate.
    socket.setPeerVerifyMode(QSslSocket::VerifyNone);
    socket.connectToHostEncrypted(reach(tunnel.bindAddress), quint16(tunnel.bindPort));
    if (socket.waitForEncrypted(5000))
        return true;
    return socket.error() == QAbstractSocket::SocketTimeoutError && tunnel.targetPort % 1000 == 443;
}

int Browse::opened(const QString &tunnelId, const QString &program) {
    if (QProcess::execute("systemd-notify", {"--ready"}) != 0)
        return 1;
    QFile up(Ssh::tunnelFile(tunnelId, "up"));
    const bool first = !up.exists();
    if (!up.open(QIODevice::WriteOnly))
        return 1;
    Tunnel tunnel;
    if (!first || !find(tunnelId, &tunnel) || tunnel.remote || !tunnel.browser)
        return 0;
    // ssh waits for this to end before it carries anything, so the rest goes on
    // without it.
    QProcess later;
    later.setProgram(program);
    later.setArguments({"tunnel", "browse", tunnelId});
    later.setStandardOutputFile(QProcess::nullDevice());
    later.setStandardErrorFile(QProcess::nullDevice());
    later.startDetached();
    return 0;
}

int Browse::browse(const QString &tunnelId) {
    Tunnel tunnel;
    if (!find(tunnelId, &tunnel))
        return 1;
    const QString address = url(tunnel, isSecure(tunnel));
    // What is ssh's and the service's is none of the browser's business.
    for (const char *name : {"SSH_ASKPASS", "SSH_ASKPASS_REQUIRE", "MOLO_ASKPASS_IDENTITY", "NOTIFY_SOCKET", "INVOCATION_ID", "JOURNAL_STREAM"})
        qunsetenv(name);
    // In a scope of its own: a browser started here would otherwise belong to
    // the tunnel, and end with it.
    const QString opener = qEnvironmentVariable("MOLO_BROWSER", "xdg-open");
    return QProcess::startDetached("systemd-run", {"--user", "--scope", "--quiet", "--collect", "--", opener, address}) ? 0 : 1;
}
