#include "hostkeys.h"

#include <QCryptographicHash>
#include <QDir>
#include <QFile>
#include <QProcess>
#include <QSaveFile>
#include <QSet>
#include <QTemporaryDir>
#include <QThread>
#include <functional>
#include <memory>

#include "backend.h"
#include "ssh.h"

namespace {

// What the program says on stdout. It is given up on after a while, or when
// the window closes.
QByteArray ask(const QString &program, const QStringList &arguments, int patience, const std::atomic<bool> &abort) {
    QProcess process;
    process.setStandardInputFile(QProcess::nullDevice());
    process.setStandardErrorFile(QProcess::nullDevice());
    process.start(program, arguments);
    for (int waited = 0; !process.waitForFinished(100); waited += 100) {
        if (process.state() == QProcess::NotRunning)
            break;
        if (abort || waited >= patience) {
            process.kill();
            process.waitForFinished(1000);
            break;
        }
    }
    return process.readAllStandardOutput();
}

// Lines of known_hosts, without those of authorities and revoked keys.
QList<HostKeys::Key> parse(const QByteArray &lines) {
    QList<HostKeys::Key> keys;
    for (const QByteArray &line : lines.split('\n')) {
        const QList<QByteArray> parts = line.simplified().split(' ');
        if (parts.size() >= 3 && !line.startsWith('#') && !line.startsWith('@'))
            keys << HostKeys::Key{parts[0], parts[1], parts[2]};
    }
    return keys;
}

// Names may be hashed, so finding them is left to ssh-keygen.
QByteArray find(const QByteArray &name, const QString &file, const std::atomic<bool> &abort) {
    return QFile::exists(file) ? ask("ssh-keygen", {"-F", QString::fromUtf8(name), "-f", file}, 5000, abort) : QByteArray();
}

// Puts the key in place of those the server had.
bool replace(const QString &file, const HostKeys::Key &key, const std::atomic<bool> &abort, QString *error) {
    QSet<qsizetype> old;
    for (const QByteArray &line : find(key.name, file, abort).split('\n')) {
        // "# Host example.com found: line 12"
        const qsizetype at = line.lastIndexOf(" found: line ");
        if (line.startsWith("# Host ") && at > 0)
            old << line.mid(at + 13).split(' ').first().toLongLong();
    }
    QFile input(file);
    QByteArray kept;
    if (input.exists()) {
        if (!input.open(QIODevice::ReadOnly)) {
            *error = input.errorString();
            return false;
        }
        QList<QByteArray> lines = input.readAll().split('\n');
        if (lines.last().isEmpty())
            lines.removeLast();
        for (qsizetype i = 0; i < lines.size(); ++i) {
            const QByteArray names = lines[i].simplified().split(' ').first();
            // One for a whole domain speaks for other servers too.
            const bool shared = names.startsWith('@') || names.contains('*') || names.contains('?');
            if (!old.contains(i + 1) || shared)
                kept += lines[i] + '\n';
        }
    }
    kept += key.name + ' ' + key.type + ' ' + key.blob + '\n';
    QSaveFile output(file);
    output.setDirectWriteFallback(false);
    if (!output.open(QIODevice::WriteOnly) || !output.setPermissions(QFile::ReadOwner | QFile::WriteOwner)
        || output.write(kept) != kept.size() || !output.commit()) {
        *error = output.errorString();
        return false;
    }
    return true;
}

} // namespace

QString HostKeys::Key::fingerprint() const {
    return "SHA256:" + QString::fromLatin1(QCryptographicHash::hash(QByteArray::fromBase64(blob), QCryptographicHash::Sha256)
                                               .toBase64(QByteArray::OmitTrailingEquals));
}

HostKeys::HostKeys(const Backend *backend, const QString &ssh, QObject *parent) : QObject(parent), m_backend(backend), m_ssh(ssh) {}

HostKeys::~HostKeys() {
    m_abort = true;
    if (m_worker) {
        m_worker->wait();
        delete m_worker;
    }
}

void HostKeys::run(std::function<Answer()> work, std::function<void(const Answer &)> done) {
    auto answer = std::make_shared<Answer>();
    m_worker = QThread::create([work, answer] { *answer = work(); });
    connect(m_worker, &QThread::finished, this, [this, answer, done] {
        m_worker->deleteLater();
        m_worker = nullptr;
        emit busyChanged();
        if (answer->error.isEmpty())
            done(*answer);
        else
            emit failed(answer->error);
    });
    emit busyChanged();
    m_worker->start();
}

