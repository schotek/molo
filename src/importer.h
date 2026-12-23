#pragma once

#include <QHash>
#include <QString>

#include "store.h"

// Reads the decrypted Termius export: termius.json and, for the passwords,
// secrets.json beside it.
struct TermiusImport {
    Store store;
    // Identity to password. Only ever handed to the keyring.
    QHash<QString, QString> passwords;
    // Hosts with no SSH configuration (telnet only), by name.
    QString skipped;

    static bool read(const QString &directory, TermiusImport *result, QString *error);
};
