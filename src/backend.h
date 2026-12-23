#pragma once

#include <QFileSystemWatcher>
#include <QObject>
#include <QTimer>
#include <QVariantList>
#include <functional>

#include "backup.h"
#include "secrets.h"
#include "store.h"

class QThread;

// The host list the window shows and edits, and what it runs to connect.
class Backend : public QObject {
    Q_OBJECT
    Q_PROPERTY(QVariantList hosts READ hosts NOTIFY hostsChanged)
    Q_PROPERTY(int hostCount READ hostCount NOTIFY hostsChanged)
    Q_PROPERTY(QString filter READ filter WRITE setFilter NOTIFY hostsChanged)
    // Why the hosts can't be read; empty when they can.
    Q_PROPERTY(QString error READ error NOTIFY hostsChanged)
    // The folders hosts are in, by name, whatever the filter.
    Q_PROPERTY(QStringList folders READ folders NOTIFY hostsChanged)
    // Host id to name, for all of them whatever the filter.
    Q_PROPERTY(QVariantMap names READ names NOTIFY hostsChanged)
    // All hosts by name, as id and name, to pick one from.
    Q_PROPERTY(QVariantList choices READ choices NOTIFY hostsChanged)
    Q_PROPERTY(bool busy READ busy NOTIFY busyChanged)
    Q_PROPERTY(QString program READ program CONSTANT)

public:
    // Tests pass a temp directory and a stand-in for the molo binary.
    explicit Backend(const QString &directory = {}, const QString &program = {},
                     const Keyring &keyring = Keyring::desktop(), QObject *parent = nullptr);
    ~Backend() override;

    QVariantList hosts() const;
    const Store &store() const { return m_store; }
    QString directory() const { return m_directory; }
    // Whether the text has every word of the filter.
    bool matches(const QString &text) const;
    int hostCount() const { return int(m_store.hosts.size()); }
    QString filter() const { return m_filter; }
    void setFilter(const QString &filter);
    QString error() const { return m_error; }
    QStringList folders() const { return m_folders; }
    QVariantMap names() const;
    QVariantList choices() const;
    bool busy() const { return m_worker != nullptr; }
    QString program() const { return m_program; }

    // What the host dialog starts from: id, label, address, port, username,
    // hasPassword, how many other hosts share its password (sharedWith), and
    // how many tunnels go with it. Defaults for an id there is no host for.
    Q_INVOKABLE QVariantMap host(const QString &id) const;
    // Adds the host, or changes the one with its id. An empty password leaves
    // the stored one alone. Changing a password other hosts share changes it
    // for them only when asked to; otherwise this host gets its own.
    // Answers with hostSaved or failed.
    Q_INVOKABLE void saveHost(const QVariantMap &fields, const QString &password, bool everywhere);
    // Removes the host with its tunnels, and its password unless another host
    // uses it. Answers with hostRemoved or failed.
    Q_INVOKABLE void removeHost(const QString &id);

    // Sorts the host into a folder, new or not, or out of any when it is empty.
    // Answers with failed when it can't.
    Q_INVOKABLE void moveHost(const QString &id, const QString &folder);
    // The same for all hosts in a folder, which renames it, joins it with
    // another, or does away with it. The hosts stay either way.
    Q_INVOKABLE void renameFolder(const QString &from, const QString &to);

    // Types the host's stored password where the terminal's cursor is, without
    // Enter. It goes straight there, not through the window or the clipboard.
    // Answers with failed when it can't.
    Q_INVOKABLE void typePassword(const QString &id, QObject *terminal);

    // The same for tunnels: id, label, host, remote, bindAddress, bindPort,
    // targetAddress, targetPort. Saving one settles which way it goes.
    Q_INVOKABLE QVariantMap tunnel(const QString &id) const;
    Q_INVOKABLE void saveTunnel(const QVariantMap &fields);
    Q_INVOKABLE void removeTunnel(const QString &id);

    // Writes everything to one file, encrypted unless the password is empty.
    // Answers with exported or failed.
    Q_INVOKABLE void exportTo(const QString &path, const QString &password);
    // Reads such a file and holds on to it. Answers with exportOpened, with
    // exportLocked when it takes a password, or with failed.
    Q_INVOKABLE void openExport(const QString &path, const QString &password);
    // Takes in the file that is open. Answers with imported or failed.
    Q_INVOKABLE void importOpened(bool replace);
    Q_INVOKABLE void forgetOpened() { m_opened = {}; }

signals:
    void hostsChanged();
    void busyChanged();
    void hostSaved(const QString &id);
    void hostRemoved();
    void tunnelSaved(const QString &id);
    void tunnelRemoved();
    void exported(const QString &path);
    // hosts, tunnels and passwords: how many. known: how many of the hosts and
    // tunnels are here already.
    void exportOpened(const QVariantMap &found);
    // Wrong when a password was given.
    void exportLocked(bool wrong);
    // added, replaced, kept, skipped: how many hosts and tunnels. tunnels: the
    // ids of the replaced ones.
    void imported(const QVariantMap &outcome);
    void failed(const QString &message);

private:
    void reload();
    void sortInto(const QString &folder, std::function<bool(const Host &)> which);
    // Runs the work, which returns what went wrong, off the GUI thread: the
    // keyring may stop to ask for its own password.
    void run(std::function<QString()> work, std::function<void()> done);

    QString m_directory;
    QString m_program;
    Keyring m_keyring;
    QThread *m_worker = nullptr;
    QThread *m_lookup = nullptr;
    Store m_store;
    QStringList m_folders;
    QString m_filter;
    QString m_error;
    Backup m_opened;
    QFileSystemWatcher m_watcher;
    QTimer m_debounce;
};
