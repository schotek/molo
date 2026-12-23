#include "sftp.h"

#include <QDir>
#include <QDirIterator>
#include <QElapsedTimer>
#include <QFileInfo>
#include <QQueue>
#include <QSaveFile>
#include <QtEndian>

namespace {

enum : quint8 {
    Init = 1, Version = 2, Open = 3, Close = 4, Read = 5, Write = 6, Lstat = 7, Opendir = 11, Readdir = 12,
    Remove = 13, Mkdir = 14, Rmdir = 15, Realpath = 16, Stat = 17, Rename = 18,
    Status = 101, Handle = 102, Data = 103, Name = 104, Attrs = 105
};
enum : quint32 { OpenRead = 1, OpenWrite = 2, OpenCreate = 8, OpenTruncate = 16, OpenExclusive = 32 };
enum : quint32 { HasSize = 1, HasOwner = 2, HasMode = 4, HasTimes = 8, HasExtended = 0x80000000 };

// What every server takes in one request, and how many are under way at once:
// enough to fill a fast line across a continent.
constexpr quint32 chunk = 32768;
constexpr int window = 48;
// No reply of the protocol comes near it; a server that says otherwise is
// broken, or printed something of its own into the stream.
constexpr quint32 largest = 1 << 20;
constexpr int patience = 60000;

QByteArray number(quint32 value) {
    QByteArray bytes(4, Qt::Uninitialized);
    qToBigEndian(value, bytes.data());
    return bytes;
}
QByteArray number64(quint64 value) {
    QByteArray bytes(8, Qt::Uninitialized);
    qToBigEndian(value, bytes.data());
    return bytes;
}
QByteArray string(const QByteArray &value) { return number(quint32(value.size())) + value; }

// Takes a reply apart, and never past its end.
class Reader {
public:
    explicit Reader(const QByteArray &bytes) : m_bytes(bytes) {}
    bool ok = true;

    quint32 u32() { return take(4) ? qFromBigEndian<quint32>(m_bytes.constData() + m_at - 4) : 0; }
    quint64 u64() { return take(8) ? qFromBigEndian<quint64>(m_bytes.constData() + m_at - 8) : 0; }
    QByteArray text() {
        const quint32 size = u32();
        return take(size) ? m_bytes.mid(m_at - qsizetype(size), size) : QByteArray();
    }
    Sftp::Entry attributes() {
        Sftp::Entry entry;
        const quint32 flags = u32();
        if (flags & HasSize)
            entry.size = u64();
        if (flags & HasOwner)
            take(8);
        if (flags & HasMode)
            entry.mode = u32();
        if (flags & HasTimes) {
            take(4);
            entry.modified = u32();
        }
        if (flags & HasExtended)
            for (quint32 left = u32(); left > 0 && ok; --left) {
                text();
                text();
            }
        entry.directory = (entry.mode & 0170000) == 0040000;
        entry.link = (entry.mode & 0170000) == 0120000;
        return entry;
    }

private:
    bool take(quint32 size) {
        ok = ok && qsizetype(size) <= m_bytes.size() - m_at;
        if (ok)
            m_at += size;
        return ok;
    }
    const QByteArray &m_bytes;
    qsizetype m_at = 0;
};

// A name that comes back the same from text is one a local file can have.
bool readable(const QByteArray &name) { return QString::fromUtf8(name).toUtf8() == name; }

} // namespace

QByteArray Sftp::join(const QByteArray &directory, const QByteArray &name) {
    return directory.endsWith('/') ? directory + name : directory + '/' + name;
}

bool Sftp::plainName(const QByteArray &name) {
    return !name.isEmpty() && name != "." && name != ".." && !name.contains('/') && !name.contains('\0');
}

Sftp::~Sftp() {
    if (!m_process)
        return;
    m_process->closeWriteChannel();
    if (*m_abort || !m_process->waitForFinished(500)) {
        m_process->kill();
        m_process->waitForFinished(500);
    }
}

