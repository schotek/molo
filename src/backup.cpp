#include "backup.h"

#include <QDir>
#include <QFile>
#include <QJsonDocument>
#include <QJsonObject>
#include <QRegularExpression>
#include <QSaveFile>
#include <QSet>
#include <QUuid>
#include <algorithm>
#include <memory>
#include <openssl/evp.h>
#include <openssl/rand.h>

#include "tunnelunits.h"

namespace {

const QString format = "molo-export";
constexpr int version = 1;
constexpr int saltSize = 16, nonceSize = 12, tagSize = 16, keySize = 32;
constexpr qint64 largest = 16 * 1024 * 1024;

using Cipher = std::unique_ptr<EVP_CIPHER_CTX, decltype(&EVP_CIPHER_CTX_free)>;

unsigned char *raw(QByteArray &bytes) { return reinterpret_cast<unsigned char *>(bytes.data()); }
const unsigned char *raw(const QByteArray &bytes) { return reinterpret_cast<const unsigned char *>(bytes.constData()); }

// scrypt with N = 2^17, r = 8, p = 1 takes 128 MiB and a good part of a second
// for every guess. The numbers belong to version 1 of the format, so a file
// can't ask for more.
bool deriveKey(const QString &password, const QByteArray &salt, QByteArray *key) {
    const QByteArray secret = password.normalized(QString::NormalizationForm_C).toUtf8();
    key->resize(keySize);
    return EVP_PBE_scrypt(secret.constData(), size_t(secret.size()), raw(salt), size_t(salt.size()), 1 << 17, 8, 1,
                          256 * 1024 * 1024, raw(*key), keySize) == 1;
}

// AES-256-GCM, with the tag after the text.
bool seal(const QByteArray &plain, const QByteArray &key, const QByteArray &nonce, QByteArray *sealed) {
    Cipher cipher(EVP_CIPHER_CTX_new(), EVP_CIPHER_CTX_free);
    QByteArray tag(tagSize, 0);
    int size = 0, rest = 0;
    sealed->resize(plain.size());
    if (!cipher || EVP_EncryptInit_ex(cipher.get(), EVP_aes_256_gcm(), nullptr, raw(key), raw(nonce)) != 1
        || EVP_EncryptUpdate(cipher.get(), raw(*sealed), &size, raw(plain), int(plain.size())) != 1
        || EVP_EncryptFinal_ex(cipher.get(), raw(*sealed) + size, &rest) != 1
        || EVP_CIPHER_CTX_ctrl(cipher.get(), EVP_CTRL_GCM_GET_TAG, tagSize, tag.data()) != 1)
        return false;
    sealed->append(tag);
    return true;
}

bool unseal(const QByteArray &sealed, const QByteArray &key, const QByteArray &nonce, QByteArray *plain) {
    Cipher cipher(EVP_CIPHER_CTX_new(), EVP_CIPHER_CTX_free);
    const QByteArray text = sealed.chopped(tagSize);
    QByteArray tag = sealed.right(tagSize);
    int size = 0, rest = 0;
    plain->resize(text.size());
    return cipher && EVP_DecryptInit_ex(cipher.get(), EVP_aes_256_gcm(), nullptr, raw(key), raw(nonce)) == 1
           && EVP_DecryptUpdate(cipher.get(), raw(*plain), &size, raw(text), int(text.size())) == 1
           && EVP_CIPHER_CTX_ctrl(cipher.get(), EVP_CTRL_GCM_SET_TAG, tagSize, tag.data()) == 1
           && EVP_DecryptFinal_ex(cipher.get(), raw(*plain) + size, &rest) == 1;
}

bool printable(const QString &text) {
    return std::none_of(text.begin(), text.end(), [](QChar c) { return c.isSpace() || !c.isPrint(); });
}

bool validPort(int port) { return port > 0 && port < 65536; }

bool usable(const Host &host) {
    return SystemdUnits::validId(host.id) && !host.address.isEmpty() && printable(host.address) && printable(host.username)
           && validPort(host.port);
}

bool usable(const Tunnel &tunnel) {
    // ssh takes a tunnel apart at the colons.
    static const QRegularExpression address("\\A[A-Za-z0-9._:*-]*\\z");
    return SystemdUnits::validId(tunnel.id) && address.match(tunnel.bindAddress).hasMatch() && !tunnel.targetAddress.isEmpty()
           && address.match(tunnel.targetAddress).hasMatch() && validPort(tunnel.bindPort) && validPort(tunnel.targetPort);
}

template <typename T> T *find(QList<T> &list, const QString &id) {
    const auto at = std::find_if(list.begin(), list.end(), [&](const T &one) { return one.id == id; });
    return at == list.end() ? nullptr : &*at;
}

// Adds the servers the file there doesn't know. One it knows keeps its key, or
// a file from elsewhere could vouch for another; for the same reason lines that
// speak for many servers at once are left out.
bool addKnownHosts(const QString &path, const QByteArray &lines, QString *error) {
    QFile file(path);
    if (!file.open(QIODevice::ReadWrite | QIODevice::Append)) {
        *error = file.errorString();
        return false;
    }
    file.setPermissions(QFile::ReadOwner | QFile::WriteOwner);
    file.seek(0);
    const QByteArray there = file.readAll();
    QSet<QByteArray> known;
    for (const QByteArray &line : there.split('\n'))
        for (const QByteArray &name : line.simplified().split(' ').first().split(','))
            known << name;
    QByteArray added;
    static const QRegularExpression many("[*?!@#]");
    for (const QByteArray &line : lines.split('\n')) {
        const QByteArray clean = line.simplified();
        const QByteArray names = clean.split(' ').first();
        const QList<QByteArray> each = names.split(',');
        if (names.isEmpty() || QString::fromUtf8(names).contains(many)
            || std::any_of(each.begin(), each.end(), [&](const QByteArray &name) { return known.contains(name); }))
            continue;
        added += clean + '\n';
    }
    if (added.isEmpty())
        return true;
    if (!there.isEmpty() && !there.endsWith('\n'))
        added.prepend('\n');
    if (file.write(added) != added.size() || !file.flush()) {
        *error = file.errorString();
        return false;
    }
    return true;
}

} // namespace

