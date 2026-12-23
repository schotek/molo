#include "cli.h"

#include <QCoreApplication>
#include <QFile>
#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <cstdio>

#include "backend.h"
#include "browse.h"
#include "importer.h"
#include "secrets.h"
#include "ssh.h"
#include "store.h"
#include "translator.h"
#include "tunnels.h"
#include "tunnelunits.h"

namespace {

int fail(const QString &message) {
    fprintf(stderr, "molo: %s\n", qPrintable(message));
    return 1;
}

int importTermius(const QString &from) {
    const QString directory = Store::defaultDirectory();
    if (QFile::exists(Store::file(directory)))
        return fail(Store::file(directory) + " already exists. Move it away to import again.");

    TermiusImport import;
    QString error;
    if (!TermiusImport::read(from, &import, &error))
        return fail(error);

    // Passwords first: hosts.json marks a finished import, so one that stops
    // halfway can simply be run again.
    for (auto it = import.passwords.begin(); it != import.passwords.end(); ++it)
        if (!Secrets::store(it.key(), "Molo: identity " + it.key(), it.value(), &error))
            return fail("keyring: " + error);
    // Read back, so "stored" means the keyring can hand them out again.
    for (auto it = import.passwords.begin(); it != import.passwords.end(); ++it)
        if (Secrets::lookup(it.key(), &error) != it.value())
            return fail("the keyring did not return the password of identity " + it.key() + ' ' + error);

    // The directory has to exist for the server keys, and saving makes it.
    if (!Store().save(directory, &error))
        return fail(error);
    const QString knownHosts = directory + "/known_hosts";
    if (!QFile::exists(knownHosts) && !QFile::copy(from + "/known_hosts", knownHosts)) {
        QFile::remove(Store::file(directory));
        return fail("cannot copy known_hosts");
    }
    QFile::setPermissions(knownHosts, QFile::ReadOwner | QFile::WriteOwner);
    if (!import.store.save(directory, &error)) {
        QFile::remove(Store::file(directory));
        return fail(error);
    }

    printf("Hosts: %d\nTunnels: %d\nPasswords in the keyring: %d\n", int(import.store.hosts.size()),
           int(import.store.tunnels.size()), int(import.passwords.size()));
    if (!import.skipped.isEmpty())
        printf("Skipped, not SSH: %s\n", qPrintable(import.skipped));
    return 0;
}

// For the bar widget: a line of JSON now, and another whenever something
// changes. It ends when nobody reads it any more.
int watch(QCoreApplication &app) {
    Backend backend;
    SystemdUnits units(QCoreApplication::applicationFilePath());
    Tunnels tunnels(&backend, &units);
    QByteArray last;
    const auto print = [&] {
        if (!units.known)
            return;
        QJsonArray hosts;
        for (const QVariant &host : backend.hosts())
            hosts << QJsonObject::fromVariantMap(host.toMap());
        const QByteArray line = QJsonDocument(QJsonObject{{"hosts", hosts}, {"tunnels", QJsonArray::fromVariantList(tunnels.all())}})
                                    .toJson(QJsonDocument::Compact);
        if (line == last)
            return;
        last = line;
        puts(line.constData());
        fflush(stdout);
    };
    QObject::connect(&tunnels, &Tunnels::changed, &app, print);
    return app.exec();
}

int switchTunnel(QCoreApplication &app, const QString &id, bool on) {
    Translator translator;
    app.installTranslator(&translator);
    Backend backend;
    SystemdUnits units(QCoreApplication::applicationFilePath());
    Tunnels tunnels(&backend, &units);
    int result = 0;
    QObject::connect(&tunnels, &Tunnels::failed, &app, [&](const QString &, const QString &message) {
        result = fail(message);
        app.quit();
    }, Qt::QueuedConnection);
    QObject::connect(&units, &TunnelUnits::started, &app, &QCoreApplication::quit);
    QObject::connect(&units, &TunnelUnits::stopped, &app, &QCoreApplication::quit);
    // Which ports are taken is only known once systemd has answered.
    QObject::connect(&units, &TunnelUnits::changed, &app, [&, asked = false]() mutable {
        if (asked)
            return;
        asked = true;
        if (on && units.states.contains(id) && units.states[id] != "failed")
            app.quit();
        else if (on)
            tunnels.start(id, false);
        else
            tunnels.stop(id);
    }, Qt::QueuedConnection);
    app.exec();
    return result;
}

} // namespace

int runCommand(int argc, char *argv[]) {
    const QByteArray command = argc > 1 ? argv[1] : "";
    // ssh asks with a single argument, and hands what it runs the same environment.
    const bool askpass = Ssh::isAskpass() && argc <= 2;
    if ((argc < 2 || (command == "open" && argc <= 3)) && !askpass)
        return -1;

    QCoreApplication app(argc, argv);
    if (askpass)
        return Ssh::askpass(QString::fromLocal8Bit(command));
    const bool progress = argc == 4 && qstrcmp(argv[3], "--progress") == 0;
    if (command == "connect" && (argc == 3 || progress))
        return Ssh::connect(QString::fromLocal8Bit(argv[2]), QCoreApplication::applicationFilePath(), progress);
    if (command == "sftp" && (argc == 3 || progress))
        return Ssh::runSftp(QString::fromLocal8Bit(argv[2]), QCoreApplication::applicationFilePath(), progress);
    if (command == "tunnel" && argc == 4) {
        const QByteArray what = argv[2];
        const QString id = QString::fromLocal8Bit(argv[3]);
        if (what == "run")
            return Ssh::runTunnel(id, QCoreApplication::applicationFilePath());
        if (what == "opened" && SystemdUnits::validId(id))
            return Browse::opened(id, QCoreApplication::applicationFilePath());
        if (what == "browse")
            return Browse::browse(id);
        if ((what == "start" || what == "stop") && SystemdUnits::validId(id))
            return switchTunnel(app, id, what == "start");
    }
    if (command == "watch" && argc == 2)
        return watch(app);
    if (command == "import" && argc == 3)
        return importTermius(QString::fromLocal8Bit(argv[2]));
    if (command == "--version") {
        puts("molo 0.1.0");
        return 0;
    }
    const bool help = command == "--help";
    fputs("Usage:\n"
          "  molo                  open the window\n"
          "  molo open [<id>]      the same, with a host, in the window that is already open\n"
          "  molo connect <id>     connect to a host in this terminal\n"
          "  molo tunnel start|stop <id>\n"
          "  molo watch            hosts and tunnels as JSON, a line for every change\n"
          "  molo import <folder>  import a decrypted Termius export\n",
          help ? stdout : stderr);
    return help ? 0 : 1;
}
