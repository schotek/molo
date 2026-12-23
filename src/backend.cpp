#include "backend.h"

#include <QCollator>
#include <QCoreApplication>
#include <QDir>
#include <QPointer>
#include <QRegularExpression>
#include <QThread>
#include <QUuid>
#include <algorithm>
#include <memory>

namespace {

// Lower case without accents, so "prazsky" finds "Pražský".
QString folded(const QString &text) {
    QString plain;
    for (const QChar c : text.normalized(QString::NormalizationForm_D))
        if (c.category() != QChar::Mark_NonSpacing)
            plain += c.toLower();
    return plain;
}

// The name as typed, or as a folder that differs only in case spells it, so
// there aren't two that look the same.
QString knownFolder(const Store &store, const QString &typed, const std::function<bool(const Host &)> &except) {
    const QString name = Store::folderName(typed);
    for (const Host &host : store.hosts)
        if (!except(host) && host.folder.compare(name, Qt::CaseInsensitive) == 0)
            return host.folder;
    return name;
}

} // namespace

Backend::Backend(const QString &directory, const QString &program, const Keyring &keyring, QObject *parent)
    : QObject(parent), m_directory(directory.isEmpty() ? Store::defaultDirectory() : directory),
      m_program(program.isEmpty() ? QCoreApplication::applicationFilePath() : program), m_keyring(keyring) {
    // An import in a terminal shows up in the open window. The file is
    // replaced rather than rewritten, so it is the directory that is watched.
    m_debounce.setSingleShot(true);
    m_debounce.setInterval(80);
    connect(&m_watcher, &QFileSystemWatcher::directoryChanged, &m_debounce, qOverload<>(&QTimer::start));
    connect(&m_debounce, &QTimer::timeout, this, &Backend::reload);
    QDir().mkpath(m_directory);
    m_watcher.addPath(m_directory);
    reload();
}

void Backend::reload() {
    m_error.clear();
    Store::load(m_directory, &m_store, &m_error);
    QCollator order;
    order.setNumericMode(true);
    order.setCaseSensitivity(Qt::CaseInsensitive);
    std::stable_sort(m_store.hosts.begin(), m_store.hosts.end(),
                     [&](const Host &a, const Host &b) { return order.compare(a.name(), b.name()) < 0; });
    m_folders.clear();
    for (const Host &host : std::as_const(m_store.hosts))
        if (!host.folder.isEmpty() && !m_folders.contains(host.folder))
            m_folders << host.folder;
    std::sort(m_folders.begin(), m_folders.end(), order);
    emit hostsChanged();
}

void Backend::setFilter(const QString &filter) {
    if (filter == m_filter)
        return;
    m_filter = filter;
    emit hostsChanged();
}

bool Backend::matches(const QString &text) const {
    const QString plain = folded(text);
    const QStringList words = folded(m_filter).split(' ', Qt::SkipEmptyParts);
    return std::all_of(words.begin(), words.end(), [&](const QString &word) { return plain.contains(word); });
}

QVariantList Backend::hosts() const {
    QVariantList shown;
    for (const Host &host : m_store.hosts) {
        // Names aren't unique, so each host also says where it leads.
        QString detail = host.username.isEmpty() ? host.address : host.username + '@' + host.address;
        if (host.port != 22)
            detail += ':' + QString::number(host.port);
        if (matches(host.name() + ' ' + detail + ' ' + host.folder))
            shown << QVariantMap{{"id", host.id}, {"name", host.name()}, {"detail", detail}, {"ai", host.ai}, {"folder", host.folder}};
    }
    return shown;
}

// Closing the window right after Save still saves.
Backend::~Backend() {
    if (m_worker) {
        m_worker->wait();
        delete m_worker;
    }
    if (m_lookup) {
        m_lookup->wait();
        delete m_lookup;
    }
}

QVariantMap Backend::names() const {
    QVariantMap names;
    for (const Host &host : m_store.hosts)
        names.insert(host.id, host.name());
    return names;
}