bool Sftp::open(const QString &program, const QStringList &arguments) {
    m_process = std::make_unique<QProcess>();
    m_buffer.clear();
    m_said.clear();
    m_talk = {};
    m_replies.clear();
    m_process->start(program, arguments);
    if (!m_process->waitForStarted()) {
        error = m_process->errorString();
        return false;
    }
    const QByteArray hello = QByteArray(1, char(Init)) + number(3);
    m_process->write(number(quint32(hello.size())) + hello);
    // The answer has a version where others have an id.
    Reply reply;
    if (!receive(0, &reply))
        return false;
    if (reply.type != Version) {
        error = tr("The server doesn't speak SFTP");
        return false;
    }
    return true;
}

quint32 Sftp::send(quint8 type, const QByteArray &payload) {
    const quint32 id = m_nextId++;
    if (!isOpen())
        return id;
    m_process->write(number(quint32(payload.size()) + 5) + char(type) + number(id) + payload);
    // Without an event loop nothing is written unless waited for.
    while (isOpen() && !*m_abort && m_process->bytesToWrite() > 4 * qint64(chunk))
        m_process->waitForBytesWritten(200);
    return id;
}

void Sftp::listen() {
    QByteArray text;
    const QStringList phases = m_talk.take(m_process->readAllStandardError(), &text);
    m_said = (m_said + text).right(4096);
    if (m_phase)
        for (const QString &phase : phases)
            m_phase(phase);
}

// Waits for bytes from the server.
bool Sftp::more() {
    QElapsedTimer waited;
    waited.start();
    while (!*m_abort) {
        listen();
        const QByteArray bytes = m_process->readAllStandardOutput();
        if (!bytes.isEmpty()) {
            m_buffer += bytes;
            return true;
        }
        if (!isOpen()) {
            listen();
            m_said += m_talk.flush();
            const QList<QByteArray> lines = m_said.trimmed().split('\n');
            error = QString::fromUtf8(lines.last()).trimmed();
            if (error.isEmpty())
                error = tr("The connection ended");
            return false;
        }
        if (waited.elapsed() > patience) {
            error = tr("The server doesn't answer");
            m_process->kill();
            m_process->waitForFinished(500);
            return false;
        }
        m_process->waitForReadyRead(200);
    }
    error = tr("Stopped");
    return false;
}

bool Sftp::receive(quint32 id, Reply *reply) {
    while (true) {
        if (const auto found = m_replies.find(id); found != m_replies.end()) {
            *reply = *found;
            m_replies.erase(found);
            return true;
        }
        while (m_buffer.size() >= 4) {
            const quint32 size = qFromBigEndian<quint32>(m_buffer.constData());
            if (size < 5 || size > largest) {
                error = tr("The server doesn't speak SFTP");
                m_process->kill();
                m_process->waitForFinished(500);
                return false;
            }
            if (m_buffer.size() < qsizetype(size) + 4)
                break;
            Reply next;
            next.type = quint8(m_buffer[4]);
            const quint32 answers = next.type == Version ? 0 : qFromBigEndian<quint32>(m_buffer.constData() + 5);
            next.body = m_buffer.mid(9, size - 5);
            m_buffer.remove(0, qsizetype(size) + 4);
            m_replies.insert(answers, next);
        }
        if (!m_replies.contains(id) && !more())
            return false;
    }
}

// Turns a refusal into words. True when the reply isn't one.
bool Sftp::failed(const Reply &reply) {
    if (reply.type != Status) {
        error = tr("The server doesn't speak SFTP");
        return true;
    }
    Reader reader(reply.body);
    const quint32 code = reader.u32();
    if (code == 0)
        return false;
    const QString words = QString::fromUtf8(reader.text());
    error = code == 2   ? tr("It doesn't exist")
            : code == 3 ? tr("The server doesn't allow it")
                        : tr("The server refused: %1").arg(words.isEmpty() ? QString::number(code) : words);
    return true;
}

