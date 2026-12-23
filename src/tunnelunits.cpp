#include "tunnelunits.h"

#include <QDBusArgument>
#include <QDBusConnection>
#include <QDBusMessage>
#include <QDBusObjectPath>
#include <QDBusPendingCallWatcher>
#include <QDir>
#include <QFile>
#include <QProcess>
#include <QRegularExpression>

#include "ssh.h"

namespace {

const QString service = QStringLiteral("org.freedesktop.systemd1");
const QString managerPath = QStringLiteral("/org/freedesktop/systemd1");
const QString manager = QStringLiteral("org.freedesktop.systemd1.Manager");
const QString prefix = QStringLiteral("molo-tunnel-");

QString unitName(const QString &tunnel) { return prefix + tunnel + ".service"; }

} // namespace

SystemdUnits::SystemdUnits(const QString &program, QObject *parent) : TunnelUnits(parent), m_program(program) {
    // A start is a burst of signals, and one look after it tells it all.
    m_debounce.setSingleShot(true);
    m_debounce.setInterval(40);
    connect(&m_debounce, &QTimer::timeout, this, &SystemdUnits::refresh);

    auto bus = QDBusConnection::sessionBus();
    // systemd sends its signals only while somebody subscribes. Without a path
    // the connection hears every unit, those that don't exist yet included.
    bus.asyncCall(QDBusMessage::createMethodCall(service, managerPath, manager, "Subscribe"));
    bus.connect(service, QString(), "org.freedesktop.DBus.Properties", "PropertiesChanged", this,
                SLOT(onUnitSignal(QDBusMessage)));
    bus.connect(service, managerPath, manager, "UnitRemoved", this, SLOT(onUnitSignal(QDBusMessage)));
    refresh();
}

bool SystemdUnits::validId(const QString &id) {
    static const QRegularExpression valid("\\A[A-Za-z0-9-]{1,64}\\z");
    return valid.match(id).hasMatch();
}

void SystemdUnits::onUnitSignal(const QDBusMessage &message) {
    // In an object path systemd writes the dashes as _2d.
    const bool ours = message.member() == "UnitRemoved" ? message.arguments().value(0).toString().startsWith(prefix)
                                                        : message.path().contains("/molo_2dtunnel_2d");
    if (ours)
        m_debounce.start();
}

void SystemdUnits::refresh() {
    auto call = QDBusMessage::createMethodCall(service, managerPath, manager, "ListUnitsByPatterns");
    call << QStringList() << QStringList(prefix + "*.service");
    auto *watcher = new QDBusPendingCallWatcher(QDBusConnection::sessionBus().asyncCall(call), this);
    connect(watcher, &QDBusPendingCallWatcher::finished, this, [this, watcher] {
        watcher->deleteLater();
        const QDBusMessage reply = watcher->reply();
        if (reply.type() == QDBusMessage::ErrorMessage) {
            qWarning("systemd: %s", qPrintable(reply.errorMessage()));
            return;
        }
        QHash<QString, QString> now;
        const auto units = reply.arguments().constFirst().value<QDBusArgument>();
        units.beginArray();
        while (!units.atEnd()) {
            QString name, description, load, active, sub, following, jobType;
            QDBusObjectPath path, jobPath;
            uint job = 0;
            units.beginStructure();
            units >> name >> description >> load >> active >> sub >> following >> path >> job >> jobType >> jobPath;
            units.endStructure();
            const QString tunnel = name.mid(prefix.size()).chopped(int(qstrlen(".service")));
            if (active == "active")
                now[tunnel] = "running";
            // The next try will only put it away.
            else if (sub.startsWith("auto-restart")
                     && (!QFile::exists(Ssh::tunnelFile(tunnel, "up")) || Ssh::isFinal(Ssh::lastWords(tunnel))))
                now[tunnel] = "failed";
            else if (active == "activating" || active == "reloading")
                now[tunnel] = QFile::exists(Ssh::tunnelFile(tunnel, "up")) ? "retrying" : "starting";
            else if (active == "failed")
                now[tunnel] = "failed";
        }
        units.endArray();
        if (known && now == states)
            return;
        states = now;
        known = true;
        emit changed();
    });
}

