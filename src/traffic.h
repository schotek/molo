#pragma once

#include <QObject>
#include <QProcess>
#include <QTimer>
#include <QVariantList>

// How much goes over one ssh connection, every second: `molo traffic` reads what
// the kernel counts of it. That is on this computer; the server isn't asked.
class Traffic : public QObject {
    Q_OBJECT
    // Set once, before the rest.
    Q_PROPERTY(QString program MEMBER m_program)
    // "host", for the connection its terminals and files share, or "tunnel".
    Q_PROPERTY(QString kind MEMBER m_kind)
    // Whose, by id; empty for nobody's. What was measured last stays until there
    // is something of a new connection.
    Q_PROPERTY(QString of READ of WRITE setOf NOTIFY ofChanged)
    // The last minute, oldest first: at in milliseconds, down and up in bytes a second.
    Q_PROPERTY(QVariantList samples READ samples NOTIFY changed)
    // Whether down and up say how it is now.
    Q_PROPERTY(bool known READ known NOTIFY changed)
    Q_PROPERTY(double down READ down NOTIFY changed)
    Q_PROPERTY(double up READ up NOTIFY changed)
    // Bytes since the connection was made; below 0 before anything is known.
    Q_PROPERTY(double received READ received NOTIFY changed)
    Q_PROPERTY(double sent READ sent NOTIFY changed)
    // The way leads through another server, so there is no connection to look at.
    Q_PROPERTY(bool unavailable READ unavailable NOTIFY changed)

public:
    explicit Traffic(QObject *parent = nullptr);
    ~Traffic() override;
    static void registerType();

    // `molo traffic host|tunnel <id>`: a line a second, "<ms> <connection>
    // <received> <sent>", or "-" while there is no connection.
    static int run(const QString &kind, const QString &id);
    static constexpr int cannotTell = 3;
    // Milliseconds that samples go back.
    static constexpr qint64 span = 60000;

    struct Counters {
        // Empty when the process has no such connection.
        QByteArray connection;
        qint64 received = 0;
        qint64 sent = 0;
    };
    // Finds the process's connection in what `ss -tinpHO` prints.
    static Counters find(const QByteArray &sockets, qint64 process);

    QString of() const { return m_of; }
    void setOf(const QString &of);
    QVariantList samples() const { return m_samples; }
    bool known() const { return m_known; }
    double down() const { return m_down; }
    double up() const { return m_up; }
    double received() const { return double(m_received); }
    double sent() const { return double(m_sent); }
    bool unavailable() const { return m_unavailable; }

    // Reads what `molo traffic` prints, in pieces of any size.
    void take(const QByteArray &bytes);

signals:
    void ofChanged();
    void changed();

private:
    void start();
    void stop();
    void read(const QByteArray &line);
    void forgetSpeed();

    QString m_program;
    QString m_kind;
    QString m_of;
    // The one the numbers are of.
    QString m_measured;
    QProcess *m_process = nullptr;
    QTimer m_retry;
    QTimer m_silence;
    QByteArray m_line;
    QByteArray m_connection;
    qint64 m_at = 0;
    qint64 m_received = -1;
    qint64 m_sent = -1;
    double m_down = 0;
    double m_up = 0;
    bool m_known = false;
    bool m_unavailable = false;
    QVariantList m_samples;
};
