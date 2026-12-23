#pragma once

#include <QCoreApplication>
#include <QUrl>

#include "folder.h"

// This computer's files. Deleting moves to the trash.
class LocalFiles : public Files {
    Q_DECLARE_TR_FUNCTIONS(LocalFiles)

public:
    bool isOpen() const override { return true; }
    bool realPath(const QByteArray &path, QByteArray *real) override;
    bool list(const QByteArray &path, QList<Entry> *entries) override;
    bool makeDirectory(const QByteArray &path) override;
    bool rename(const QByteArray &from, const QByteArray &to) override;
    bool remove(const QByteArray &path, bool directory) override;
};

class LocalFolder : public Folder {
    Q_OBJECT

public:
    using Folder::Folder;
    static void registerType();

    void view(const QString &name) override;
    Q_INVOKABLE QList<QUrl> urls(const QStringList &names) const;

protected:
    FileThread::Open opener() const override;
    // Downloads, where there is one.
    QByteArray first() const override;
};
