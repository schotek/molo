#pragma once

#include <QByteArray>
#include <QCoreApplication>
#include <QHash>
#include <QList>
#include <QProcess>
#include <atomic>
#include <functional>
#include <memory>

#include "files.h"
#include "sshtalk.h"

// An SFTP session (protocol version 3, the one OpenSSH speaks) with a program
// that carries it, such as `molo sftp <id>`. Every call blocks, so it belongs
// on a thread of its own. Remote paths are bytes: a server's file names need
// not be UTF-8.
class Sftp : public Files {
    Q_DECLARE_TR_FUNCTIONS(Sftp)

public:
    // How far a transfer is. Files counts the finished ones, and current is the
    // one under way, by its path inside the folder.
    struct Tally {
        qint64 done = 0;
        qint64 total = 0;
        int files = 0;
        int filesTotal = 0;
        QString current;
    };
    using Progress = std::function<void(const Tally &)>;

    // abort ends whatever goes on at once, for when the window closes.
    // cancel lets a transfer stop and tidy up after itself.
    // phase hears how far a connection is, on this thread.
    using Phase = std::function<void(const QString &phase)>;
    Sftp(const std::atomic<bool> *abort, const std::atomic<bool> *cancel, const Phase &phase = {})
        : m_abort(abort), m_cancel(cancel), m_phase(phase) {}
    ~Sftp() override;

    bool open(const QString &program, const QStringList &arguments);
    bool isOpen() const override { return m_process && m_process->state() == QProcess::Running; }

    bool cancelled() const { return *m_cancel; }

    bool realPath(const QByteArray &path, QByteArray *real) override;
    bool list(const QByteArray &path, QList<Entry> *entries) override;
    // About a link itself, not about where it leads.
    bool exists(const QByteArray &path, bool *exists, Entry *entry = nullptr);
    bool makeDirectory(const QByteArray &path) override;
    bool rename(const QByteArray &from, const QByteArray &to) override;
    bool remove(const QByteArray &path, bool directory) override;
    // A piece of a file; more says whether there is something after it.
    bool read(const QByteArray &path, quint64 from, qsizetype limit, QByteArray *bytes, bool *more);
    // A file or a directory with all that is in it. Without replace, a target
    // that exists is an error; with it, files are overwritten and directories
    // merged. Links inside a directory, and names a computer can't have, are
    // left out and counted in skipped.
    bool download(const QByteArray &remote, bool directory, const QString &local, bool replace, int *skipped, const Progress &progress);
    bool upload(const QString &local, const QByteArray &remote, bool replace, int *skipped, const Progress &progress);

    static QByteArray join(const QByteArray &directory, const QByteArray &name);
    // Whether the name is one, and not a way out of its directory.
    static bool plainName(const QByteArray &name);

private:
    struct Reply {
        quint8 type = 0;
        QByteArray body;
    };
    struct Inside {
        QByteArray path;
        Entry entry;
    };

    quint32 send(quint8 type, const QByteArray &payload);
    bool receive(quint32 id, Reply *reply);
    bool more();
    void listen();
    bool status(quint32 id);
    bool failed(const Reply &reply);
    bool simple(quint8 type, const QByteArray &payload) { return status(send(type, payload)); }
    bool openHandle(quint8 type, const QByteArray &payload, QByteArray *handle);
    bool walk(const QByteArray &top, const QByteArray &below, QList<Inside> *found, int depth);
    bool downloadFile(const QByteArray &remote, const QString &local, bool replace, const std::function<void(qint64)> &added);
    bool uploadFile(const QString &local, const QByteArray &remote, bool replace, const std::function<void(qint64)> &added);

    const std::atomic<bool> *m_abort;
    const std::atomic<bool> *m_cancel;
    Phase m_phase;
    SshTalk m_talk;
    std::unique_ptr<QProcess> m_process;
    QByteArray m_buffer;
    QByteArray m_said;
    QHash<quint32, Reply> m_replies;
    quint32 m_nextId = 1;
};