QVariantMap Backend::host(const QString &id) const {
    const Host *found = m_store.host(id);
    const Host host = found ? *found : Host();
    int sharedWith = 0, tunnels = 0;
    for (const Host &other : m_store.hosts)
        sharedWith += !host.identity.isEmpty() && other.identity == host.identity && other.id != host.id;
    for (const Tunnel &tunnel : m_store.tunnels)
        tunnels += found && tunnel.host == host.id;
    return {{"id", host.id}, {"label", host.label}, {"name", host.name()}, {"address", host.address}, {"port", host.port},
            {"username", host.username}, {"hasPassword", !host.identity.isEmpty()}, {"sharedWith", sharedWith},
            {"tunnels", tunnels}, {"ai", host.ai}, {"folder", host.folder}};
}

void Backend::run(std::function<QString()> work, std::function<void()> done) {
    auto error = std::make_shared<QString>();
    m_worker = QThread::create([work, error] { *error = work(); });
    connect(m_worker, &QThread::finished, this, [this, error, done] {
        m_worker->deleteLater();
        m_worker = nullptr;
        reload();
        emit busyChanged();
        if (error->isEmpty())
            done();
        else
            emit failed(*error);
    });
    emit busyChanged();
    m_worker->start();
}

void Backend::saveHost(const QVariantMap &fields, const QString &password, bool everywhere) {
    if (busy())
        return;
    const QString address = fields["address"].toString().trimmed();
    const QString username = fields["username"].toString().trimmed();
    bool number = false;
    const int port = fields["port"].toString().trimmed().toInt(&number);
    const auto spaced = [](const QString &text) {
        return std::any_of(text.begin(), text.end(), [](QChar c) { return c.isSpace() || !c.isPrint(); });
    };
    if (address.isEmpty() || spaced(address)) {
        emit failed(tr("Enter an address without spaces"));
        return;
    }
    if (!number || port < 1 || port > 65535) {
        emit failed(tr("The port is a number from 1 to 65535"));
        return;
    }
    if (spaced(username)) {
        emit failed(tr("The user name can't have spaces"));
        return;
    }
    // ssh reads the answer up to the end of the line.
    if (password.contains('\n') || password.contains('\r')) {
        emit failed(tr("The password can't have line breaks"));
        return;
    }

    const QString given = fields["id"].toString();
    const QString id = given.isEmpty() ? QUuid::createUuid().toString(QUuid::WithoutBraces) : given;
    const QString label = fields["label"].toString().trimmed();
    const QVariant ai = fields["ai"], folder = fields["folder"];
    const QString directory = m_directory;
    const Keyring keyring = m_keyring;
    run([=]() -> QString {
        // From the file, so what changed it meanwhile isn't undone, and a
        // damaged one isn't written over.
        Store store;
        QString error;
        if (!Store::load(directory, &store, &error))
            return tr("The hosts can't be read: %1").arg(error);
        auto host = std::find_if(store.hosts.begin(), store.hosts.end(), [&](const Host &h) { return h.id == id; });
        if (host == store.hosts.end()) {
            if (!given.isEmpty())
                return tr("The host no longer exists");
            store.hosts << Host();
            host = store.hosts.end() - 1;
            host->id = id;
        }
        host->label = label;
        host->address = address;
        host->port = port;
        host->username = username;
        if (ai.isValid())
            host->ai = ai.toBool();
        if (folder.isValid())
            host->folder = knownFolder(store, folder.toString(), [&](const Host &h) { return h.id == id; });

        QString added;
        if (!password.isEmpty()) {
            const bool shared = std::any_of(store.hosts.begin(), store.hosts.end(), [&](const Host &h) {
                return h.id != id && h.identity == host->identity;
            });
            if (host->identity.isEmpty() || (shared && !everywhere))
                host->identity = added = QUuid::createUuid().toString(QUuid::WithoutBraces);
            if (!keyring.store(host->identity, "Molo: " + host->name(), password, &error))
                return tr("The keyring didn't take the password: %1").arg(error);
        }
        if (!store.save(directory, &error)) {
            QString ignored;
            if (!added.isEmpty())
                keyring.clear(added, &ignored);
            return tr("The host can't be saved: %1").arg(error);
        }
        return {};
    }, [this, id] { emit hostSaved(id); });
}

void Backend::sortInto(const QString &folder, std::function<bool(const Host &)> which) {
    if (busy())
        return;
    run([directory = m_directory, folder, which]() -> QString {
        Store store;
        QString error;
        if (!Store::load(directory, &store, &error))
            return tr("The hosts can't be read: %1").arg(error);
        const QString name = knownFolder(store, folder, which);
        for (Host &host : store.hosts)
            if (which(host))
                host.folder = name;
        if (!store.save(directory, &error))
            return tr("The hosts can't be saved: %1").arg(error);
        return {};
    }, [] {});
}

