#include "filebrowser.h"

#include <QDir>
#include <QElapsedTimer>
#include <QFileInfo>
#include <QtQml>
#include <algorithm>

#include "sftp.h"

void FileBrowser::registerType() { qmlRegisterType<FileBrowser>("molo", 1, 0, "FileBrowser"); }

FileBrowser::FileBrowser(QObject *parent) : Folder(parent) {
    m_ticks.setInterval(500);
    connect(&m_ticks, &QTimer::timeout, this, &FileBrowser::measure);
}

void FileBrowser::measure() {
    for (Transfer &t : m_transfers) {
        if (t.state != "running")
            continue;
        t.elapsed = m_clock.elapsed();
        m_samples << qMakePair(t.elapsed, t.status.done);
        // The speed of the last five seconds: steady, but not a memory.
        while (m_samples.size() > 2 && t.elapsed - m_samples[1].first >= 5000)
            m_samples.removeFirst();
        const qint64 time = t.elapsed - m_samples.first().first;
        t.speed = time > 0 ? double(t.status.done - m_samples.first().second) * 1000 / double(time) : 0;
    }
    showTransfers();
}

FileThread::Open FileBrowser::opener() const {
    return [program = m_program, arguments = QStringList{"sftp", m_host, "--progress"},
            self = const_cast<FileBrowser *>(this)](const std::atomic<bool> *abort, const std::atomic<bool> *cancel, QString *error) {
        // The threads end before the browser does.
        auto sftp = std::make_unique<Sftp>(abort, cancel, [self](const QString &phase) {
            QMetaObject::invokeMethod(self, [self, phase] { self->setPhase(phase); }, Qt::QueuedConnection);
        });
        QMetaObject::invokeMethod(self, [self] { self->setPhase({}); }, Qt::QueuedConnection);
        if (!sftp->open(program, arguments))
            *error = sftp->error;
        return sftp;
    };
}

QStringList FileBrowser::namesOf(const QList<QUrl> &files) const {
    QStringList names;
    for (const QUrl &url : files)
        names << QFileInfo(QDir::cleanPath(url.toLocalFile())).fileName();
    return names;
}

void FileBrowser::upload(const QList<QUrl> &files, bool replace) {
    if (rawPath().isEmpty())
        return;
    for (const QUrl &url : files) {
        const QString local = QDir::cleanPath(url.toLocalFile());
        const QString name = QFileInfo(local).fileName();
        if (!url.isLocalFile() || name.isEmpty())
            continue;
        Transfer transfer;
        transfer.id = m_nextTransfer++;
        transfer.name = name;
        transfer.up = true;
        transfer.where = path();
        const QByteArray remote = Sftp::join(rawPath(), name.toUtf8());
        transfer.work = [=](Sftp &sftp, int *skipped, const Sftp::Progress &progress) {
            return sftp.upload(local, remote, replace, skipped, progress);
        };
        m_transfers << transfer;
    }
    showTransfers();
    next();
}

void FileBrowser::download(const QStringList &names, const QString &folder, bool replace) {
    if (folder.isEmpty())
        return;
    for (const QString &name : names) {
        const Files::Entry *entry = find(name);
        if (!entry)
            continue;
        Transfer transfer;
        transfer.id = m_nextTransfer++;
        transfer.name = name;
        transfer.where = folder;
        const QByteArray remote = Sftp::join(rawPath(), entry->name);
        const QString local = QDir(folder).filePath(name);
        transfer.work = [=, tree = entry->directory || entry->leadsToDirectory](Sftp &sftp, int *skipped, const Sftp::Progress &progress) {
            return sftp.download(remote, tree, local, replace, skipped, progress);
        };
        m_transfers << transfer;
    }
    showTransfers();
    next();
}

void FileBrowser::view(const QString &name) {
    const Files::Entry *entry = find(name);
    if (!entry || entry->directory || entry->leadsToDirectory || !canView())
        return;
    // Only the last one asked for is worth waiting for.
    QList<int> before;
    for (const Transfer &t : std::as_const(m_transfers))
        if (t.view && (t.state == "waiting" || t.state == "running"))
            before << t.id;
    for (int id : before)
        dismiss(id);

    Transfer transfer;
    transfer.id = m_nextTransfer++;
    transfer.name = name;
    // Readable by nobody else, and gone with the last one who knows of it.
    transfer.view = std::make_shared<QTemporaryDir>(QDir::temp().filePath("molo-view-XXXXXX"));
    if (!transfer.view->isValid()) {
        setError(transfer.view->errorString());
        return;
    }
    const QByteArray remote = Sftp::join(rawPath(), entry->name);
    const QString local = transfer.view->filePath(name);
    transfer.work = [=](Sftp &sftp, int *skipped, const Sftp::Progress &progress) {
        // Changes to a copy would be lost, so it takes none.
        return sftp.download(remote, false, local, false, skipped, progress) && QFile::setPermissions(local, QFile::ReadOwner);
    };
    const auto first = std::find_if(m_transfers.begin(), m_transfers.end(), [](const Transfer &t) { return t.state == "waiting"; });
    m_transfers.insert(first, transfer);
    showTransfers();
    next();
}

