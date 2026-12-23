#pragma once

#include <QByteArray>
#include <QList>
#include <QString>

// Somewhere with files: a server, or this computer. Calls block, so they belong
// on a thread. Paths are bytes, since names need not be valid text.
class Files {
public:
    struct Entry {
        QByteArray name;
        quint64 size = 0;
        quint32 mode = 0;
        qint64 modified = 0;
        bool directory = false;
        bool link = false;
        // For a link: whether it leads to a directory.
        bool leadsToDirectory = false;
    };

    virtual ~Files() = default;

    // Each returns false when it fails, and error then says why.
    QString error;

    virtual bool isOpen() const = 0;
    // "." is the home directory.
    virtual bool realPath(const QByteArray &path, QByteArray *real) = 0;
    virtual bool list(const QByteArray &path, QList<Entry> *entries) = 0;
    virtual bool makeDirectory(const QByteArray &path) = 0;
    // Fails when the new name is taken.
    virtual bool rename(const QByteArray &from, const QByteArray &to) = 0;
    // A directory goes with all that is in it; a link goes alone.
    virtual bool remove(const QByteArray &path, bool directory) = 0;
};
