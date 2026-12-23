#include "cli.h"

#include <QCoreApplication>
#include <QFile>
#include <cstdio>

#include "importer.h"
#include "secrets.h"
#include "ssh.h"
#include "store.h"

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

} // namespace

int runCommand(int argc, char *argv[]) {
    const QByteArray command = argc > 1 ? argv[1] : "";
    const bool askpass = Ssh::isAskpass() && command != "connect";
    if (argc < 2 && !askpass)
        return -1;

    QCoreApplication app(argc, argv);
    if (askpass)
        return Ssh::askpass(QString::fromLocal8Bit(command));
    if (command == "connect" && argc == 3)
        return Ssh::connect(QString::fromLocal8Bit(argv[2]), QCoreApplication::applicationFilePath());
    if (command == "import" && argc == 3)
        return importTermius(QString::fromLocal8Bit(argv[2]));
    if (command == "--version") {
        puts("molo 0.1.0");
        return 0;
    }
    const bool help = command == "--help";
    fputs("Usage:\n"
          "  molo                  open the window\n"
          "  molo connect <id>     connect to a host in this terminal\n"
          "  molo import <folder>  import a decrypted Termius export\n",
          help ? stdout : stderr);
    return help ? 0 : 1;
}
