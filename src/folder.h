#pragma once

#include <QObject>
#include <QProcess>
#include <QThread>
#include <QVariantList>
#include <atomic>
#include <functional>
#include <memory>

#include "files.h"

// A thread with its Files, which it opens when there is something to do.
class FileThread {
public:
    using Open = std::function<std::unique_ptr<Files>(const std::atomic<bool> *abort, const std::atomic<bool> *cancel, QString *error)>;
    using Work = std::function<bool(Files &)>;
    using Done = std::function<void(const QString &error)>;

    FileThread();
    ~FileThread();
    // Runs the work on the thread, and done on the owner's, unless the owner is
    // gone by then.
    void post(QObject *owner, const Open &open, const Work &work, const Done &done);

    // Lets a transfer stop and tidy up after itself.
    std::atomic<bool> cancel = false;

private:
    QThread m_thread;
    // Lives on the thread; what is posted to it runs there.
    QObject *m_worker;
    std::unique_ptr<Files> m_files;
    std::atomic<bool> m_abort = false;
};

// One panel of the file manager: the folder that is open, and what can be done
// in it.
class Folder : public QObject {
    Q_OBJECT
    Q_PROPERTY(QString path READ path NOTIFY changed)
    // name, folder, link, size, modified, usable, up. Folders first, after a
    // ".." that leads up. A name that isn't valid text can be seen but not
    // worked with, except by deleting the folder it is in.
    Q_PROPERTY(QVariantList entries READ entries NOTIFY entriesChanged)
    Q_PROPERTY(bool busy READ busy NOTIFY busyChanged)
    Q_PROPERTY(QString error READ error NOTIFY changed)
    // How far a connection is, as SshTalk has it.
    Q_PROPERTY(QString phase READ phase NOTIFY phaseChanged)

public:
    using QObject::QObject;
    ~Folder() override;
    // Omarchy's file manager, whose preview Space opens there.
    static inline QString viewer = "folio";

    QString path() const { return QString::fromUtf8(m_path); }
    QVariantList entries() const { return m_shown; }
    bool busy() const { return m_busy > 0; }
    QString error() const { return m_error; }
    QString phase() const { return m_phase; }

    Q_INVOKABLE void start();
    // A path as typed: absolute, or from the open folder; ~ is home.
    Q_INVOKABLE void open(const QString &path);
    Q_INVOKABLE void enter(const QString &name);
    Q_INVOKABLE void up();
    Q_INVOKABLE void refresh();
    // Something arrived in a folder: reads it again if it is the open one.
    Q_INVOKABLE void touched(const QString &path);
    Q_INVOKABLE void makeFolder(const QString &name);
    Q_INVOKABLE void rename(const QString &from, const QString &to);
    Q_INVOKABLE void remove(const QStringList &names);
    // Shows a file in the preview of the desktop's file manager.
    Q_INVOKABLE virtual void view(const QString &name) = 0;
    // Those of the names that are taken here.
    Q_INVOKABLE QStringList taken(const QStringList &names) const;

signals:
    void changed();
    void entriesChanged();
    void busyChanged();
    void phaseChanged();
    // A folder was read; select is what to stand on, if anything.
    void opened(const QString &select);

protected:
    // Called on the owner's thread; what it returns runs on the other.
    virtual FileThread::Open opener() const = 0;
    virtual QByteArray first() const { return "."; }
    const Files::Entry *find(const QString &name) const;
    const QByteArray &rawPath() const { return m_path; }
    void setPhase(const QString &phase);
    void setError(const QString &error);
    // Whether there is a preview to show things in; says so if there isn't.
    bool canView();
    // Opens the preview of a file on this computer, in place of the last one.
    void show(const QString &file);

private:
    void read(const std::function<bool(Files &, QByteArray *path)> &where, const QString &select);
    // Changes something in the open folder, and reads it again.
    void change(const FileThread::Work &work, const QString &select);
    void setBusy(int by);

    QByteArray m_path;
    QList<Files::Entry> m_entries;
    QVariantList m_shown;
    int m_busy = 0;
    // Something arrived in this folder while it was busy.
    QByteArray m_stale;
    QString m_error;
    QString m_phase;
    std::unique_ptr<QProcess> m_view;
    FileThread m_thread;
};