bool Sftp::status(quint32 id) {
    Reply reply;
    return receive(id, &reply) && !failed(reply);
}

bool Sftp::openHandle(quint8 type, const QByteArray &payload, QByteArray *handle) {
    Reply reply;
    if (!receive(send(type, payload), &reply))
        return false;
    if (reply.type != Handle) {
        failed(reply);
        return false;
    }
    Reader reader(reply.body);
    *handle = reader.text();
    return reader.ok;
}

bool Sftp::realPath(const QByteArray &path, QByteArray *real) {
    Reply reply;
    if (!receive(send(Realpath, string(path)), &reply))
        return false;
    if (reply.type != Name) {
        failed(reply);
        return false;
    }
    Reader reader(reply.body);
    reader.u32();
    *real = reader.text();
    return reader.ok && real->startsWith('/');
}

bool Sftp::list(const QByteArray &path, QList<Entry> *entries) {
    entries->clear();
    QByteArray handle;
    if (!openHandle(Opendir, string(path), &handle))
        return false;
    bool ok = true;
    while (true) {
        Reply reply;
        if (!receive(send(Readdir, string(handle)), &reply))
            return false;
        if (reply.type != Name) {
            // The end is a status too.
            Reader reader(reply.body);
            ok = reply.type == Status && reader.u32() == 1;
            if (!ok)
                failed(reply);
            break;
        }
        Reader reader(reply.body);
        for (quint32 left = reader.u32(); left > 0 && reader.ok; --left) {
            const QByteArray name = reader.text();
            reader.text();
            Entry entry = reader.attributes();
            entry.name = name;
            // Also keeps a server from sending a download out of its folder.
            if (reader.ok && plainName(name))
                *entries << entry;
        }
    }
    const QString why = error;
    simple(Close, string(handle));
    error = why;
    if (!ok)
        return false;

    // Where links lead, all asked at once.
    QList<QPair<int, quint32>> asked;
    for (int i = 0; i < entries->size(); ++i)
        if ((*entries)[i].link)
            asked << qMakePair(i, send(Stat, string(join(path, (*entries)[i].name))));
    for (const auto &[i, id] : asked) {
        Reply reply;
        if (!receive(id, &reply))
            return false;
        if (reply.type == Attrs) {
            Reader reader(reply.body);
            (*entries)[i].leadsToDirectory = reader.attributes().directory;
        }
    }
    return true;
}

bool Sftp::exists(const QByteArray &path, bool *exists, Entry *entry) {
    Reply reply;
    if (!receive(send(Lstat, string(path)), &reply))
        return false;
    *exists = reply.type == Attrs;
    Reader reader(reply.body);
    if (*exists) {
        if (entry)
            *entry = reader.attributes();
        return true;
    }
    if (reply.type == Status && reader.u32() == 2)
        return true;
    failed(reply);
    return false;
}

bool Sftp::makeDirectory(const QByteArray &path) { return simple(Mkdir, string(path) + number(0)); }

bool Sftp::rename(const QByteArray &from, const QByteArray &to) {
    // Servers differ in whether they rename over what is there.
    bool taken = false;
    if (!exists(to, &taken))
        return false;
    if (taken) {
        error = tr("The name is taken");
        return false;
    }
    return simple(Rename, string(from) + string(to));
}

// Everything below a directory, parents before what is in them.
bool Sftp::walk(const QByteArray &top, const QByteArray &below, QList<Inside> *found, int depth) {
    if (*m_cancel) {
        error = tr("Stopped");
        return false;
    }
    if (depth > 100) {
        error = tr("The folders go too deep");
        return false;
    }
    QList<Entry> entries;
    if (!list(below.isEmpty() ? top : join(top, below), &entries))
        return false;
    for (const Entry &entry : entries) {
        const QByteArray path = below.isEmpty() ? entry.name : join(below, entry.name);
        *found << Inside{path, entry};
        if (entry.directory && !walk(top, path, found, depth + 1))
            return false;
    }
    return true;
}