void Backend::moveHost(const QString &id, const QString &folder) {
    sortInto(folder, [id](const Host &host) { return host.id == id; });
}

void Backend::renameFolder(const QString &from, const QString &to) {
    if (!from.isEmpty())
        sortInto(to, [from](const Host &host) { return host.folder == from; });
}

void Backend::removeHost(const QString &id) {
    if (busy())
        return;
    const QString directory = m_directory;
    const Keyring keyring = m_keyring;
    run([=]() -> QString {
        Store store;
        QString error;
        if (!Store::load(directory, &store, &error))
            return tr("The hosts can't be read: %1").arg(error);
        const Host *found = store.host(id);
        if (!found)
            return {};
        const QString identity = found->identity;
        store.hosts.removeIf([&](const Host &h) { return h.id == id; });
        store.tunnels.removeIf([&](const Tunnel &t) { return t.host == id; });
        if (!store.save(directory, &error))
            return tr("The host can't be saved: %1").arg(error);
        const bool used = std::any_of(store.hosts.begin(), store.hosts.end(), [&](const Host &h) { return h.identity == identity; });
        if (!identity.isEmpty() && !used && !keyring.clear(identity, &error))
            return tr("The host is gone, but its password stayed in the keyring: %1").arg(error);
        return {};
    }, [this] { emit hostRemoved(); });
}

void Backend::typePassword(const QString &id, QObject *terminal) {
    const Host *host = m_store.host(id);
    if (m_lookup || !terminal)
        return;
    if (!host || host->identity.isEmpty()) {
        emit failed(tr("This host has no stored password"));
        return;
    }
    struct Found {
        QString password, error;
    };
    auto found = std::make_shared<Found>();
    // The keyring may stop to ask for its own password.
    m_lookup = QThread::create([found, lookup = m_keyring.lookup, identity = host->identity] {
        found->password = lookup(identity, &found->error);
    });
    connect(m_lookup, &QThread::finished, this, [this, found, terminal = QPointer<QObject>(terminal)] {
        m_lookup->deleteLater();
        m_lookup = nullptr;
        QString &password = found->password;
        // One with a line break would run as a command where it isn't asked for.
        const bool typeable = std::none_of(password.cbegin(), password.cend(), [](QChar c) { return c.category() == QChar::Other_Control; });
        if (!found->error.isEmpty())
            emit failed(tr("The keyring didn't give the password: %1").arg(found->error));
        else if (password.isEmpty())
            emit failed(tr("This host has no stored password"));
        else if (!typeable)
            emit failed(tr("The stored password can't be typed into a terminal"));
        else if (terminal)
            QMetaObject::invokeMethod(terminal, "sendText", Q_ARG(QString, password));
        password.fill('\0');
    });
    m_lookup->start();
}

QVariantList Backend::choices() const {
    QVariantList choices;
    for (const Host &host : m_store.hosts)
        choices << QVariantMap{{"id", host.id}, {"name", host.name()}};
    return choices;
}

QVariantMap Backend::tunnel(const QString &id) const {
    Tunnel tunnel;
    tunnel.bindAddress = "127.0.0.1";
    tunnel.targetAddress = "localhost";
    for (const Tunnel &t : m_store.tunnels)
        if (t.id == id)
            tunnel = t;
    return {{"id", tunnel.id}, {"label", tunnel.label}, {"host", tunnel.host}, {"remote", tunnel.remote},
            {"bindAddress", tunnel.bindAddress}, {"bindPort", tunnel.bindPort}, {"targetAddress", tunnel.targetAddress},
            {"targetPort", tunnel.targetPort}, {"unverified", tunnel.unverified}, {"browser", tunnel.browser}};
}

