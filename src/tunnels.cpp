#include "tunnels.h"

#include <QCollator>
#include <QHostAddress>
#include <QTcpServer>
#include <algorithm>

#include "backend.h"
#include "tunnelunits.h"

namespace {

QString endpoint(const QString &address, int port) {
    return (address == "127.0.0.1" || address == "::1" ? QStringLiteral("localhost") : address) + ':' + QString::number(port);
}

bool listens(const QString &state) { return state == "running" || state == "starting" || state == "retrying"; }

// Whether some program has the port already.
bool taken(const QString &address, int port) {
    QHostAddress at(address);
    if (at.isNull())
        at = QHostAddress(QHostAddress::LocalHost);
    QTcpServer probe;
    return !probe.listen(at, quint16(port)) && probe.serverError() == QAbstractSocket::AddressInUseError;
}

} // namespace

Tunnels::Tunnels(Backend *backend, TunnelUnits *units, QObject *parent)
    : QObject(parent), m_backend(backend), m_units(units) {
    connect(backend, &Backend::hostsChanged, this, &Tunnels::update);
    connect(units, &TunnelUnits::changed, this, [this] {
        m_pending.removeIf([this](const QString &id) { return m_units->states.contains(id); });
        update();
    });
    connect(units, &TunnelUnits::refused, this, &Tunnels::fail);
    connect(units, &TunnelUnits::stopped, this, [this](const QString &id) {
        if (m_restarting.remove(id))
            start(id, true);
    });
    update();
}

void Tunnels::update() {
    QList<QVariantMap> rows;
    for (const QVariant &tunnel : arranged())
        rows << tunnel.toMap();
    m_rows.sync(rows);
    emit changed();
}

const Tunnel *Tunnels::find(const QString &id) const {
    for (const Tunnel &tunnel : m_backend->store().tunnels)
        if (tunnel.id == id)
            return &tunnel;
    return nullptr;
}

QString Tunnels::state(const QString &id) const {
    // Between the stop and the start of a restart it isn't off.
    if (m_pending.contains(id) || m_restarting.contains(id))
        return "starting";
    if (m_errors.contains(id))
        return "failed";
    return m_units->states.value(id, "stopped");
}

QVariantMap Tunnels::describe(const Tunnel &tunnel) const {
    const Host *host = m_backend->store().host(tunnel.host);
    const QString via = host ? host->name() : QString();
    const QString now = state(tunnel.id);
    const QString here = endpoint(tunnel.bindAddress, tunnel.bindPort);
    return {{"id", tunnel.id}, {"name", tunnel.label.isEmpty() ? here : tunnel.label}, {"host", tunnel.host},
            // A remote one opens its port on the server, and leads back here.
            {"from", tunnel.remote ? via + ':' + QString::number(tunnel.bindPort) : here},
            {"to", endpoint(tunnel.targetAddress, tunnel.targetPort)}, {"via", via}, {"folder", host ? host->folder : QString()}, {"remote", tunnel.remote},
            {"unverified", tunnel.unverified}, {"state", now}, {"on", listens(now)},
            {"error", now != "failed" && now != "retrying" ? QString() : m_errors.contains(tunnel.id) ? m_errors[tunnel.id] : m_units->lastWords(tunnel.id)}};
}

QVariantList Tunnels::all() const {
    QList<Tunnel> tunnels = m_backend->store().tunnels;
    QCollator order;
    order.setNumericMode(true);
    order.setCaseSensitivity(Qt::CaseInsensitive);
    std::stable_sort(tunnels.begin(), tunnels.end(),
                     [&](const Tunnel &a, const Tunnel &b) { return order.compare(a.label, b.label) < 0; });
    QVariantList shown;
    for (const Tunnel &tunnel : tunnels)
        shown << describe(tunnel);
    return shown;
}

QVariantList Tunnels::list() const {
    QVariantList shown = all();
    shown.removeIf([this](const QVariant &value) {
        const QVariantMap t = value.toMap();
        return !m_backend->matches(t["name"].toString() + ' ' + t["from"].toString() + ' ' + t["to"].toString() + ' ' + t["via"].toString()
                                   + ' ' + t["folder"].toString());
    });
    return shown;
}

QVariantList Tunnels::arranged() const {
    QHash<QString, QVariantList> inside;
    for (const QVariant &tunnel : list())
        inside[tunnel.toMap()["folder"].toString()] << tunnel;
    QVariantList rows = inside.value({});
    for (const QString &folder : m_backend->folders()) {
        const QVariantList tunnels = inside.value(folder);
        if (tunnels.isEmpty())
            continue;
        QStringList ids;
        bool on = false, trouble = false;
        for (const QVariant &value : tunnels) {
            const QVariantMap tunnel = value.toMap();
            const QString now = tunnel["state"].toString();
            ids << tunnel["id"].toString();
            on |= tunnel["on"].toBool();
            trouble |= now == "failed" || now == "retrying";
        }
        const bool closed = m_backend->filter().isEmpty() && m_closedFolders.contains(folder);
        // No tunnel's id has a slash.
        rows << QVariantMap{{"id", "folder/" + folder}, {"isFolder", true}, {"name", folder}, {"closed", closed},
                            {"tunnels", ids}, {"on", on}, {"trouble", trouble}};
        if (!closed)
            rows << tunnels;
    }
    return rows;
}

void Tunnels::setClosedFolders(const QStringList &folders) {
    if (folders == m_closedFolders)
        return;
    m_closedFolders = folders;
    update();
}

int Tunnels::count() const { return int(m_backend->store().tunnels.size()); }

int Tunnels::runningCount() const {
    const auto &tunnels = m_backend->store().tunnels;
    return int(std::count_if(tunnels.begin(), tunnels.end(), [this](const Tunnel &t) { return state(t.id) == "running"; }));
}

void Tunnels::fail(const QString &id, const QString &message) {
    m_pending.remove(id);
    m_errors[id] = message;
    update();
    emit failed(id, message);
}

void Tunnels::start(const QString &id, bool confirmed) {
    const Tunnel *tunnel = find(id);
    if (!tunnel) {
        emit failed(id, tr("The tunnel no longer exists"));
        return;
    }
    if (listens(state(id)))
        return;
    if (tunnel->unverified && !confirmed) {
        emit failed(id, tr("Nobody has confirmed which way this tunnel goes. Start it from Molo's window."));
        return;
    }
    if (!tunnel->remote) {
        for (const Tunnel &other : m_backend->store().tunnels) {
            if (other.id != id && !other.remote && other.bindPort == tunnel->bindPort && listens(state(other.id))) {
                fail(id, tr("Port %1 is used by the tunnel %2").arg(tunnel->bindPort).arg(describe(other)["name"].toString()));
                return;
            }
        }
        if (taken(tunnel->bindAddress, tunnel->bindPort)) {
            fail(id, tr("Port %1 is used by another program").arg(tunnel->bindPort));
            return;
        }
    }
    m_errors.remove(id);
    // What it failed with last time is not how it is doing now.
    m_units->states.remove(id);
    m_pending << id;
    update();
    m_units->start(id);
}

void Tunnels::stop(const QString &id) {
    m_errors.remove(id);
    m_pending.remove(id);
    update();
    m_units->stop(id);
}

void Tunnels::restart(const QString &id) {
    m_restarting << id;
    stop(id);
}

void Tunnels::stopHost(const QString &host) {
    for (const Tunnel &tunnel : m_backend->store().tunnels)
        if (tunnel.host == host && m_units->states.contains(tunnel.id))
            stop(tunnel.id);
}