bool Sftp::remove(const QByteArray &path, bool directory) {
    if (path == "/") {
        error = tr("The server doesn't allow it");
        return false;
    }
    if (!directory)
        return simple(Remove, string(path));
    QList<Inside> found;
    if (!walk(path, {}, &found, 0))
        return false;
    // Backwards, so a directory is empty by the time it is its turn.
    for (auto it = found.rbegin(); it != found.rend(); ++it)
        if (!simple(it->entry.directory ? Rmdir : Remove, string(join(path, it->path))))
            return false;
    return simple(Rmdir, string(path));
}

bool Sftp::read(const QByteArray &path, quint64 from, qsizetype limit, QByteArray *bytes, bool *more) {
    bytes->clear();
    *more = false;
    Reply about;
    if (!receive(send(Stat, string(path)), &about))
        return false;
    if (about.type != Attrs) {
        failed(about);
        return false;
    }
    Reader attributes(about.body);
    // Reading a pipe or a device might never end.
    if (const quint32 kind = attributes.attributes().mode & 0170000; kind != 0 && kind != 0100000) {
        error = tr("It isn't a file");
        return false;
    }
    QByteArray handle;
    if (!openHandle(Open, string(path) + number(OpenRead) + number(0), &handle))
        return false;
    bool ok = true;
    // One byte over the limit tells whether there is more.
    while (ok && bytes->size() <= limit) {
        const quint32 size = quint32(qMin<qsizetype>(chunk, limit + 1 - bytes->size()));
        Reply reply;
        if (!receive(send(Read, string(handle) + number64(from + quint64(bytes->size())) + number(size)), &reply))
            return false;
        Reader reader(reply.body);
        if (reply.type != Data) {
            ok = reply.type == Status && reader.u32() == 1;
            if (!ok)
                failed(reply);
            break;
        }
        const QByteArray got = reader.text();
        if (!reader.ok || got.isEmpty() || quint32(got.size()) > size) {
            error = tr("The server doesn't speak SFTP");
            ok = false;
            break;
        }
        *bytes += got;
    }
    const QString why = error;
    simple(Close, string(handle));
    error = why;
    *more = bytes->size() > limit;
    bytes->truncate(limit);
    return ok;
}

bool Sftp::downloadFile(const QByteArray &remote, const QString &local, bool replace, const std::function<void(qint64)> &added) {
    if (!replace && (QFileInfo::exists(local) || QFileInfo(local).isSymLink())) {
        error = tr("%1 exists already").arg(QFileInfo(local).fileName());
        return false;
    }
    QByteArray handle;
    if (!openHandle(Open, string(remote) + number(OpenRead) + number(0), &handle))
        return false;

    // Appears under its name only once it is whole.
    QSaveFile file(local);
    file.setDirectWriteFallback(false);
    bool ok = file.open(QIODevice::WriteOnly);
    if (!ok)
        error = file.errorString();

    struct Asked { quint32 id; quint64 at; quint32 size; };
    QQueue<Asked> asked;
    quint64 next = 0;
    bool ended = false;
    const auto ask = [&](quint64 at, quint32 size) { return send(Read, string(handle) + number64(at) + number(size)); };
    while (ok && !ended) {
        if (*m_cancel) {
            error = tr("Stopped");
            ok = false;
            break;
        }
        // Read to the end rather than to the size: it may have grown, and
        // some files have none.
        while (asked.size() < window) {
            asked.enqueue({ask(next, chunk), next, chunk});
            next += chunk;
        }
        Asked first = asked.dequeue();
        while (first.size > 0) {
            Reply reply;
            if (!receive(first.id, &reply))
                return false;
            Reader reader(reply.body);
            if (reply.type != Data) {
                ended = reply.type == Status && reader.u32() == 1;
                if (!ended) {
                    failed(reply);
                    ok = false;
                }
                break;
            }
            const QByteArray bytes = reader.text();
            if (!reader.ok || bytes.isEmpty() || quint32(bytes.size()) > first.size) {
                error = tr("The server doesn't speak SFTP");
                ok = false;
                break;
            }
            if (file.write(bytes) != bytes.size()) {
                error = file.errorString();
                ok = false;
                break;
            }
            added(bytes.size());
            // A server may give less than asked: get the rest before going on.
            first.at += quint64(bytes.size());
            first.size -= quint32(bytes.size());
            if (first.size > 0)
                first.id = ask(first.at, first.size);
        }
    }
    // The replies still under way have to be taken off the line.
    for (const Asked &rest : std::as_const(asked)) {
        Reply reply;
        const QString why = error;
        if (!receive(rest.id, &reply))
            return false;
        error = why;
    }
    const QString why = error;
    simple(Close, string(handle));
    error = why;
    if (ok && !file.commit()) {
        error = file.errorString();
        ok = false;
    }
    return ok;
}

