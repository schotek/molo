#include "availability.h"

#include <QNetworkProxy>
#include <QProcess>
#include <QTcpSocket>
#include <algorithm>

#include "backend.h"
#include "ssh.h"

Availability::Availability(const Backend *backend, const QString &ssh, QObject *parent)
    : QObject(parent), m_backend(backend), m_ssh(ssh) {
    m_ticks.setInterval(every);
    connect(&m_ticks, &QTimer::timeout, this, &Availability::checkAll);
    connect(backend, &Backend::hostsChanged, this, &Availability::checkChanged);
}

Availability::~Availability() { stop(); }

QString Availability::key(const Host &host) { return host.username + '@' + host.address + ' ' + QString::number(host.port); }

void Availability::setActive(bool active) {
    if (active == m_active)
        return;
    m_active = active;
    emit activeChanged();
    if (!active) {
        stop();
        return;
    }
    m_ticks.start();
    // Going back and forth between windows asks no more often.
    if (!m_last.isValid() || m_last.hasExpired(every))
        checkAll();
    else
        checkChanged();
}

void Availability::forget() {
    stop();
    m_last.invalidate();
    m_keys.clear();
    m_places.clear();
    m_states.clear();
    emit changed();
}

void Availability::stop() {
    m_ticks.stop();
    m_toFind.clear();
    // What was under way is asked again next time.
    if (!m_finding.isEmpty() || !m_knocking.isEmpty())
        m_last.invalidate();
    for (QProcess *process : std::as_const(m_finding)) {
        process->disconnect(this);
        process->kill();
        process->waitForFinished(500);
        delete process;
    }
    m_finding.clear();
    for (QTcpSocket *socket : std::as_const(m_knocking)) {
        socket->disconnect(this);
        socket->abort();
        socket->deleteLater();
    }
    m_knocking.clear();
}

void Availability::checkAll() {
    m_last.start();
    m_keys.clear();
    // The user's ssh configuration may have changed too.
    m_places.clear();
    checkChanged();
}

void Availability::checkChanged() {
    if (!m_active)
        return;
    QHash<QString, QString> keys;
    QSet<QString> asked;
    for (const Host &host : m_backend->store().hosts) {
        const QString place = key(host);
        keys.insert(host.id, place);
        const QString before = m_keys.value(host.id);
        // What was known of another address says nothing about this one.
        if (!before.isEmpty() && before != place)
            m_states.remove(host.id);
        if (before != place && !asked.contains(place)) {
            asked << place;
            check(host);
        }
    }
    m_keys = keys;
    const auto known = m_states.keys();
    for (const QString &id : known)
        if (!keys.contains(id))
            m_states.remove(id);
    emit changed();
}

void Availability::check(const Host &host) {
    const QString place = key(host);
    if (m_places.contains(place)) {
        // After this round, when all of them have their keys.
        QMetaObject::invokeMethod(this, [this, place] { knock(place); }, Qt::QueuedConnection);
        return;
    }
    if (std::none_of(m_toFind.begin(), m_toFind.end(), [&](const Host &other) { return key(other) == place; }))
        m_toFind << host;
    findNext();
}

// The address may be a name out of the user's ssh configuration, so ssh is
// asked where it leads. That stays on this computer.
void Availability::findNext() {
    while (m_active && !m_toFind.isEmpty() && m_finding.size() < 4) {
        const Host host = m_toFind.takeFirst();
        auto *process = new QProcess(this);
        m_finding << process;
        process->setStandardInputFile(QProcess::nullDevice());
        process->setStandardErrorFile(QProcess::nullDevice());
        const auto done = [this, process, place = key(host)](bool ok) {
            if (!m_finding.remove(process))
                return;
            Place found;
            const auto lines = ok ? process->readAllStandardOutput().split('\n') : QList<QByteArray>();
            for (const QByteArray &line : lines) {
                const qsizetype space = line.indexOf(' ');
                const QByteArray name = line.left(space), value = line.mid(space + 1).trimmed();
                if (name == "hostname")
                    found.address = QString::fromUtf8(value);
                else if (name == "port")
                    found.port = value.toInt();
                else if ((name == "proxyjump" || name == "proxycommand") && value != "none")
                    found.behind = true;
            }
            process->deleteLater();
            m_places.insert(place, found);
            knock(place);
            findNext();
        };
        connect(process, &QProcess::finished, this, [done](int code, QProcess::ExitStatus status) {
            done(status == QProcess::NormalExit && code == 0);
        });
        connect(process, &QProcess::errorOccurred, this, [done](QProcess::ProcessError error) {
            if (error == QProcess::FailedToStart)
                done(false);
        });
        process->start(m_ssh, QStringList{"-G"} + Ssh::arguments(host, Store::defaultDirectory(), Ssh::runtimeDirectory()));
    }
}

void Availability::knock(const QString &place) {
    const Place where = m_places.value(place);
    if (!m_active || m_knocking.contains(place))
        return;
    if (where.behind || where.address.isEmpty() || where.port < 1 || where.port > 65535) {
        answer(place, "unknown");
        return;
    }
    auto *socket = new QTcpSocket(this);
    m_knocking.insert(place, socket);
    // ssh doesn't use the desktop's proxy either.
    socket->setProxy(QNetworkProxy::NoProxy);
    const auto done = [this, socket, place](const QString &state) {
        if (m_knocking.value(place) != socket)
            return;
        m_knocking.remove(place);
        socket->disconnectFromHost();
        socket->deleteLater();
        answer(place, state);
    };
    connect(socket, &QTcpSocket::connected, this, [done] { done("up"); });
    connect(socket, &QTcpSocket::errorOccurred, this, [done] { done("down"); });
    QTimer::singleShot(patience, socket, [done] { done("down"); });
    socket->connectToHost(where.address, quint16(where.port));
}

void Availability::answer(const QString &place, const QString &state) {
    for (auto it = m_keys.cbegin(); it != m_keys.cend(); ++it)
        if (it.value() == place)
            m_states[it.key()] = state;
    emit changed();
}