void SystemdUnits::run(const QStringList &command, std::function<void(int, const QString &)> done) {
    auto *process = new QProcess(this);
    process->setProcessChannelMode(QProcess::MergedChannels);
    connect(process, &QProcess::finished, this, [process, done](int code) {
        process->deleteLater();
        done(code, QString::fromUtf8(process->readAll()).trimmed());
    });
    connect(process, &QProcess::errorOccurred, this, [process, done](QProcess::ProcessError error) {
        if (error != QProcess::FailedToStart)
            return;
        process->deleteLater();
        done(127, process->errorString());
    });
    process->start(command.first(), command.mid(1));
}

void SystemdUnits::start(const QString &tunnel) {
    if (!validId(tunnel))
        return;
    // systemd opens the log before Molo gets to run.
    if (!Ssh::makeRuntimeDirectory()) {
        emit refused(tunnel, "cannot create " + Ssh::runtimeDirectory());
        return;
    }
    // Nothing of the last time counts.
    for (const char *kind : {"log", "tried", "up"})
        QFile::remove(Ssh::tunnelFile(tunnel, kind));
    QStringList command{"systemd-run", "--user", "--quiet", "--no-block", "--unit=" + unitName(tunnel),
                        "--description=Molo tunnel " + tunnel,
                        // ssh reports once it is logged in and listening.
                        "--property=Type=notify", "--property=NotifyAccess=all", "--property=TimeoutStartSec=45",
                        // ssh ends with the same error whether it is asked to stop or loses the
                        // connection. Killed, a stop can be told from a failure.
                        "--property=KillSignal=SIGKILL", "--property=SuccessExitStatus=SIGKILL",
                        // One that was up comes back by itself, after a sleep or a
                        // dropped network, less and less eagerly. `molo tunnel run`
                        // ends with this code when trying again makes no sense.
                        "--property=Restart=on-failure",
                        "--property=RestartPreventExitStatus=" + QString::number(Ssh::giveUpCode),
                        "--property=RestartSec=3", "--property=RestartSteps=6", "--property=RestartMaxDelaySec=60",
                        "--property=StartLimitIntervalSec=0",
                        "--property=StandardOutput=null",
                        "--property=StandardError=append:" + Ssh::tunnelFile(tunnel, "log")};
    if (const QString data = qEnvironmentVariable("MOLO_DATA_DIR"); !data.isEmpty())
        command << "--setenv=MOLO_DATA_DIR=" + data;
    if (const QString browser = qEnvironmentVariable("MOLO_BROWSER"); !browser.isEmpty())
        command << "--setenv=MOLO_BROWSER=" + browser;
    command << "--" << m_program << "tunnel" << "run" << tunnel;
    // A failed service stays around under its name until it is let go.
    const QString unit = unitName(tunnel);
    run({"systemctl", "--user", "stop", unit}, [=](int, const QString &) {
        run({"systemctl", "--user", "reset-failed", unit}, [=](int, const QString &) {
            run(command, [=](int code, const QString &output) {
                if (code == 0)
                    emit started(tunnel);
                else
                    emit refused(tunnel, output);
                m_debounce.start();
            });
        });
    });
}

void SystemdUnits::stop(const QString &tunnel) {
    if (!validId(tunnel))
        return;
    run({"systemctl", "--user", "stop", unitName(tunnel)}, [=](int, const QString &) {
        // Also the way to put away one that failed.
        run({"systemctl", "--user", "reset-failed", unitName(tunnel)}, [=](int, const QString &) {
            states.remove(tunnel);
            emit stopped(tunnel);
            m_debounce.start();
        });
    });
}

QString SystemdUnits::lastWords(const QString &tunnel) const {
    return Ssh::lastWords(tunnel);
}
