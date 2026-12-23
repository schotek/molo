#pragma once

#include <QString>
#include <functional>

// Passwords in the desktop's keyring (Secret Service), one per identity.
namespace Secrets {
bool store(const QString &identity, const QString &label, const QString &password, QString *error);
// Empty when there is none.
QString lookup(const QString &identity, QString *error);
// Having nothing to remove is not an error.
bool clear(const QString &identity, QString *error);
} // namespace Secrets

// Where passwords go. Tests put a map here instead of the real keyring.
struct Keyring {
    std::function<bool(const QString &identity, const QString &label, const QString &password, QString *error)> store;
    std::function<bool(const QString &identity, QString *error)> clear;
    std::function<QString(const QString &identity, QString *error)> lookup;

    static Keyring desktop();
};