bool Sftp::uploadFile(const QString &local, const QByteArray &remote, bool replace, const std::function<void(qint64)> &added) {
    QFile file(local);
    if (!file.open(QIODevice::ReadOnly)) {
        error = file.fileName() + ": " + file.errorString();
        return false;
    }
    bool there = false;
    if (!exists(remote, &there))
        return false;
    if (there && !replace) {
        error = tr("%1 exists already").arg(QFileInfo(local).fileName());
        return false;
    }
    // One that is there is written in place, which keeps its owner and rights.
    const quint32 mode = (file.permissions() & QFile::ExeOwner) ? 0755 : 0644;
    QByteArray handle;
    if (!openHandle(Open, string(remote) + number(OpenWrite | OpenCreate | (there ? OpenTruncate : OpenExclusive))
                              + (there ? number(0) : number(HasMode) + number(mode)), &handle))
        return false;

    QQueue<QPair<quint32, int>> asked;
    quint64 at = 0;
    bool ok = true;
    while (true) {
        while (ok && asked.size() < window) {
            if (*m_cancel) {
                error = tr("Stopped");
                ok = false;
                break;
            }
            const QByteArray bytes = file.read(chunk);
            if (bytes.isEmpty()) {
                if (file.error() != QFile::NoError) {
                    error = file.errorString();
                    ok = false;
                }
                break;
            }
            asked.enqueue(qMakePair(send(Write, string(handle) + number64(at) + string(bytes)), int(bytes.size())));
            at += quint64(bytes.size());
        }
        if (asked.isEmpty())
            break;
        const auto [id, size] = asked.dequeue();
        Reply reply;
        const QString why = error;
        if (!receive(id, &reply))
            return false;
        if (!ok)
            error = why;
        else if (failed(reply))
            ok = false;
        else
            added(size);
    }
    // A full disk may show only now.
    const QString why = error;
    const bool closed = simple(Close, string(handle));
    if (!ok)
        error = why;
    ok = ok && closed;
    if (!ok && !there) {
        const QString reason = error;
        simple(Remove, string(remote));
        error = reason;
    }
    return ok;
}

