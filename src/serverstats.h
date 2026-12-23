#pragma once

#include <QFileSystemWatcher>
#include <QObject>
#include <QProcess>
#include <QSet>
#include <QTimer>
#include <QVariantMap>

// How busy one server is, every second: `molo stats` runs there over the
// connection a terminal or the files have open, and never logs in by itself.
class ServerStats : public QObject {
    Q_OBJECT
    // Set once, before the host.
    Q_PROPERTY(QString program MEMBER m_program)
    // Whose; empty for nobody's.
    Q_PROPERTY(QString host READ host WRITE setHost NOTIFY hostChanged)
    // model, cores, load; cpu from 0 to 1, or -1 when it isn't known yet;
    // memoryUsed, memoryTotal, swapUsed and swapTotal in bytes; disks, each
    // with its place, used, total and share. Empty until the first ones come.
    Q_PROPERTY(QVariantMap values READ values NOTIFY changed)
    // Nothing has come for a while, so the values are old.
    Q_PROPERTY(bool stale READ stale NOTIFY changed)
    // The server can't tell: it isn't Linux, or runs no commands.
    Q_PROPERTY(bool unsupported READ unsupported NOTIFY changed)

public:
    explicit ServerStats(QObject *parent = nullptr);
    ~ServerStats() override;
    static void registerType();

    // What runs on the server. It ends with the connection.
    static QString script();
    // For a server that has no /proc.
    static constexpr int cannotTell = 3;

    QString host() const { return m_host; }
    void setHost(const QString &host);
    QVariantMap values() const { return m_values; }
    bool stale() const { return m_stale; }
    bool unsupported() const { return m_unsupported.contains(m_host); }

    // Reads what the script prints, in pieces of any size.
    void take(const QByteArray &bytes);

signals:
    void hostChanged();
    void changed();

private:
    void start();
    void stop();
    void ended(int code, bool crashed);
    void read(const QByteArray &line);
    void readDisk(const QString &line);

    QString m_program;
    QString m_host;
    QProcess *m_process = nullptr;
    // Something changed among the connections while one was being tried.
    bool m_again = false;
    QFileSystemWatcher m_connections;
    QTimer m_retry;
    QTimer m_silence;
    QSet<QString> m_unsupported;

    QByteArray m_line;
    // Before the first round comes what doesn't change.
    bool m_started = false;
    bool m_inRound = false;
    qint64 m_busy = -1;
    qint64 m_all = -1;
    QVariantMap m_next;
    QVariantMap m_memory;
    QVariantList m_disks;
    QSet<QString> m_devices;
    QVariantMap m_values;
    bool m_stale = false;
};
