#pragma once

#include <QByteArray>
#include <QStringList>

// Takes apart what `ssh -v` says while it connects: how far it is, and what it
// would have said without the -v.
class SshTalk {
public:
    // The phases that begin in these bytes: "connect", "verify", "login",
    // "login:<method>" and "ready". The rest of what is said is added to text.
    QStringList take(const QByteArray &bytes, QByteArray *text);
    // The start of a line whose end is not here yet.
    bool holds() const { return !m_line.isEmpty(); }
    // Lets go of it, unless it is ssh talking about itself.
    QByteArray flush();
    // Whether ssh turned back because the server's key isn't the known one.
    bool keyChanged() const { return m_keyChanged; }

private:
    QByteArray m_line;
    bool m_keyChanged = false;
};