bool Backup::collect(const QString &directory, const Keyring &keyring, Backup *backup, QString *error) {
    *backup = {};
    QString why;
    if (!Store::load(directory, &backup->store, &why)) {
        *error = tr("The hosts can't be read: %1").arg(why);
        return false;
    }
    for (const Host &host : std::as_const(backup->store.hosts)) {
        if (host.identity.isEmpty() || backup->passwords.contains(host.identity))
            continue;
        const QString password = keyring.lookup(host.identity, &why);
        if (!why.isEmpty()) {
            *error = tr("The keyring didn't hand out the passwords: %1").arg(why);
            return false;
        }
        if (!password.isEmpty())
            backup->passwords.insert(host.identity, password);
    }
    QFile knownHosts(directory + "/known_hosts");
    if (knownHosts.exists()) {
        if (!knownHosts.open(QIODevice::ReadOnly)) {
            *error = tr("The keys of known servers can't be read: %1").arg(knownHosts.errorString());
            return false;
        }
        backup->knownHosts = knownHosts.readAll();
    }
    return true;
}

QByteArray Backup::pack(const QString &password, QString *error) const {
    QJsonObject json = store.toJson();
    QJsonObject secrets;
    for (auto it = passwords.begin(); it != passwords.end(); ++it)
        secrets.insert(it.key(), it.value());
    json["format"] = format;
    json["version"] = version;
    json["passwords"] = secrets;
    json["knownHosts"] = QString::fromUtf8(knownHosts);
    if (password.isEmpty())
        return QJsonDocument(json).toJson();

    QByteArray salt(saltSize, 0), nonce(nonceSize, 0), key, sealed;
    if (RAND_bytes(raw(salt), saltSize) != 1 || RAND_bytes(raw(nonce), nonceSize) != 1 || !deriveKey(password, salt, &key)
        || !seal(QJsonDocument(json).toJson(QJsonDocument::Compact), key, nonce, &sealed)) {
        *error = tr("The export can't be encrypted");
        return {};
    }
    return QJsonDocument(QJsonObject{{"format", format}, {"version", version}, {"encryption", "scrypt+aes-256-gcm"},
                                     {"salt", QString::fromLatin1(salt.toBase64())}, {"nonce", QString::fromLatin1(nonce.toBase64())},
                                     {"data", QString::fromLatin1(sealed.toBase64())}})
        .toJson();
}