void HostKeys::look(const QString &id) {
    const Host *asked = m_backend->store().host(id);
    if (busy() || !asked)
        return;
    m_host.clear();
    const QStringList host = Ssh::arguments(*asked, m_backend->directory(), Ssh::runtimeDirectory());
    const QStringList files{m_backend->directory() + "/known_hosts", QDir::homePath() + "/.ssh/known_hosts"};
    run([this, host, files, ssh = m_ssh]() -> Answer {
        // Under which name ssh keeps the key.
        QByteArray address, port, name;
        for (const QByteArray &line : ask(ssh, QStringList{"-G"} + host, 5000, m_abort).split('\n')) {
            const QByteArray value = line.mid(line.indexOf(' ') + 1).trimmed();
            if (line.startsWith("hostname "))
                address = value;
            else if (line.startsWith("port "))
                port = value;
            else if (line.startsWith("hostkeyalias "))
                name = value;
        }
        if (name.isEmpty())
            name = port == "22" ? address : '[' + address + "]:" + port;
        const auto knownAs = [&](const QByteArray &name) {
            QList<Key> known;
            for (const QString &file : files)
                known << parse(find(name, file, m_abort));
            return known;
        };

        // A server has several keys. The kind it is known by is the one ssh
        // complained about, and the one that can be compared.
        QStringList kinds;
        for (const Key &key : knownAs(name)) {
            const QString type = QString::fromLatin1(key.type);
            for (const QString &kind : type == "ssh-rsa" ? QStringList{"rsa-sha2-512", "rsa-sha2-256"} : QStringList{type})
                if (!kinds.contains(kind))
                    kinds << kind;
        }
        // ssh itself asks, as only it knows the way there. It writes the key
        // into a file of its own, and is turned away as it brings no login.
        const QTemporaryDir directory;
        const QString seen = directory.filePath("known_hosts");
        QStringList arguments{"-N", "-T"};
        // ssh takes the first value it sees for an option.
        for (const QString &option : {"UserKnownHostsFile=\"" + seen + '"', QString("GlobalKnownHostsFile=/dev/null"),
                                      QString("StrictHostKeyChecking=accept-new"), QString("HashKnownHosts=no"), QString("CheckHostIP=no"),
                                      QString("UpdateHostKeys=no"), QString("VerifyHostKeyDNS=no"), QString("KnownHostsCommand=none"),
                                      QString("BatchMode=yes"), QString("PreferredAuthentications=none"), QString("PubkeyAuthentication=no"),
                                      QString("ControlMaster=no"), QString("ControlPath=none"), QString("ClearAllForwardings=yes"),
                                      QString("PermitLocalCommand=no"), QString("ConnectTimeout=10")})
            arguments << "-o" << option;
        if (!kinds.isEmpty())
            arguments << "-o" << "HostKeyAlgorithms=^" + kinds.join(',');
        ask(ssh, arguments + host, 20000, m_abort);

        Answer answer;
        QFile file(seen);
        const QList<Key> shown = file.open(QIODevice::ReadOnly) ? parse(file.readAll()) : QList<Key>();
        if (shown.isEmpty()) {
            answer.error = tr("The server didn't show its key. Is it available?");
            return answer;
        }
        answer.shown = shown.first();
        answer.known = knownAs(answer.shown.name);
        return answer;
    }, [this, id](const Answer &answer) {
        if (answer.known.contains(answer.shown)) {
            emit unchanged(id);
            return;
        }
        m_host = id;
        m_shown = answer.shown;
        QVariantList known;
        for (const Key &key : answer.known) {
            const QVariantMap one{{"type", QString::fromLatin1(key.type)}, {"fingerprint", key.fingerprint()}};
            if (!known.contains(one))
                known << one;
        }
        const QString type = QString::fromLatin1(m_shown.type);
        const QString kind = type.startsWith("ecdsa-") ? "ecdsa" : type == "ssh-ed25519" ? "ed25519" : type == "ssh-rsa" ? "rsa" : "*";
        emit found({{"host", id}, {"name", QString::fromUtf8(m_shown.name)}, {"type", type}, {"fingerprint", m_shown.fingerprint()},
                    {"known", known}, {"file", "/etc/ssh/ssh_host_" + kind + "_key.pub"}});
    });
}

void HostKeys::trust() {
    if (busy() || m_host.isEmpty())
        return;
    const QString file = m_backend->directory() + "/known_hosts";
    run([this, file, key = m_shown]() -> Answer {
        Answer answer;
        QString why;
        if (!replace(file, key, m_abort, &why))
            answer.error = tr("The key can't be saved: %1").arg(why);
        return answer;
    }, [this, id = m_host](const Answer &) {
        m_host.clear();
        emit trusted(id);
    });
}
