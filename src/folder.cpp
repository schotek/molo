#include "folder.h"

#include <QCollator>
#include <QDateTime>
#include <QFileInfo>
#include <QStandardPaths>
#include <algorithm>

#include "sftp.h"

FileThread::FileThread() : m_worker(new QObject) {
    m_worker->moveToThread(&m_thread);
    // A session's process belongs to the thread, and ends on it.
    QObject::connect(&m_thread, &QThread::finished, m_worker, [this] {
        m_files.reset();
        m_worker->deleteLater();
    }, Qt::DirectConnection);
    m_thread.start();
}

FileThread::~FileThread() {
    m_abort = true;
    cancel = true;
    m_thread.quit();
    m_thread.wait();
}

void FileThread::post(QObject *owner, const Open &open, const Work &work, const Done &done) {
    QMetaObject::invokeMethod(m_worker, [=] {
        if (m_abort)
            return;
        QString error;
        // A session that has died since is no reason to give up.
        if (!m_files || !m_files->isOpen())
            m_files = open(&m_abort, &cancel, &error);
        if (error.isEmpty() && !work(*m_files))
            error = m_files->error.isEmpty() ? QStringLiteral("?") : m_files->error;
        QMetaObject::invokeMethod(owner, [done, error] { done(error); }, Qt::QueuedConnection);
    }, Qt::QueuedConnection);
}

Folder::~Folder() {
    // Its end is no news any more.
    if (m_view)
        m_view->disconnect(this);
}

bool Folder::canView() {
    const bool can = !QStandardPaths::findExecutable(viewer).isEmpty();
    setError(can ? QString() : tr("Viewing files needs Folio, Omarchy's file manager."));
    return can;
}

void Folder::show(const QString &file) {
    if (m_view)
        m_view->disconnect(this);
    m_view = std::make_unique<QProcess>();
    m_view->setStandardInputFile(QProcess::nullDevice());
    m_view->setStandardOutputFile(QProcess::nullDevice());
    m_view->setStandardErrorFile(QProcess::nullDevice());
    connect(m_view.get(), &QProcess::errorOccurred, this, [this] { setError(tr("The preview ended unexpectedly.")); });
    connect(m_view.get(), &QProcess::finished, this, [this](int code, QProcess::ExitStatus how) {
        if (how == QProcess::NormalExit && code != 0)
            setError(tr("The preview ended unexpectedly."));
    });
    // The arrows walk the folder there, in the order it has here.
    QStringList arguments{"preview", "--folders-first"};
    if (QFileInfo(file).fileName().startsWith('.'))
        arguments << "--hidden";
    m_view->start(viewer, arguments << file);
}

void Folder::setError(const QString &error) {
    m_error = error;
    emit changed();
}

void Folder::setPhase(const QString &phase) {
    m_phase = phase;
    emit phaseChanged();
}

void Folder::setBusy(int by) {
    m_busy += by;
    emit busyChanged();
}

void Folder::read(const std::function<bool(Files &, QByteArray *)> &where, const QString &select) {
    auto path = std::make_shared<QByteArray>();
    auto entries = std::make_shared<QList<Files::Entry>>();
    setBusy(1);
    m_thread.post(this, opener(), [=](Files &files) { return where(files, path.get()) && files.list(*path, entries.get()); },
                  [=](const QString &error) {
        setBusy(-1);
        // What was open stays, with the reason beside it.
        if (!error.isEmpty()) {
            setError(error);
            return;
        }
        QCollator order;
        order.setNumericMode(true);
        order.setCaseSensitivity(Qt::CaseInsensitive);
        std::sort(entries->begin(), entries->end(), [&](const Files::Entry &a, const Files::Entry &b) {
            const bool aFolder = a.directory || a.leadsToDirectory, bFolder = b.directory || b.leadsToDirectory;
            if (aFolder != bFolder)
                return aFolder;
            const int by = order.compare(QString::fromUtf8(a.name), QString::fromUtf8(b.name));
            return by ? by < 0 : a.name < b.name;
        });
        m_path = *path;
        m_entries = *entries;
        m_shown.clear();
        if (m_path != "/")
            m_shown << QVariantMap{{"name", ".."}, {"folder", true}, {"link", false}, {"size", 0.0},
                                   {"modified", QDateTime()}, {"usable", false}, {"up", true}};
        for (const Files::Entry &entry : std::as_const(m_entries))
            m_shown << QVariantMap{{"name", QString::fromUtf8(entry.name)}, {"folder", entry.directory || entry.leadsToDirectory},
                                   {"link", entry.link}, {"size", double(entry.size)},
                                   {"modified", QDateTime::fromSecsSinceEpoch(entry.modified)},
                                   // One that comes back the same from text.
                                   {"usable", QString::fromUtf8(entry.name).toUtf8() == entry.name}, {"up", false}};
        emit entriesChanged();
        setError({});
        emit opened(select);
        const bool again = !busy() && !m_stale.isEmpty() && m_stale == m_path;
        if (!busy())
            m_stale.clear();
        if (again)
            refresh();
    });
}

