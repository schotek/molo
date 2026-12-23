#include "localfolder.h"

#include <QDateTime>
#include <QDir>
#include <QFileInfo>
#include <QStandardPaths>
#include <QtQml>

bool LocalFiles::realPath(const QByteArray &path, QByteArray *real) {
    *real = path == "." ? QDir::homePath().toUtf8() : QDir::cleanPath(QString::fromUtf8(path)).toUtf8();
    return true;
}

bool LocalFiles::list(const QByteArray &path, QList<Entry> *entries) {
    entries->clear();
    const QFileInfo folder(QString::fromUtf8(path));
    if (!folder.isDir()) {
        error = folder.exists() ? tr("It isn't a folder") : tr("It doesn't exist");
        return false;
    }
    if (!folder.isReadable() || !folder.isExecutable()) {
        error = tr("You aren't allowed to read the folder");
        return false;
    }
    const QFileInfoList found = QDir(folder.filePath())
        .entryInfoList(QDir::AllEntries | QDir::Hidden | QDir::System | QDir::NoDotAndDotDot, QDir::NoSort);
    for (const QFileInfo &info : found) {
        Entry entry;
        entry.name = info.fileName().toUtf8();
        entry.link = info.isSymLink();
        entry.directory = info.isDir() && !entry.link;
        entry.leadsToDirectory = info.isDir() && entry.link;
        entry.size = quint64(info.size());
        entry.modified = info.lastModified().toSecsSinceEpoch();
        *entries << entry;
    }
    return true;
}

bool LocalFiles::makeDirectory(const QByteArray &path) {
    if (QDir().mkdir(QString::fromUtf8(path)))
        return true;
    error = tr("Can't create %1").arg(QString::fromUtf8(path));
    return false;
}

bool LocalFiles::rename(const QByteArray &from, const QByteArray &to) {
    const QFileInfo target(QString::fromUtf8(to));
    if (target.exists() || target.isSymLink()) {
        error = tr("The name is taken");
        return false;
    }
    QFile file(QString::fromUtf8(from));
    if (file.rename(target.filePath()))
        return true;
    error = file.errorString();
    return false;
}

bool LocalFiles::remove(const QByteArray &path, bool) {
    // Without a trash to put it in it stays, rather than being gone for good.
    QFile file(QString::fromUtf8(path));
    if (file.moveToTrash())
        return true;
    error = tr("%1 can't be moved to the trash").arg(QFileInfo(file.fileName()).fileName());
    return false;
}

void LocalFolder::registerType() { qmlRegisterType<LocalFolder>("molo", 1, 0, "LocalFolder"); }

FileThread::Open LocalFolder::opener() const {
    return [](const std::atomic<bool> *, const std::atomic<bool> *, QString *) { return std::make_unique<LocalFiles>(); };
}

QByteArray LocalFolder::first() const {
    const QString downloads = QStandardPaths::writableLocation(QStandardPaths::DownloadLocation);
    return QFileInfo(downloads).isDir() ? downloads.toUtf8() : QByteArray(".");
}

void LocalFolder::view(const QString &name) {
    if (find(name) && canView())
        show(QDir(path()).filePath(name));
}

QList<QUrl> LocalFolder::urls(const QStringList &names) const {
    QList<QUrl> urls;
    for (const QString &name : names)
        if (find(name))
            urls << QUrl::fromLocalFile(QDir(path()).filePath(name));
    return urls;
}
