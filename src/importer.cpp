#include "importer.h"

#include <QFile>
#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>

namespace {

bool readObject(const QString &path, QJsonObject *object, QString *error) {
    QFile file(path);
    if (!file.open(QIODevice::ReadOnly)) {
        *error = path + ": " + file.errorString();
        return false;
    }
    const QJsonDocument document = QJsonDocument::fromJson(file.readAll());
    if (!document.isObject()) {
        *error = path + ": not a JSON object";
        return false;
    }
    *object = document.object();
    return true;
}

// local_id is a number in the export; ids are strings everywhere in Molo.
QString localId(const QJsonValue &record) {
    const QJsonValue id = record.toObject().value("local_id");
    return id.isDouble() ? QString::number(id.toInteger()) : QString();
}

QHash<QString, QJsonObject> byLocalId(const QJsonValue &records) {
    QHash<QString, QJsonObject> found;
    for (const QJsonValue &record : records.toArray())
        found.insert(localId(record), record.toObject());
    return found;
}

} // namespace

bool TermiusImport::read(const QString &directory, TermiusImport *result, QString *error) {
    *result = {};
    QJsonObject data, secrets;
    if (!readObject(directory + "/termius.json", &data, error) || !readObject(directory + "/secrets.json", &secrets, error))
        return false;

    const auto configs = byLocalId(data["ssh_configs"]);
    const auto identities = byLocalId(data["ssh_identities"]);
    QStringList skipped;

    for (const QJsonValue &value : data["hosts"].toArray()) {
        const QJsonObject record = value.toObject();
        Host host;
        host.id = localId(record);
        host.label = record["label"].toString().trimmed();
        host.address = record["address"].toString().trimmed();
        const QString config = localId(record["ssh_config"]);
        if (config.isEmpty() || !configs.contains(config)) {
            skipped << host.name();
            continue;
        }
        host.port = configs[config]["port"].toInt(22);
        const QString identity = localId(configs[config]["identity"]);
        if (identities.contains(identity)) {
            host.identity = identity;
            host.username = identities[identity]["username"].toString();
        }
        result->store.hosts << host;
    }

    for (auto it = identities.begin(); it != identities.end(); ++it) {
        const QString key = it.value()["password"].toObject()["secret"].toString();
        const QString password = secrets[key].toString();
        if (!key.isEmpty() && password.isEmpty()) {
            *error = "secrets.json has no password for " + key;
            return false;
        }
        if (!password.isEmpty())
            result->passwords.insert(it.key(), password);
    }

    for (const QJsonValue &value : data["pf_rules"].toArray()) {
        const QJsonObject record = value.toObject();
        Tunnel tunnel;
        tunnel.id = localId(record);
        tunnel.label = record["label"].toString().trimmed();
        tunnel.host = localId(record["host"]);
        tunnel.remote = record["pf_type"].toString() == "Remote Rule";
        tunnel.unverified = tunnel.remote;
        tunnel.bindAddress = record["bound_address"].toString();
        tunnel.bindPort = record["local_port"].toInt();
        tunnel.targetAddress = record["hostname"].toString();
        tunnel.targetPort = record["remote_port"].toInt();
        result->store.tunnels << tunnel;
    }
    result->skipped = skipped.join(", ");
    return true;
}
