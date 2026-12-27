#include "cli.h"

#include <QCoreApplication>
#include <QDir>
#include <QFile>
#include <QFileInfo>
#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <QSocketNotifier>
#include <QTimer>
#include <cerrno>
#include <cstdio>
#include <termios.h>
#include <unistd.h>

#include "approve.h"
#include "backend.h"
#include "backup.h"
#include "browse.h"
#include "importer.h"
#include "mcp.h"
#include "secrets.h"
#include "serverstats.h"
#include "ssh.h"
#include "store.h"
#include "translator.h"
#include "traffic.h"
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

// Typed unseen, or a line of what is piped in. Never an argument, which other
// programs and the shell's history could read.
QString askPassword(const char *question) {
    termios before;
    const bool terminal = isatty(STDIN_FILENO) && tcgetattr(STDIN_FILENO, &before) == 0;
    if (terminal) {
        fputs(question, stderr);
        termios silent = before;
        silent.c_lflag &= ~tcflag_t(ECHO);
        tcsetattr(STDIN_FILENO, TCSAFLUSH, &silent);
    }
    QByteArray line;
    for (int c; (c = getchar()) != EOF && c != '\n';)
        line += char(c);
    if (terminal) {
        tcsetattr(STDIN_FILENO, TCSAFLUSH, &before);
        fputc('\n', stderr);
    }
    return QString::fromUtf8(line);
}

int exportTo(const QString &path, bool encrypt) {
    if (QFileInfo::exists(path))
        return fail(path + " already exists");
    QString password;
    if (encrypt) {
        password = askPassword("Password for the export: ");
        if (password.isEmpty())
            return fail("no password given");
        if (isatty(STDIN_FILENO) && askPassword("The same password again: ") != password)
            return fail("the passwords differ");
    }
    Backup backup;
    QString error;
    if (!Backup::collect(Store::defaultDirectory(), Keyring::desktop(), &backup, &error))
        return fail(error);
    const QByteArray contents = backup.pack(password, &error);
    if (contents.isEmpty() || !Backup::write(path, contents, &error))
        return fail(error);
    printf("Hosts: %d\nTunnels: %d\nPasswords: %d\n", int(backup.store.hosts.size()), int(backup.store.tunnels.size()),
           int(backup.passwords.size()));
    if (!encrypt && !backup.passwords.isEmpty())
        fputs("The passwords can be read by whoever gets the file. --encrypt asks for one to protect it.\n", stderr);
    return 0;
}

