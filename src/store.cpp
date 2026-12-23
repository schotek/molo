#include "store.h"

#include <QDir>
#include <QFile>
#include <QJsonArray>
#include <QJsonDocument>
#include <QSaveFile>
#include <QStandardPaths>

const Host *Store::host(const QString &id) const {
    for (const Host &host : hosts)
        if (host.id == id)
            return &host;
    return nullptr;
}

QString Store::defaultDirectory() {
    const QString chosen = qEnvironmentVariable("MOLO_DATA_DIR");
    return chosen.isEmpty() ? QStandardPaths::writableLocation(QStandardPaths::GenericDataLocation) + "/molo" : chosen;
}

bool Store::load(const QString &directory, Store *store, QString *error) {
    *store = {};
    QFile input(file(directory));
    if (!input.exists())
        return true;
    if (!input.open(QIODevice::ReadOnly)) {
        *error = input.errorString();
        return false;
    }
    QJsonParseError parse;
    const QJsonDocument document = QJsonDocument::fromJson(input.readAll(), &parse);
    if (!document.isObject()) {
        *error = parse.error == QJsonParseError::NoError ? QStringLiteral("not a JSON object") : parse.errorString();
        return false;
    }
    *store = fromJson(document.object());
    return true;
}

QString Store::folderName(const QString &typed) {
    QString name = typed.simplified();
    name.removeIf([](QChar c) { return c.category() == QChar::Other_Control || c.category() == QChar::Other_Format; });
    return name.left(100).trimmed();
}

Store Store::fromJson(const QJsonObject &json) {
    Store store;
    for (const QJsonValue &value : json["hosts"].toArray()) {
        const QJsonObject o = value.toObject();
        store.hosts << Host{o["id"].toString(), o["label"].toString(), o["address"].toString(), o["port"].toInt(22),
                             o["username"].toString(), o["identity"].toString(), o["ai"].toBool(),
                             folderName(o["folder"].toString())};
    }
    for (const QJsonValue &value : json["tunnels"].toArray()) {
        const QJsonObject o = value.toObject();
        store.tunnels << Tunnel{o["id"].toString(), o["label"].toString(), o["host"].toString(),
                                 o["remote"].toBool(), o["bindAddress"].toString(), o["bindPort"].toInt(),
                                 o["targetAddress"].toString(), o["targetPort"].toInt(), o["unverified"].toBool(),
                                 o["browser"].toBool(true)};
    }
    return store;
}

QJsonObject Store::toJson() const {
    QJsonArray hostArray;
    for (const Host &h : hosts)
        hostArray << QJsonObject{{"id", h.id}, {"label", h.label}, {"address", h.address}, {"port", h.port},
                                 {"username", h.username}, {"identity", h.identity}, {"ai", h.ai},
                                 {"folder", h.folder}};
    QJsonArray tunnelArray;
    for (const Tunnel &t : tunnels)
        tunnelArray << QJsonObject{{"id", t.id}, {"label", t.label}, {"host", t.host}, {"remote", t.remote},
                                   {"bindAddress", t.bindAddress}, {"bindPort", t.bindPort},
                                   {"targetAddress", t.targetAddress}, {"targetPort", t.targetPort},
                                   {"unverified", t.unverified}, {"browser", t.browser}};
    return {{"version", 1}, {"hosts", hostArray}, {"tunnels", tunnelArray}};
}

bool Store::save(const QString &directory, QString *error) const {
    // Addresses and user names are nobody else's business.
    if (!QDir().mkpath(directory)
        || !QFile::setPermissions(directory, QFile::ReadOwner | QFile::WriteOwner | QFile::ExeOwner)) {
        *error = "cannot create " + directory;
        return false;
    }
    QSaveFile output(file(directory));
    output.setDirectWriteFallback(false);
    const QByteArray json = QJsonDocument(toJson()).toJson();
    if (!output.open(QIODevice::WriteOnly) || output.write(json) != json.size() || !output.commit()) {
        *error = output.errorString();
        return false;
    }
    return true;
}