void Folder::start() {
    read([from = first()](Files &files, QByteArray *path) { return files.realPath(from, path); }, {});
}

void Folder::open(const QString &typed) {
    QByteArray to = typed.trimmed().toUtf8();
    const QByteArray from = m_path;
    if (to.isEmpty())
        return;
    read([to, from](Files &files, QByteArray *path) mutable {
        if (to == "~" || to.startsWith("~/")) {
            QByteArray home;
            if (!files.realPath(".", &home))
                return false;
            to = to.size() > 2 ? Sftp::join(home, to.mid(2)) : home;
        } else if (!to.startsWith('/')) {
            to = Sftp::join(from, to);
        }
        return files.realPath(to, path);
    }, {});
}

void Folder::enter(const QString &name) {
    if (const Files::Entry *entry = find(name))
        read([to = Sftp::join(m_path, entry->name)](Files &, QByteArray *path) { *path = to; return true; }, {});
}

void Folder::up() {
    if (m_path.isEmpty() || m_path == "/")
        return;
    const qsizetype slash = m_path.lastIndexOf('/');
    const QByteArray to = slash <= 0 ? QByteArray("/") : m_path.left(slash);
    read([to](Files &, QByteArray *path) { *path = to; return true; }, QString::fromUtf8(m_path.mid(slash + 1)));
}

void Folder::refresh() {
    if (m_path.isEmpty()) {
        start();
        return;
    }
    read([to = m_path](Files &, QByteArray *path) { *path = to; return true; }, {});
}

void Folder::touched(const QString &where) {
    if (m_path.isEmpty() || where != path())
        return;
    if (busy())
        m_stale = m_path;
    else
        refresh();
}

const Files::Entry *Folder::find(const QString &name) const {
    const QByteArray raw = name.toUtf8();
    for (const Files::Entry &entry : m_entries)
        if (entry.name == raw)
            return &entry;
    return nullptr;
}

void Folder::change(const FileThread::Work &work, const QString &select) {
    setBusy(1);
    const QByteArray in = m_path;
    m_thread.post(this, opener(), work, [=](const QString &error) {
        setBusy(-1);
        // Also after a failure: some of it may have happened.
        if (in == m_path)
            read([in](Files &, QByteArray *path) { *path = in; return true; }, select);
        if (!error.isEmpty())
            // After the reading above, which clears what was said before.
            m_thread.post(this, opener(), [](Files &) { return true; }, [=](const QString &) { setError(error); });
    });
}

void Folder::makeFolder(const QString &name) {
    const QByteArray raw = name.trimmed().toUtf8();
    if (!Sftp::plainName(raw)) {
        setError(tr("A name can't be empty or have a slash"));
        return;
    }
    if (find(name.trimmed())) {
        setError(tr("The name is taken"));
        return;
    }
    change([path = Sftp::join(m_path, raw)](Files &files) { return files.makeDirectory(path); }, name.trimmed());
}

void Folder::rename(const QString &from, const QString &to) {
    const QByteArray raw = to.trimmed().toUtf8();
    if (!Sftp::plainName(raw)) {
        setError(tr("A name can't be empty or have a slash"));
        return;
    }
    if (from == to.trimmed() || !find(from))
        return;
    change([a = Sftp::join(m_path, from.toUtf8()), b = Sftp::join(m_path, raw)](Files &files) { return files.rename(a, b); }, to.trimmed());
}

void Folder::remove(const QStringList &names) {
    QList<QPair<QByteArray, bool>> paths;
    for (const QString &name : names)
        if (const Files::Entry *entry = find(name))
            // A link to a folder is a link: only that goes.
            paths << qMakePair(Sftp::join(m_path, entry->name), entry->directory);
    if (paths.isEmpty())
        return;
    change([paths](Files &files) {
        for (const auto &[path, directory] : paths)
            if (!files.remove(path, directory))
                return false;
        return true;
    }, {});
}

QStringList Folder::taken(const QStringList &names) const {
    QStringList taken;
    for (const QString &name : names)
        if (find(name))
            taken << name;
    return taken;
}