int importExport(const QString &path, bool replace) {
    QByteArray contents;
    QString error;
    Backup backup;
    if (!Backup::read(path, &contents, &error))
        return fail(error);
    Backup::Result result = Backup::unpack(contents, {}, &backup, &error);
    if (result == Backup::Locked)
        result = Backup::unpack(contents, askPassword("Password of the export: "), &backup, &error);
    if (result == Backup::Locked)
        return fail("the password is wrong, or the file is damaged");
    Backup::Outcome outcome;
    if (result == Backup::Failed || !backup.mergeInto(Store::defaultDirectory(), Keyring::desktop(), replace, &outcome, &error))
        return fail(error);
    printf("Added: %d\nReplaced: %d\nKept as they were: %d\n", outcome.added, outcome.replaced, outcome.kept);
    if (outcome.skipped > 0)
        printf("Left out, because they make no sense: %d\n", outcome.skipped);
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

int serveMcp(QCoreApplication &app) {
    Backend backend;
    const QString program = QCoreApplication::applicationFilePath();
    SystemdUnits units(program);
    Tunnels tunnels(&backend, &units);
    Mcp mcp(&backend, &tunnels, program, askInWindow(program));
    QObject::connect(&mcp, &Mcp::reply, &app, [](const QByteArray &line) {
        fwrite(line.constData(), 1, size_t(line.size()), stdout);
        fputc('\n', stdout);
        fflush(stdout);
    });
    QByteArray buffer;
    QSocketNotifier in(STDIN_FILENO, QSocketNotifier::Read);
    in.setEnabled(false);
    bool over = false;
    QObject::connect(&in, &QSocketNotifier::activated, &app, [&] {
        char bytes[65536];
        const ssize_t got = read(STDIN_FILENO, bytes, sizeof bytes);
        // The client is gone, and what it asked for with it.
        if (got == 0 || (got < 0 && errno != EINTR && errno != EAGAIN) || buffer.size() > 16 * 1024 * 1024) {
            over = true;
            in.setEnabled(false);
            app.quit();
            return;
        }
        buffer += QByteArray(bytes, qMax<ssize_t>(got, 0));
        for (qsizetype end; (end = buffer.indexOf('\n')) >= 0;) {
            const QByteArray line = buffer.left(end);
            buffer.remove(0, end + 1);
            mcp.handle(line);
        }
    });
    // Which tunnels are on is only known once systemd has answered.
    const auto begin = [&] {
        if (!over)
            in.setEnabled(true);
    };
    QObject::connect(&units, &TunnelUnits::changed, &app, begin);
    QTimer::singleShot(2000, &app, begin);
    return app.exec();
}

// Clients may start it with next to nothing in the environment, but it has to
// find the desktop to ask on.
void findDesktop() {
    if (!qEnvironmentVariableIsSet("XDG_RUNTIME_DIR"))
        if (const QString runtime = "/run/user/" + QString::number(getuid()); QFileInfo(runtime).isDir())
            qputenv("XDG_RUNTIME_DIR", runtime.toLocal8Bit());
    if (!qEnvironmentVariableIsSet("WAYLAND_DISPLAY") && !qEnvironmentVariableIsSet("DISPLAY")) {
        const QStringList found = QDir(qEnvironmentVariable("XDG_RUNTIME_DIR")).entryList({"wayland-?"}, QDir::System);
        if (!found.isEmpty())
            qputenv("WAYLAND_DISPLAY", found.first().toLocal8Bit());
    }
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

    if (command == "mcp")
        findDesktop();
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
    if (command == "exec" && argc == 4)
        return Ssh::runCommand(QString::fromLocal8Bit(argv[2]), QString::fromLocal8Bit(argv[3]), QCoreApplication::applicationFilePath());
    if (command == "stats" && argc == 3)
        return Ssh::runStats(QString::fromLocal8Bit(argv[2]), ServerStats::script(), QCoreApplication::applicationFilePath());
    if (command == "traffic" && argc == 4)
        return Traffic::run(QString::fromLocal8Bit(argv[2]), QString::fromLocal8Bit(argv[3]));
    if (command == "mcp" && argc == 2)
        return serveMcp(app);
    if (command == "watch" && argc == 2)
        return watch(app);
    if (command == "import" && argc == 3 && QFileInfo(QString::fromLocal8Bit(argv[2])).isDir())
        return importTermius(QString::fromLocal8Bit(argv[2]));
    const bool replace = argc == 4 && qstrcmp(argv[3], "--replace") == 0;
    if (command == "import" && (argc == 3 || replace))
        return importExport(QString::fromLocal8Bit(argv[2]), replace);
    const bool encrypt = argc == 4 && qstrcmp(argv[3], "--encrypt") == 0;
    if (command == "export" && (argc == 3 || encrypt))
        return exportTo(QString::fromLocal8Bit(argv[2]), encrypt);
    if (command == "--version") {
        puts("molo " MOLO_VERSION);
        return 0;
    }
    const bool help = command == "--help";
    fputs("Usage:\n"
          "  molo                  open the window\n"
          "  molo open [<id>]      the same, with a host, in the window that is already open\n"
          "  molo connect <id>     connect to a host in this terminal\n"
          "  molo tunnel start|stop <id>\n"
          "  molo watch            hosts and tunnels as JSON, a line for every change\n"
          "  molo mcp              a Model Context Protocol server on stdin and stdout, for AI\n"
          "  molo export <file> [--encrypt]\n"
          "                        hosts, tunnels and passwords into one file\n"
          "  molo import <file> [--replace]\n"
          "                        such a file back in, over what is here with --replace\n"
          "  molo import <folder>  import a decrypted Termius export\n",
          help ? stdout : stderr);
    return help ? 0 : 1;
}
