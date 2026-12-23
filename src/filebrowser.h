#pragma once

#include <QElapsedTimer>
#include <QTemporaryDir>
#include <QTimer>
#include <QUrl>
#include <functional>

#include "folder.h"
#include "keyedmodel.h"
#include "sftp.h"

// The files of one host, and the transfers there and back. Browsing and
// transfers each have their own session, so one never waits for the other; ssh
// carries both over the connection the host's terminals share.
class FileBrowser : public Folder {
    Q_OBJECT
    // Set once, before start().
    Q_PROPERTY(QString program MEMBER m_program)
    Q_PROPERTY(QString host MEMBER m_host)
    // id, name, up, where, state ("waiting", "running", "done", "failed" or
    // "stopped"), error, done, total, files, filesTotal, current, speed in
    // bytes a second (the average once it is over), elapsed in ms, and left in
    // seconds, -1 when that can't be told.
    Q_PROPERTY(QAbstractItemModel *transfers READ transfers CONSTANT)
    Q_PROPERTY(bool transferring READ transferring NOTIFY transferringChanged)
    // The row of the one that runs, or -1.
    Q_PROPERTY(int runningRow READ runningRow NOTIFY runningRowChanged)

public:
    explicit FileBrowser(QObject *parent = nullptr);
    static void registerType();
    // How long, in ms, one that went well is still shown.
    static inline int doneStays = 10000;

    QAbstractItemModel *transfers() { return &m_transferModel; }
    bool transferring() const;
    int runningRow() const { return m_runningRow; }

    Q_INVOKABLE QStringList namesOf(const QList<QUrl> &files) const;
    // Into the open folder.
    Q_INVOKABLE void upload(const QList<QUrl> &files, bool replace);
    Q_INVOKABLE void download(const QStringList &names, const QString &folder, bool replace);
    // Fetches a copy first, which lasts until the next one or until the files
    // are closed. It is a transfer too, but one that goes before the others
    // and is only shown when it takes a while.
    void view(const QString &name) override;
    // Stops one that waits or runs, and puts away one that is over.
    Q_INVOKABLE void dismiss(int transfer);

signals:
    void transferringChanged();
    void runningRowChanged();
    // A download into this folder is over, one way or another.
    void downloaded(const QString &folder);

protected:
    FileThread::Open opener() const override;

private:
    struct Transfer {
        int id = 0;
        QString name;
        bool up = false;
        QString where;
        QString state = "waiting";
        Sftp::Tally status;
        double speed = 0;
        qint64 elapsed = 0;
        QString error;
        // Where a copy to look at goes; none for the others.
        std::shared_ptr<QTemporaryDir> view;
        std::function<bool(Sftp &, int *skipped, const Sftp::Progress &)> work;
    };

    void next();
    Transfer *transfer(int id);
    void showTransfers();
    // Works out how fast the running one goes.
    void measure();

    QString m_program;
    QString m_host;
    std::shared_ptr<QTemporaryDir> m_viewed;
    QList<Transfer> m_transfers;
    KeyedModel m_transferModel;
    int m_nextTransfer = 1;
    bool m_wasTransferring = false;
    int m_runningRow = -1;
    // Only ticks during a transfer, so a stall shows as well.
    QTimer m_ticks;
    QElapsedTimer m_clock;
    // When, in ms, and how much was done by then: the last few seconds.
    QList<QPair<qint64, qint64>> m_samples;
    FileThread m_moving;
};
