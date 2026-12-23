#pragma once

#include <QJsonObject>
#include <QList>
#include <QString>

struct Host {
    QString id;
    QString label;
    QString address;
    int port = 22;
    QString username;
    // Names the password in the keyring; several hosts may share one.
    QString identity;
    // Whether AI may use it, through `molo mcp`.
    bool ai = false;
    // The folder it is sorted into in the list; empty for none. There is no
    // list of folders: one is there as long as a host is in it.
    QString folder = {};

    // Termius lets a host go without a name.
    QString name() const { return label.isEmpty() ? address : label; }
};

struct Tunnel {
    QString id;
    QString label;
    QString host;
    bool remote = false;
    QString bindAddress;
    int bindPort = 0;
    QString targetAddress;
    int targetPort = 0;
    // The direction was guessed from the export and nobody has confirmed it.
    bool unverified = false;
    // Whether what it leads to opens in the browser once it is on.
    bool browser = true;
};

// Everything Molo knows apart from passwords, which live in the keyring.
struct Store {
    QList<Host> hosts;
    QList<Tunnel> tunnels;

    const Host *host(const QString &id) const;

    // MOLO_DATA_DIR, or ~/.local/share/molo.
    static QString defaultDirectory();
    static QString file(const QString &directory) { return directory + "/hosts.json"; }

    // A missing file is an empty store; a damaged one is an error, so it is
    // never mistaken for "no hosts" and written over.
    static bool load(const QString &directory, Store *store, QString *error);
    bool save(const QString &directory, QString *error) const;

    // A folder's name on one line, without what can't be seen.
    static QString folderName(const QString &typed);

    static Store fromJson(const QJsonObject &json);
    QJsonObject toJson() const;
};
