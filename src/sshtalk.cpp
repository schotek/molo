#include "sshtalk.h"

#include <utility>

namespace {

// What -v adds without marking it as such.
bool chatter(const QByteArray &line) {
    for (const char *start : {"debug1: ", "OpenSSH_", "Authenticated to ", "Transferred: sent ", "Bytes per second: sent "})
        if (line.startsWith(start))
            return true;
    return false;
}

QString phase(const QByteArray &line) {
    static const QByteArray method = "debug1: Next authentication method: ";
    if (line.startsWith("debug1: Connecting to "))
        return "connect";
    if (line.startsWith("debug1: Connection established"))
        return "verify";
    if (line.startsWith("debug1: SSH2_MSG_SERVICE_ACCEPT received"))
        return "login";
    if (line.startsWith(method))
        return "login:" + QString::fromLatin1(line.mid(method.size()).trimmed());
    // The second is a session on a connection that is there already.
    if (line.startsWith("debug1: Entering interactive session") || line.startsWith("debug1: mux_client_request_session: master session id"))
        return "ready";
    return {};
}

} // namespace

QStringList SshTalk::take(const QByteArray &bytes, QByteArray *text) {
    QStringList phases;
    m_line += bytes;
    qsizetype from = 0;
    for (qsizetype end; (end = m_line.indexOf('\n', from)) >= 0; from = end + 1) {
        const QByteArray line = m_line.mid(from, end + 1 - from);
        if (const QString begins = phase(line); !begins.isEmpty())
            phases << begins;
        else if (!chatter(line)) {
            *text += line;
            m_keyChanged |= line.startsWith("Host key for ") && line.contains(" has changed and you have requested strict checking");
        }
    }
    m_line.remove(0, from);
    return phases;
}

QByteArray SshTalk::flush() {
    if (chatter(m_line))
        return {};
    return std::exchange(m_line, {});
}
