#pragma once

#include <QByteArray>
#include <QCoreApplication>
#include <QHash>
#include <QString>
#include <QStringList>

#include "secrets.h"
#include "store.h"

// Molo's own export: hosts, tunnels, their passwords and the keys of known
// servers in one JSON file, as it is or encrypted with a password.
class Backup {
    Q_DECLARE_TR_FUNCTIONS(Backup)

public:
    enum Result { Opened, Locked, Failed };
    struct Outcome {
        int added = 0, replaced = 0, kept = 0;
        // Hosts and tunnels that make no sense, such as one with no address.
        int skipped = 0;
        QStringList replacedTunnels;
    };

    Store store;
    // Identity to password.
    QHash<QString, QString> passwords;
    QByteArray knownHosts;

    // Everything there is in the directory and the keyring.
    static bool collect(const QString &directory, const Keyring &keyring, Backup *backup, QString *error);

    // The contents of the file, in the open when the password is empty.
    QByteArray pack(const QString &password, QString *error) const;
    // Locked when the contents are encrypted and the password isn't the one.
    static Result unpack(const QByteArray &contents, const QString &password, Backup *backup, QString *error);

    // The file is for its owner alone, encrypted or not.
    static bool write(const QString &path, const QByteArray &contents, QString *error);
    static bool read(const QString &path, QByteArray *contents, QString *error);

    // How many of the hosts and tunnels the store has already.
    int knownTo(const Store &there) const;
    // Adds what isn't there yet. What is there stays as it is, or is replaced
    // when asked to; nothing is ever removed.
    bool mergeInto(const QString &directory, const Keyring &keyring, bool replace, Outcome *outcome, QString *error) const;
};