bool Sftp::download(const QByteArray &remote, bool directory, const QString &local, bool replace, int *skipped, const Progress &progress) {
    Tally now;
    const auto added = [&](qint64 bytes) {
        now.done += bytes;
        progress(now);
    };
    if (!directory) {
        Entry entry;
        bool there = false;
        Reply reply;
        // Through a link, to the size of what it leads to.
        if (receive(send(Stat, string(remote)), &reply) && reply.type == Attrs) {
            Reader reader(reply.body);
            entry = reader.attributes();
            there = true;
        }
        // Reading a pipe or a device might never end.
        if (const quint32 kind = entry.mode & 0170000; there && kind != 0 && kind != 0100000) {
            error = tr("It isn't a file");
            return false;
        }
        now.total = there ? qint64(entry.size) : 0;
        now.filesTotal = 1;
        if (!isOpen() || !downloadFile(remote, local, replace, added))
            return false;
        now.files = 1;
        progress(now);
        return true;
    }

    QList<Inside> found;
    if (!walk(remote, {}, &found, 0))
        return false;
    for (const Inside &inside : std::as_const(found))
        if ((inside.entry.mode & 0170000) == 0100000 && readable(inside.path)) {
            now.total += qint64(inside.entry.size);
            ++now.filesTotal;
        }
    progress(now);
    if (!replace && QFileInfo::exists(local)) {
        error = tr("%1 exists already").arg(QFileInfo(local).fileName());
        return false;
    }
    if (!QDir().mkpath(local)) {
        error = tr("Can't create %1").arg(local);
        return false;
    }
    for (const Inside &inside : std::as_const(found)) {
        const quint32 kind = inside.entry.mode & 0170000;
        // Reading a pipe or a device would never end.
        if (!readable(inside.path) || (kind != 0040000 && kind != 0100000)) {
            ++*skipped;
            continue;
        }
        const QString target = local + '/' + QString::fromUtf8(inside.path);
        if (inside.entry.directory) {
            if (!QDir().mkpath(target)) {
                error = tr("Can't create %1").arg(target);
                return false;
            }
        } else {
            now.current = QString::fromUtf8(inside.path);
            progress(now);
            if (!downloadFile(join(remote, inside.path), target, replace, added))
                return false;
            ++now.files;
            progress(now);
        }
    }
    return true;
}

bool Sftp::upload(const QString &local, const QByteArray &remote, bool replace, int *skipped, const Progress &progress) {
    Tally now;
    const auto added = [&](qint64 bytes) {
        now.done += bytes;
        progress(now);
    };
    if (!QFileInfo(local).isDir()) {
        now.total = QFileInfo(local).size();
        now.filesTotal = 1;
        if (!uploadFile(local, remote, replace, added))
            return false;
        now.files = 1;
        progress(now);
        return true;
    }

    struct Found { QString path; bool directory; };
    QList<Found> found;
    const QDir top(local);
    QDirIterator it(local, QDir::AllEntries | QDir::Hidden | QDir::System | QDir::NoDotAndDotDot, QDirIterator::Subdirectories);
    while (it.hasNext()) {
        it.next();
        const QFileInfo info = it.fileInfo();
        if (info.isSymLink() || (!info.isDir() && !info.isFile())) {
            ++*skipped;
            continue;
        }
        found << Found{top.relativeFilePath(info.filePath()), info.isDir()};
        if (info.isFile()) {
            now.total += info.size();
            ++now.filesTotal;
        }
    }
    // By name a folder comes before what is in it.
    std::sort(found.begin(), found.end(), [](const Found &a, const Found &b) { return a.path < b.path; });
    progress(now);

    const auto folder = [&](const QByteArray &path, bool mayExist) {
        bool there = false;
        Entry entry;
        if (!exists(path, &there, &entry))
            return false;
        if (there && mayExist && entry.directory)
            return true;
        if (there) {
            error = tr("%1 exists already").arg(QString::fromUtf8(path));
            return false;
        }
        return makeDirectory(path);
    };
    if (!folder(remote, replace))
        return false;
    for (const Found &one : std::as_const(found)) {
        const QByteArray target = join(remote, one.path.toUtf8());
        if (one.directory) {
            if (!folder(target, replace))
                return false;
            continue;
        }
        now.current = one.path;
        progress(now);
        if (!uploadFile(local + '/' + one.path, target, replace, added))
            return false;
        ++now.files;
        progress(now);
    }
    return true;
}