FileBrowser::Transfer *FileBrowser::transfer(int id) {
    for (Transfer &transfer : m_transfers)
        if (transfer.id == id)
            return &transfer;
    return nullptr;
}

bool FileBrowser::transferring() const {
    return std::any_of(m_transfers.begin(), m_transfers.end(),
                       [](const Transfer &t) { return !t.view && (t.state == "running" || t.state == "waiting"); });
}

void FileBrowser::showTransfers() {
    QList<QVariantMap> rows;
    int running = -1;
    for (const Transfer &t : std::as_const(m_transfers)) {
        // A small file is there before one could read about it.
        if (t.view && t.state == "running" && m_clock.elapsed() < 400)
            continue;
        if (t.state == "running")
            running = int(rows.size());
        const qint64 rest = t.status.total - t.status.done;
        rows << QVariantMap{{"id", t.id}, {"name", t.name}, {"up", t.up}, {"where", t.where}, {"state", t.state},
                            {"done", double(t.status.done)}, {"total", double(t.status.total)}, {"files", t.status.files},
                            {"filesTotal", t.status.filesTotal}, {"current", t.status.current}, {"speed", t.speed},
                            {"elapsed", double(t.elapsed)}, {"left", t.speed >= 1 && rest >= 0 ? double(rest) / t.speed : -1.0},
                            {"error", t.error}};
    }
    m_transferModel.sync(rows);
    if (running != m_runningRow) {
        m_runningRow = running;
        emit runningRowChanged();
    }
    if (transferring() != m_wasTransferring) {
        m_wasTransferring = !m_wasTransferring;
        emit transferringChanged();
    }
}

// One after another, in the order they were asked for.
void FileBrowser::next() {
    Transfer *first = nullptr;
    for (Transfer &t : m_transfers) {
        if (t.state == "running")
            return;
        if (!first && t.state == "waiting")
            first = &t;
    }
    if (!first)
        return;
    first->state = "running";
    m_moving.cancel = false;
    m_clock.start();
    m_samples = {qMakePair(qint64(0), qint64(0))};
    m_ticks.start();
    showTransfers();

    const int id = first->id;
    auto skipped = std::make_shared<int>(0);
    auto shown = std::make_shared<QElapsedTimer>();
    // Written on the other thread, and read here once that is done with it.
    auto last = std::make_shared<Sftp::Tally>();
    const auto progress = [this, id, shown, last](const Sftp::Tally &status) {
        *last = status;
        // Ten times a second is as good as always.
        if (shown->isValid() && shown->elapsed() < 100)
            return;
        shown->start();
        QMetaObject::invokeMethod(this, [this, id, status] {
            if (Transfer *t = transfer(id); t && t->state == "running") {
                t->status = status;
                showTransfers();
            }
        }, Qt::QueuedConnection);
    };
    m_moving.post(this, opener(), [work = first->work, skipped, progress](Files &files) { return work(static_cast<Sftp &>(files), skipped.get(), progress); },
                  [this, id, skipped, last](const QString &error) {
        m_ticks.stop();
        if (Transfer *t = transfer(id)) {
            t->status = *last;
            t->elapsed = m_clock.elapsed();
            t->speed = t->elapsed > 0 ? double(t->status.done) * 1000 / double(t->elapsed) : 0;
            t->state = error.isEmpty() ? "done" : m_moving.cancel ? "stopped" : "failed";
            t->error = !error.isEmpty() ? error : *skipped > 0 ? tr("Left out: %1 links or special files").arg(*skipped) : QString();
            if (t->view && t->state != "failed") {
                if (t->state == "done") {
                    m_viewed = t->view;
                    show(m_viewed->filePath(t->name));
                }
                m_transfers.removeIf([id](const Transfer &transfer) { return transfer.id == id; });
                showTransfers();
                next();
                return;
            }
            // What failed, was stopped or left something out waits to be read.
            if (t->state == "done" && t->error.isEmpty())
                QTimer::singleShot(doneStays, this, [this, id] { dismiss(id); });
            const bool up = t->up;
            const QString where = t->where;
            showTransfers();
            if (up)
                touched(where);
            else if (!where.isEmpty())
                emit downloaded(where);
        }
        next();
    });
}

void FileBrowser::dismiss(int id) {
    Transfer *t = transfer(id);
    if (!t)
        return;
    if (t->state == "running") {
        m_moving.cancel = true;
        return;
    }
    m_transfers.removeIf([id](const Transfer &transfer) { return transfer.id == id; });
    showTransfers();
}