Backup::Result Backup::unpack(const QByteArray &contents, const QString &password, Backup *backup, QString *error) {
    *backup = {};
    QJsonObject json = QJsonDocument::fromJson(contents).object();
    if (json["format"].toString() != format) {
        *error = tr("This isn't a Molo export");
        return Failed;
    }
    if (json["version"].toInt() != version) {
        *error = tr("The export is from a newer Molo");
        return Failed;
    }
    if (json.contains("encryption")) {
        if (password.isEmpty())
            return Locked;
        const QByteArray salt = QByteArray::fromBase64(json["salt"].toString().toLatin1());
        const QByteArray nonce = QByteArray::fromBase64(json["nonce"].toString().toLatin1());
        const QByteArray sealed = QByteArray::fromBase64(json["data"].toString().toLatin1());
        if (salt.size() != saltSize || nonce.size() != nonceSize || sealed.size() < tagSize) {
            *error = tr("The export is damaged");
            return Failed;
        }
        QByteArray key, plain;
        if (!deriveKey(password, salt, &key)) {
            *error = tr("The export can't be decrypted");
            return Failed;
        }
        if (!unseal(sealed, key, nonce, &plain))
            return Locked;
        json = QJsonDocument::fromJson(plain).object();
    }
    if (!json["hosts"].isArray()) {
        *error = tr("The export is damaged");
        return Failed;
    }
    backup->store = Store::fromJson(json);
    const QJsonObject secrets = json["passwords"].toObject();
    for (auto it = secrets.begin(); it != secrets.end(); ++it) {
        const QString secret = it.value().toString();
        // ssh reads a password up to the end of the line.
        if (!it.key().isEmpty() && !secret.isEmpty() && !secret.contains('\n') && !secret.contains('\r'))
            backup->passwords.insert(it.key(), secret);
    }
    backup->knownHosts = json["knownHosts"].toString().toUtf8();
    return Opened;
}

bool Backup::write(const QString &path, const QByteArray &contents, QString *error) {
    QSaveFile file(path);
    file.setDirectWriteFallback(false);
    // Before there is anything in it to read.
    if (!file.open(QIODevice::WriteOnly) || !file.setPermissions(QFile::ReadOwner | QFile::WriteOwner)
        || file.write(contents) != contents.size() || !file.commit()) {
        *error = tr("The export can't be saved: %1").arg(file.errorString());
        return false;
    }
    return true;
}

bool Backup::read(const QString &path, QByteArray *contents, QString *error) {
    QFile file(path);
    if (!file.open(QIODevice::ReadOnly)) {
        *error = tr("The file can't be read: %1").arg(file.errorString());
        return false;
    }
    *contents = file.read(largest + 1);
    if (contents->size() > largest) {
        *error = tr("This isn't a Molo export");
        return false;
    }
    return true;
}

int Backup::knownTo(const Store &there) const {
    const auto has = [](const auto &list, const QString &id) {
        return std::any_of(list.begin(), list.end(), [&](const auto &one) { return one.id == id; });
    };
    return int(std::count_if(store.hosts.begin(), store.hosts.end(), [&](const Host &h) { return has(there.hosts, h.id); })
               + std::count_if(store.tunnels.begin(), store.tunnels.end(), [&](const Tunnel &t) { return has(there.tunnels, t.id); }));
}