void Backend::saveTunnel(const QVariantMap &fields) {
    if (busy())
        return;
    Tunnel tunnel;
    tunnel.label = fields["label"].toString().trimmed();
    tunnel.host = fields["host"].toString();
    tunnel.remote = fields["remote"].toBool();
    tunnel.browser = fields.value("browser", true).toBool();
    tunnel.bindAddress = fields["bindAddress"].toString().trimmed();
    tunnel.targetAddress = fields["targetAddress"].toString().trimmed();
    tunnel.bindPort = fields["bindPort"].toString().trimmed().toInt();
    tunnel.targetPort = fields["targetPort"].toString().trimmed().toInt();
    if (!m_store.host(tunnel.host)) {
        emit failed(tr("Pick the host the tunnel goes through"));
        return;
    }
    // ssh takes a tunnel apart at the colons, so only an address may have them.
    static const QRegularExpression address("^[A-Za-z0-9._:*-]+$");
    if (!address.match(tunnel.bindAddress).hasMatch() || !address.match(tunnel.targetAddress).hasMatch()) {
        emit failed(tr("Enter an address without spaces"));
        return;
    }
    if (tunnel.bindPort < 1 || tunnel.bindPort > 65535 || tunnel.targetPort < 1 || tunnel.targetPort > 65535) {
        emit failed(tr("The port is a number from 1 to 65535"));
        return;
    }
    const QString given = fields["id"].toString();
    tunnel.id = given.isEmpty() ? QUuid::createUuid().toString(QUuid::WithoutBraces) : given;
    const QString directory = m_directory;
    run([=]() -> QString {
        Store store;
        QString error;
        if (!Store::load(directory, &store, &error))
            return tr("The hosts can't be read: %1").arg(error);
        const auto old = std::find_if(store.tunnels.begin(), store.tunnels.end(), [&](const Tunnel &t) { return t.id == tunnel.id; });
        if (old != store.tunnels.end())
            *old = tunnel;
        else if (given.isEmpty())
            store.tunnels << tunnel;
        else
            return tr("The tunnel no longer exists");
        return store.save(directory, &error) ? QString() : tr("The tunnel can't be saved: %1").arg(error);
    }, [this, id = tunnel.id] { emit tunnelSaved(id); });
}

void Backend::removeTunnel(const QString &id) {
    if (busy())
        return;
    const QString directory = m_directory;
    run([=]() -> QString {
        Store store;
        QString error;
        if (!Store::load(directory, &store, &error))
            return tr("The hosts can't be read: %1").arg(error);
        store.tunnels.removeIf([&](const Tunnel &t) { return t.id == id; });
        return store.save(directory, &error) ? QString() : tr("The tunnel can't be saved: %1").arg(error);
    }, [this] { emit tunnelRemoved(); });
}

void Backend::exportTo(const QString &path, const QString &password) {
    if (busy())
        return;
    const QString directory = m_directory;
    const Keyring keyring = m_keyring;
    run([=]() -> QString {
        Backup backup;
        QString error;
        if (!Backup::collect(directory, keyring, &backup, &error))
            return error;
        const QByteArray contents = backup.pack(password, &error);
        if (!contents.isEmpty())
            Backup::write(path, contents, &error);
        return error;
    }, [this, path] { emit exported(path); });
}

void Backend::openExport(const QString &path, const QString &password) {
    if (busy())
        return;
    auto opened = std::make_shared<Backup>();
    auto result = std::make_shared<Backup::Result>(Backup::Failed);
    run([=]() -> QString {
        QByteArray contents;
        QString error;
        if (Backup::read(path, &contents, &error))
            *result = Backup::unpack(contents, password, opened.get(), &error);
        return error;
    }, [=] {
        if (*result == Backup::Locked) {
            emit exportLocked(!password.isEmpty());
            return;
        }
        m_opened = *opened;
        emit exportOpened({{"hosts", m_opened.store.hosts.size()}, {"tunnels", m_opened.store.tunnels.size()},
                           {"passwords", m_opened.passwords.size()}, {"known", m_opened.knownTo(m_store)}});
    });
}

void Backend::importOpened(bool replace) {
    if (busy())
        return;
    const QString directory = m_directory;
    const Keyring keyring = m_keyring;
    const Backup opened = m_opened;
    auto outcome = std::make_shared<Backup::Outcome>();
    run([=]() -> QString {
        QString error;
        opened.mergeInto(directory, keyring, replace, outcome.get(), &error);
        return error;
    }, [=] {
        forgetOpened();
        emit imported({{"added", outcome->added}, {"replaced", outcome->replaced}, {"kept", outcome->kept},
                       {"skipped", outcome->skipped}, {"tunnels", outcome->replacedTunnels}});
    });
}
