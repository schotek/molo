#pragma once

#include <QElapsedTimer>
#include <QHash>
#include <QObject>
#include <QSet>
#include <QTimer>
#include <QVariantMap>

#include "store.h"

class Backend;
class QProcess;
class QTcpSocket;

// Whether the hosts answer. It opens a connection to where ssh would and closes
// it again: nothing is sent and nobody logs in. Only while the window is in use.
class Availability : public QObject {
    Q_OBJECT
    Q_PROPERTY(bool active READ active WRITE setActive NOTIFY activeChanged)
    // Host id to "up", "down", or "unknown" when it can't be told: ssh goes
    // there through another server. Nothing until the first answer.
    Q_PROPERTY(QVariantMap states READ states NOTIFY changed)

public:
    // Tests pass a stand-in for ssh.
    explicit Availability(const Backend *backend, const QString &ssh = "ssh", QObject *parent = nullptr);
    ~Availability() override;

    bool active() const { return m_active; }
    void setActive(bool active);
    QVariantMap states() const { return m_states; }
    // Forgets them, for when they aren't shown any more.
    Q_INVOKABLE void forget();

    // Often enough to be of use. Servers note connections that never log in,
    // and hold back those who make too many.
    static constexpr int every = 60000;
    static constexpr int patience = 5000;

signals:
    void activeChanged();
    void changed();

private:
    struct Place {
        QString address;
        int port = 0;
        // Another server is on the way.
        bool behind = false;
    };
    static QString key(const Host &host);
    void checkAll();
    // Those that are new or lead elsewhere now.
    void checkChanged();
    void check(const Host &host);
    void findNext();
    void knock(const QString &key);
    void answer(const QString &key, const QString &state);
    void stop();

    const Backend *m_backend;
    QString m_ssh;
    bool m_active = false;
    QVariantMap m_states;
    QTimer m_ticks;
    QElapsedTimer m_last;
    // Hosts by where they lead, so each place is asked once.
    QHash<QString, QString> m_keys;
    QHash<QString, Place> m_places;
    QList<Host> m_toFind;
    QSet<QProcess *> m_finding;
    QHash<QString, QTcpSocket *> m_knocking;
};
