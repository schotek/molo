#include "remote.h"

#include <QDBusConnection>
#include <QDBusConnectionInterface>
#include <QDBusMessage>
#include <QProcess>

namespace {
const QString name = QStringLiteral("org.molo.Molo");
}

void Remote::listen() {
    auto bus = QDBusConnection::sessionBus();
    if (!bus.isConnected())
        return;
    bus.registerObject("/Molo", this, QDBusConnection::ExportScriptableSlots);
    bus.interface()->registerService(name, QDBusConnectionInterface::QueueService);
}

bool Remote::forward(const QString &host) {
    auto bus = QDBusConnection::sessionBus();
    if (!bus.isConnected() || !bus.interface()->isServiceRegistered(name))
        return false;
    auto call = QDBusMessage::createMethodCall(name, "/Molo", name, "open");
    call << host;
    return bus.call(call, QDBus::Block, 3000).type() == QDBusMessage::ReplyMessage;
}

void Remote::open(const QString &host) {
    emit requested(host);
    // Wayland lets no window put itself in front; Hyprland does it when asked.
    if (qEnvironmentVariableIsSet("HYPRLAND_INSTANCE_SIGNATURE"))
        QProcess::startDetached("hyprctl", {"dispatch", "hl.dsp.focus({ window = \"class:molo\" })"});
}
