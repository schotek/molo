#pragma once

#include <QByteArray>
#include <QList>
#include <QObject>
#include <QVariantMap>
#include <atomic>
#include <functional>

class Backend;
class QThread;

// For a server that shows another key than the one it is known by: finds out
// which one it shows, and takes it on once the user has seen it and agreed.
class HostKeys : public QObject {
    Q_OBJECT
    Q_PROPERTY(bool busy READ busy NOTIFY busyChanged)

public:
    struct Key {
        // As in known_hosts, such as "[10.0.0.1]:2222".
        QByteArray name, type, blob;
        QString fingerprint() const;
        bool operator==(const Key &other) const { return type == other.type && blob == other.blob; }
    };

    // Tests pass a stand-in for ssh.
    explicit HostKeys(const Backend *backend, const QString &ssh = "ssh", QObject *parent = nullptr);
    ~HostKeys() override;

    bool busy() const { return m_worker != nullptr; }

    // Asks the server, without logging in. Answers with found, unchanged when
    // the key is known after all, or failed.
    Q_INVOKABLE void look(const QString &host);
    // Takes on the key that was found, and that one only: whatever the server
    // shows by now. Answers with trusted or failed.
    Q_INVOKABLE void trust();
    Q_INVOKABLE void forget() { m_host.clear(); }

signals:
    void busyChanged();
    // host, name, type and fingerprint; known: the type and fingerprint of each
    // key it was known by; file: where the server keeps this one.
    void found(const QVariantMap &key);
    void unchanged(const QString &host);
    void trusted(const QString &host);
    void failed(const QString &message);

private:
    struct Answer {
        QString error;
        Key shown;
        QList<Key> known;
    };
    void run(std::function<Answer()> work, std::function<void(const Answer &)> done);

    const Backend *m_backend;
    QString m_ssh;
    QThread *m_worker = nullptr;
    std::atomic<bool> m_abort = false;
    // What the user was shown.
    QString m_host;
    Key m_shown;
};
