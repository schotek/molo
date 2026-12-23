#pragma once

#include <QString>

// Passwords in the desktop's keyring (Secret Service), one per identity.
namespace Secrets {
bool store(const QString &identity, const QString &label, const QString &password, QString *error);
// Empty when there is none.
QString lookup(const QString &identity, QString *error);
// Having nothing to remove is not an error.
bool clear(const QString &identity, QString *error);
} // namespace Secrets
