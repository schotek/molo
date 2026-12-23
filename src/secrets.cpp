// GLib uses "signals" as a name, which Qt defines as a macro, so it goes first.
#include <libsecret/secret.h>

#include "secrets.h"

namespace {

const SecretSchema *schema() {
    static const SecretSchema schema = {
        "org.molo.Password", SECRET_SCHEMA_NONE, {{"identity", SECRET_SCHEMA_ATTRIBUTE_STRING}, {nullptr, SECRET_SCHEMA_ATTRIBUTE_STRING}},
        0, nullptr, nullptr, nullptr, nullptr, nullptr, nullptr, nullptr};
    return &schema;
}

void take(GError *from, QString *to) {
    if (from) {
        *to = QString::fromUtf8(from->message);
        g_error_free(from);
    }
}

} // namespace

bool Secrets::store(const QString &identity, const QString &label, const QString &password, QString *error) {
    GError *failure = nullptr;
    const bool stored = secret_password_store_sync(schema(), SECRET_COLLECTION_DEFAULT, label.toUtf8().constData(),
                                                   password.toUtf8().constData(), nullptr, &failure, "identity",
                                                   identity.toUtf8().constData(), nullptr);
    take(failure, error);
    return stored;
}

QString Secrets::lookup(const QString &identity, QString *error) {
    GError *failure = nullptr;
    gchar *found = secret_password_lookup_sync(schema(), nullptr, &failure, "identity",
                                               identity.toUtf8().constData(), nullptr);
    take(failure, error);
    const QString password = QString::fromUtf8(found);
    secret_password_free(found);
    return password;
}

bool Secrets::clear(const QString &identity, QString *error) {
    GError *failure = nullptr;
    secret_password_clear_sync(schema(), nullptr, &failure, "identity", identity.toUtf8().constData(), nullptr);
    const bool ok = !failure;
    take(failure, error);
    return ok;
}

Keyring Keyring::desktop() { return {Secrets::store, Secrets::clear, Secrets::lookup}; }