bool Backup::mergeInto(const QString &directory, const Keyring &keyring, bool replace, Outcome *outcome, QString *error) const {
    *outcome = {};
    Store there;
    QString why;
    if (!Store::load(directory, &there, &why)) {
        *error = tr("The hosts can't be read: %1").arg(why);
        return false;
    }

    QList<Host> incoming;
    QSet<QString> coming;
    for (const Host &host : store.hosts) {
        if (!usable(host) || coming.contains(host.id)) {
            ++outcome->skipped;
        } else if (there.host(host.id) && !replace) {
            ++outcome->kept;
        } else {
            coming << host.id;
            incoming << host;
        }
    }
    QSet<QString> before;
    for (const Host &host : std::as_const(there.hosts))
        before << host.identity;

    QHash<QString, QString> settled;
    QStringList added;
    const auto undo = [&] {
        QString ignored;
        for (const QString &identity : std::as_const(added))
            keyring.clear(identity, &ignored);
    };
    for (Host &host : incoming) {
        // A file doesn't let AI in; that is ticked here.
        const Host *mine = there.host(host.id);
        host.ai = mine && mine->ai && mine->address == host.address;
        // One from before there were folders doesn't take it out of its own.
        if (host.folder.isEmpty() && mine)
            host.folder = mine->folder;
        const QString given = host.identity;
        if (!passwords.contains(given)) {
            // Never the name of a password without the password: the host would
            // send what is stored here under that name to its own address.
            const Host *old = there.host(host.id);
            host.identity = old && old->address == host.address && old->port == host.port ? old->identity : QString();
            continue;
        }
        if (!settled.contains(given)) {
            const QString password = passwords[given];
            QString identity = given;
            bool stored = false;
            // One in use is never written over: another host may log in with it,
            // and it has to be there still if this comes to nothing.
            if (before.contains(given)) {
                stored = keyring.lookup(given, &why) == password;
                if (!why.isEmpty()) {
                    undo();
                    *error = tr("The keyring didn't hand out the passwords: %1").arg(why);
                    return false;
                }
                if (!stored)
                    identity = QUuid::createUuid().toString(QUuid::WithoutBraces);
            }
            if (!stored) {
                if (!keyring.store(identity, "Molo: " + host.name(), password, &why)) {
                    undo();
                    *error = tr("The keyring didn't take the password: %1").arg(why);
                    return false;
                }
                added << identity;
            }
            settled.insert(given, identity);
        }
        host.identity = settled[given];
    }

    for (const Host &host : std::as_const(incoming)) {
        if (Host *old = find(there.hosts, host.id)) {
            *old = host;
            ++outcome->replaced;
        } else {
            there.hosts << host;
            ++outcome->added;
        }
    }
    QSet<QString> seen;
    for (const Tunnel &tunnel : store.tunnels) {
        Tunnel *old = find(there.tunnels, tunnel.id);
        if (!usable(tunnel) || !there.host(tunnel.host) || seen.contains(tunnel.id)) {
            ++outcome->skipped;
            continue;
        }
        seen << tunnel.id;
        if (!old) {
            there.tunnels << tunnel;
            ++outcome->added;
        } else if (replace) {
            *old = tunnel;
            ++outcome->replaced;
            outcome->replacedTunnels << tunnel.id;
        } else {
            ++outcome->kept;
        }
    }

    if (!QDir().mkpath(directory) || !addKnownHosts(directory + "/known_hosts", knownHosts, &why)) {
        undo();
        *error = tr("The keys of known servers can't be saved: %1").arg(why);
        return false;
    }
    if (!there.save(directory, &why)) {
        undo();
        *error = tr("The hosts can't be saved: %1").arg(why);
        return false;
    }
    // Passwords nobody uses any more.
    for (const Host &host : std::as_const(there.hosts))
        before.remove(host.identity);
    for (const QString &identity : std::as_const(before))
        if (!identity.isEmpty())
            keyring.clear(identity, &why);
    return true;
}
