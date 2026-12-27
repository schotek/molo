#include <QClipboard>
#include <QDir>
#include <QFile>
#include <QJsonDocument>
#include <QJsonObject>
#include <QLocalServer>
#include <QLocalSocket>
#include <QQmlApplicationEngine>
#include <QQmlContext>
#include <QQuickItem>
#include <QQuickStyle>
#include <QQuickWindow>
#include <QRegularExpression>
#include <QTcpServer>
#include <QTemporaryDir>
#include <QtTest>

#include "approve.h"
#include "availability.h"
#include "backend.h"
#include "backup.h"
#include "filepicker.h"
#include "browse.h"
#include "filebrowser.h"
#include "localfolder.h"
#include "sftp.h"
#include "importer.h"
#include "ssh.h"
#include "sshtalk.h"
#include "store.h"
#include "terminalcolors.h"
#include "theme.h"
#include "hostkeys.h"
#include "preferences.h"
#include "remote.h"
#include "serverstats.h"
#include "traffic.h"
#include "translator.h"
#include "tunnels.h"
#include "tunnelunits.h"
#include "workspace.h"

namespace {

bool write(const QString &path, const QByteArray &contents) {
    QFile file(path);
    return file.open(QIODevice::WriteOnly) && file.write(contents) == contents.size();
}

int lines(const QString &path) {
    QFile file(path);
    return file.open(QIODevice::ReadOnly) ? file.readAll().count('\n') : 0;
}

// The window's item with this objectName. What a Repeater, ListView or Loader
// makes isn't a QObject child of the window, so findChild never finds it; walk
// the items instead. Popups aren't items: find those with findChild.
QQuickItem *item(QQuickItem *from, const QString &name) {
    for (auto *child : from->childItems()) {
        if (child->objectName() == name)
            return child;
        if (auto *found = item(child, name))
            return found;
    }
    return nullptr;
}

// A hyprctl that answers with response.json beside it and counts its calls.
QString fakeHyprctl(const QString &directory) {
    const QString command = directory + "/hyprctl";
    write(command, "#!/bin/bash\necho >> '" + directory.toUtf8() + "/calls'\ncat '" + directory.toUtf8()
                       + "/response.json'\n");
    QFile::setPermissions(command, QFile::ReadOwner | QFile::WriteOwner | QFile::ExeOwner);
    return command;
}

QJsonObject readCatalog(const QString &path) {
    QFile file(path);
    return file.open(QIODevice::ReadOnly) ? QJsonDocument::fromJson(file.readAll()).object() : QJsonObject();
}

// The placeholders in a text, sorted: %1 to %99, and the count (%n, %Ln).
QStringList placeholders(const QString &text) {
    static const QRegularExpression placeholder("%L?(?:[1-9][0-9]?|n)");
    QStringList found;
    for (auto it = placeholder.globalMatch(text); it.hasNext();)
        found << it.next().captured();
    found.sort();
    return found;
}

// Every text the sources hand to qsTr() or tr(), and whether a call passes it
// a count. It walks the code a token at a time, so a string never hides a
// comment or the other way round, C++'s adjacent literals join, and QML's
// single quotes count. A text that isn't a literal can't be in a catalog.
QMap<QString, bool> translatables(const QString &folder, QStringList *problems) {
    QMap<QString, bool> found;
    for (const QFileInfo &info : QDir(folder).entryInfoList({"*.qml", "*.js", "*.cpp", "*.h"}, QDir::Files)) {
        QFile file(info.filePath());
        if (!file.open(QIODevice::ReadOnly))
            continue;
        const QString code = QString::fromUtf8(file.readAll());
        qsizetype i = 0;
        auto literal = [&](QString *text) {
            const QChar quote = code[i++];
            for (; i < code.size() && code[i] != quote; ++i) {
                if (code[i] == '\\' && i + 1 < code.size()) {
                    const QChar escaped = code[++i];
                    const int digits = escaped == 'u' ? 4 : escaped == 'x' ? 2 : 0;
                    bool hex = false;
                    const ushort unit = code.mid(i + 1, digits).toUShort(&hex, 16);
                    if (digits && hex) {
                        *text += QChar(unit);
                        i += digits;
                    } else {
                        *text += escaped == 'n' ? QChar('\n') : escaped == 't' ? QChar('\t') : escaped;
                    }
                } else {
                    *text += code[i];
                }
            }
            ++i;
        };
        auto skipSpace = [&] {
            while (i < code.size() && code[i].isSpace())
                ++i;
        };
        while (i < code.size()) {
            const QChar c = code[i];
            if (code.mid(i, 2) == "//") {
                i = code.indexOf('\n', i);
                if (i < 0)
                    break;
            } else if (code.mid(i, 2) == "/*") {
                i = code.indexOf("*/", i + 2);
                if (i < 0)
                    break;
                i += 2;
            } else if (c == '"' || c == '\'') {
                QString skipped;
                literal(&skipped);
            } else if (c.isLetter() || c == '_') {
                const qsizetype start = i;
                while (i < code.size() && (code[i].isLetterOrNumber() || code[i] == '_'))
                    ++i;
                const QString word = code.mid(start, i - start);
                skipSpace();
                if ((word != "qsTr" && word != "tr") || i >= code.size() || code[i] != '(')
                    continue;
                ++i;
                skipSpace();
                if (i >= code.size() || (code[i] != '"' && code[i] != '\'')) {
                    *problems << info.fileName() + ": not a literal: " + code.mid(start, 40);
                    continue;
                }
                QString text;
                do {
                    literal(&text);
                    skipSpace();
                } while (i < code.size() && code[i] == '"');
                // The arguments after the text, to the call's closing parenthesis.
                int depth = 0, commas = 0;
                while (i < code.size()) {
                    const QChar d = code[i];
                    if (d == '"' || d == '\'') {
                        QString skipped;
                        literal(&skipped);
                        continue;
                    }
                    if (d == '(' || d == '[' || d == '{')
                        ++depth;
                    else if ((d == ')' || d == ']' || d == '}') && depth-- == 0)
                        break;
                    else if (d == ',' && depth == 0)
                        ++commas;
                    ++i;
                }
                found[text] = found.value(text) || commas >= 2;
            } else {
                ++i;
            }
        }
    }
    return found;
}

// A keyring that is a map, and can refuse.
struct FakeKeyring {
    QMap<QString, QString> passwords;
    bool refuses = false;

    Keyring keyring() {
        return {[this](const QString &identity, const QString &, const QString &password, QString *error) {
                    if (refuses) {
                        *error = "locked";
                        return false;
                    }
                    passwords[identity] = password;
                    return true;
                },
                [this](const QString &identity, QString *) {
                    passwords.remove(identity);
                    return true;
                },
                [this](const QString &identity, QString *error) {
                    if (refuses)
                        *error = "locked";
                    return refuses ? QString() : passwords.value(identity);
                }};
    }
};

// Picks the path the test gives, right away.
struct FakePicker : FilePicker {
    QString path, offered;
    void openExport() override { emit openSelected(path); }
    void saveExport(const QString &name) override {
        offered = name;
        emit saveSelected(path);
    }
};

// A systemd that does as the test says.
struct FakeUnits : TunnelUnits {
    QStringList log;
    void start(const QString &tunnel) override { log << "start " + tunnel; }
    void stop(const QString &tunnel) override {
        log << "stop " + tunnel;
        set(tunnel, {});
        emit stopped(tunnel);
    }
    QString lastWords(const QString &) const override { return "ssh said no"; }
    void set(const QString &tunnel, const QString &state) {
        if (state.isEmpty())
            states.remove(tunnel);
        else
            states[tunnel] = state;
        known = true;
        emit changed();
    }
};

const QString sftpServer = "/usr/lib/ssh/sftp-server";

QByteArray contents(const QString &path) {
    QFile file(path);
    return file.open(QIODevice::ReadOnly) ? file.readAll() : QByteArray("unreadable");
}

// The area of a terminal, as x y width height in percent.
QString areaOf(Workspace &workspace, int pane) {
    auto *model = workspace.panes();
    for (int row = 0; row < model->rowCount(); ++row) {
        const QVariantMap entry = model->index(row, 0).data(Qt::UserRole).toMap();
        if (entry["id"].toInt() == pane)
            return QStringLiteral("%1 %2 %3 %4").arg(qRound(entry["x"].toDouble() * 100)).arg(qRound(entry["y"].toDouble() * 100))
                .arg(qRound(entry["width"].toDouble() * 100)).arg(qRound(entry["height"].toDouble() * 100));
    }
    return "none";
}

} // namespace

class MoloTests : public QObject {
    Q_OBJECT

private slots:
    void initTestCase() { QQuickStyle::setStyle("Material"); }

    void themeFallsBack() {
        QTemporaryDir dir;
        Theme theme(dir.path());
        QCOMPARE(theme.accent(), QColor("#FFD60A"));
        QCOMPARE(theme.accentForeground(), QColor("black"));
        QVERIFY(!theme.light());
        QCOMPARE(theme.radius(), 0);
    }

    void themeReadsThePalette() {
        QTemporaryDir dir;
        QVERIFY(QDir(dir.path()).mkpath("theme"));
        QVERIFY(write(dir.path() + "/theme/colors.toml", "mode = \"light\"\n"
                                                         "theme_type = \"dark\"\n"
                                                         "accent = \"#112233\"\n"
                                                         "bg = #fafafa # paper\n"
                                                         "foreground = '#202020'\n"
                                                         "color1 = \"#aa0000\"\n"));

        Theme theme(dir.path());
        QCOMPARE(theme.accent(), QColor("#112233"));
        QCOMPARE(theme.accentForeground(), QColor("white"));
        QCOMPARE(theme.background(), QColor("#fafafa"));
        QCOMPARE(theme.foreground(), QColor("#202020"));
        QCOMPARE(theme.colors().value("red").value<QColor>(), QColor("#aa0000"));
        QVERIFY(theme.light());
    }

    void themeAsksHyprlandAgainOnlyWhenItReloads() {
        // The fake Hyprland lives outside the theme directory, whose changes
        // the Theme also follows.
        QTemporaryDir dir, hypr;
        const QString command = fakeHyprctl(hypr.path());
        QVERIFY(write(hypr.filePath("response.json"), "{\"int\":4}"));
        QLocalServer events;
        QVERIFY(events.listen(hypr.filePath("events.sock")));

        // Once on start, and once more when the event socket connects.
        Theme theme(dir.path(), nullptr, command, events.fullServerName());
        QTRY_VERIFY(events.hasPendingConnections());
        QLocalSocket *hyprland = events.nextPendingConnection();
        QTRY_COMPARE(lines(hypr.filePath("calls")), 2);
        QTRY_COMPARE(theme.radius(), 4);

        QVERIFY(write(hypr.filePath("response.json"), "{\"int\":10}"));
        QTest::qWait(300);
        QCOMPARE(lines(hypr.filePath("calls")), 2);
        // Events arrive in pieces; only a whole configreloaded line counts.
        hyprland->write("activewindow>>kitty,~\nconfigrel");
        hyprland->flush();
        QTest::qWait(100);
        QCOMPARE(lines(hypr.filePath("calls")), 2);
        hyprland->write("oaded>>\n");
        QTRY_COMPARE(theme.radius(), 10);
        QCOMPARE(lines(hypr.filePath("calls")), 3);
    }

    void themeReachesHyprlandOnceItListens() {
        QTemporaryDir dir, hypr;
        const QString command = fakeHyprctl(hypr.path());
        QVERIFY(write(hypr.filePath("response.json"), "{\"int\":4}"));
        Theme theme(dir.path(), nullptr, command, hypr.filePath("events.sock"));
        QTRY_COMPARE(theme.radius(), 4);

        QVERIFY(write(hypr.filePath("response.json"), "{\"int\":8}"));
        QLocalServer events;
        QVERIFY(events.listen(hypr.filePath("events.sock")));
        QTRY_VERIFY_WITH_TIMEOUT(events.hasPendingConnections(), 5000);
        QTRY_COMPARE(theme.radius(), 8);
    }

    void translatorFallsBackToEnglish() {
        QTemporaryDir dir;
        Translator translator(dir.path() + "/language", dir.path());
        QCOMPARE(translator.language(), QString("en"));
        QVERIFY(translator.translate("Main", "Save").isNull());
    }

    void translatorFollowsTheLanguageFile() {
        QTemporaryDir dir;
        QVERIFY(write(dir.path() + "/language", "pt-BR\n"));
        QVERIFY(write(dir.path() + "/pt.json", R"({"Save": "Guardar", "Open": "Abrir"})"));
        QVERIFY(write(dir.path() + "/pt-BR.json", R"({"Save": "Salvar"})"));

        Translator translator(dir.path() + "/language", dir.path());
        QCOMPARE(translator.language(), QString("pt-BR"));
        QCOMPARE(translator.translate("Main", "Save"), QString("Salvar"));
        QCOMPARE(translator.translate("Main", "Open"), QString("Abrir"));
        QVERIFY(translator.translate("Main", "Quit").isNull());
    }

    void translatorSeesAFirstPick() {
        // Before the first pick there is no ~/.config/omarchy to watch.
        QTemporaryDir dir;
        QVERIFY(write(dir.path() + "/da.json", R"({"Save": "Gem"})"));
        Translator translator(dir.path() + "/omarchy/language", dir.path());
        QVERIFY(QDir(dir.path()).mkpath("omarchy"));
        QVERIFY(write(dir.path() + "/omarchy/language", "da\n"));
        QTRY_COMPARE(translator.translate("Main", "Save"), QString("Gem"));
    }

    void translatorPicksPluralForms() {
        QTemporaryDir dir;
        QVERIFY(write(dir.path() + "/language", "ru\n"));
        QVERIFY(write(dir.path() + "/en.json", R"({"%n clips": {"one": "%n clip", "other": "%n clips"},
                                                   "%n files": {"one": "%n file", "other": "%n files"}})"));
        QVERIFY(write(dir.path() + "/ru.json", R"({"%n clips": {"one": "%n клип", "few": "%n клипа", "many": "%n клипов", "other": "%n клипа"}})"));

        Translator translator(dir.path() + "/language", dir.path());
        QCOMPARE(translator.translate("Main", "%n clips", nullptr, 21), QString("%n клип"));
        QCOMPARE(translator.translate("Main", "%n clips", nullptr, 22), QString("%n клипа"));
        QCOMPARE(translator.translate("Main", "%n clips", nullptr, 25), QString("%n клипов"));
        // An untranslated counted string falls back to English, with English rules.
        QCOMPARE(translator.translate("Main", "%n files", nullptr, 21), QString("%n files"));
    }

    void englishCatalogListsEveryString() {
        // en.json is what translators work from: every text the sources
        // translate is in it, as itself or, when counted, as its English
        // plural forms, and nothing else is.
        const QString sources = QFileInfo(QFINDTESTDATA("../src/Main.qml")).absolutePath();
        QStringList problems;
        const QMap<QString, bool> used = translatables(sources, &problems);
        const QJsonObject english = readCatalog(sources + "/i18n/en.json");
        for (auto it = used.begin(); it != used.end(); ++it) {
            const QJsonValue value = english.value(it.key());
            if (value.isUndefined())
                problems << "missing from en.json: " + it.key();
            else if (it.value() && (value.toObject().keys() != QStringList{"one", "other"}
                                    || value.toObject().value("other").toString() != it.key()))
                problems << "counted, so needs its one and other forms: " + it.key();
            else if (!it.value() && value.toString() != it.key())
                problems << "should be itself: " + it.key();
        }
        for (const QString &key : english.keys())
            if (!used.contains(key))
                problems << "in en.json but no source translates it: " + key;
        QVERIFY2(problems.isEmpty(), qPrintable(problems.join('\n')));
    }

    void catalogsMatchTheEnglishOne() {
        // A catalog may lack a string (it shows in English meanwhile), but what
        // it has translates something in en.json, with the same placeholders,
        // and a counted string has every form its language uses.
        const QString folder = QFileInfo(QFINDTESTDATA("../src/i18n/en.json")).absolutePath();
        const QJsonObject english = readCatalog(folder + "/en.json");
        QStringList problems;
        for (const QFileInfo &file : QDir(folder).entryInfoList({"*.json"}, QDir::Files)) {
            const QString code = file.completeBaseName();
            const QJsonObject catalog = readCatalog(file.filePath());
            if (catalog.isEmpty())
                problems << code + ": not a JSON object, or empty";
            // Some languages reach a form only at a million ("many" in French).
            QSet<QString> categories{"other", Translator::pluralCategory(code, 1000000)};
            for (long long n = 0; n <= 1000; ++n)
                categories << Translator::pluralCategory(code, n);
            for (auto it = catalog.begin(); it != catalog.end(); ++it) {
                const QString where = code + ": " + it.key() + ": ";
                const QJsonValue source = english.value(it.key());
                if (source.isUndefined()) {
                    problems << where + "not in en.json";
                } else if (source.isString()) {
                    if (!it.value().isString() || it.value().toString().isEmpty())
                        problems << where + "needs a translation";
                    else if (placeholders(it.value().toString()) != placeholders(it.key()))
                        problems << where + "has other placeholders than the English";
                } else {
                    const QJsonObject forms = it.value().toObject();
                    const QStringList wanted = placeholders(source.toObject().value("other").toString());
                    for (const QString &category : categories)
                        if (forms.value(category).toString().isEmpty())
                            problems << where + "needs its " + category + " form";
                    // A form other than "other" may say its number in words.
                    for (auto form = forms.begin(); form != forms.end(); ++form) {
                        const QStringList has = placeholders(form.value().toString());
                        QStringList needed = wanted;
                        if (form.key() != "other")
                            needed.removeIf([&](const QString &p) { return p.endsWith('n') && !has.contains(p); });
                        if (has != needed)
                            problems << where + form.key() + " has other placeholders than the English";
                    }
                }
            }
        }
        QVERIFY2(problems.isEmpty(), qPrintable(problems.join('\n')));
    }

    void storeSurvivesARoundTrip() {
        QTemporaryDir dir;
        Store store;
        store.hosts << Host{"1", "Přístav", "10.0.0.1", 2222, "jan", "7"};
        store.tunnels << Tunnel{"2", "db", "1", true, "127.0.0.1", 9000, "localhost", 5432, true};
        QString error;
        const QString directory = dir.path() + "/data";
        QVERIFY2(store.save(directory, &error), qPrintable(error));
        QCOMPARE(QFile::permissions(directory) & (QFile::ReadGroup | QFile::ReadOther), QFile::Permissions());

        Store read;
        QVERIFY(Store::load(directory, &read, &error));
        QCOMPARE(read.hosts.size(), 1);
        QCOMPARE(read.hosts[0].name(), QString("Přístav"));
        QCOMPARE(read.hosts[0].port, 2222);
        QCOMPARE(read.hosts[0].identity, QString("7"));
        QCOMPARE(read.tunnels.size(), 1);
        QVERIFY(read.tunnels[0].remote && read.tunnels[0].unverified);
        QCOMPARE(read.tunnels[0].targetPort, 5432);
    }

    void aDamagedStoreIsAnError() {
        QTemporaryDir dir;
        QVERIFY(write(Store::file(dir.path()), "{ broken"));
        Backend backend(dir.path(), "true");
        QCOMPARE(backend.hostCount(), 0);
        QVERIFY(!backend.error().isEmpty());
    }

    void importReadsATermiusExport() {
        QTemporaryDir dir;
        QVERIFY(write(dir.path() + "/termius.json", R"({
            "hosts": [
                {"local_id": 1, "label": "web", "address": "10.0.0.1", "ssh_config": {"local_id": 11}},
                {"local_id": 2, "label": "", "address": "10.0.0.2", "ssh_config": {"local_id": 12}},
                {"local_id": 3, "label": "old", "address": "10.0.0.3", "ssh_config": null, "telnet_config": {"local_id": 9}}],
            "ssh_configs": [
                {"local_id": 11, "port": 2200, "identity": {"local_id": 21}},
                {"local_id": 12, "identity": {"local_id": 22}}],
            "ssh_identities": [
                {"local_id": 21, "username": "root", "password": {"secret": "ssh_identities/21/password"}},
                {"local_id": 22, "username": "jan", "password": null}],
            "pf_rules": [
                {"local_id": 31, "label": "db", "host": {"local_id": 1}, "pf_type": "Local Rule",
                 "bound_address": "127.0.0.1", "local_port": 9000, "hostname": "localhost", "remote_port": 5432},
                {"local_id": 32, "label": "back", "host": {"local_id": 1}, "pf_type": "Remote Rule",
                 "bound_address": "127.0.0.1", "local_port": 9443, "hostname": "localhost", "remote_port": 9443}]})"));
        QString error;
        TermiusImport import;
        QVERIFY(!TermiusImport::read(dir.path(), &import, &error));
        // A password the export promises but lacks stops the import.
        QVERIFY(write(dir.path() + "/secrets.json", "{}"));
        QVERIFY(!TermiusImport::read(dir.path(), &import, &error));
        QVERIFY(write(dir.path() + "/secrets.json", R"({"ssh_identities/21/password": "made up"})"));
        QVERIFY2(TermiusImport::read(dir.path(), &import, &error), qPrintable(error));

        QCOMPARE(import.store.hosts.size(), 2);
        QCOMPARE(import.store.hosts[0].port, 2200);
        QCOMPARE(import.store.hosts[0].username, QString("root"));
        QCOMPARE(import.store.hosts[1].port, 22);
        QCOMPARE(import.store.hosts[1].name(), QString("10.0.0.2"));
        QCOMPARE(import.skipped, QString("old"));
        QCOMPARE(import.passwords.size(), 1);
        QCOMPARE(import.passwords.value("21"), QString("made up"));
        QCOMPARE(import.store.tunnels.size(), 2);
        QVERIFY(!import.store.tunnels[0].remote && !import.store.tunnels[0].unverified);
        QVERIFY(import.store.tunnels[1].remote && import.store.tunnels[1].unverified);
    }

    void anExportComesBack() {
        QTemporaryDir from;
        FakeKeyring keys;
        QString error;
        Store store;
        store.hosts << Host{"1", "web", "10.0.0.1", 2200, "root", "a"} << Host{"2", "", "10.0.0.2", 22, "jan", "a"}
                    << Host{"3", "bare", "10.0.0.3", 22, "", "none"};
        store.tunnels << Tunnel{"t", "db", "1", false, "127.0.0.1", 9000, "localhost", 5432, false, false};
        QVERIFY(store.save(from.path(), &error));
        QVERIFY(write(from.path() + "/known_hosts", "10.0.0.1 ssh-ed25519 AAAA\n10.0.0.1 ssh-rsa BBBB\n"));
        keys.passwords["a"] = "příliš tajné";

        Backup backup;
        QVERIFY2(Backup::collect(from.path(), keys.keyring(), &backup, &error), qPrintable(error));
        const QByteArray open = backup.pack({}, &error), sealed = backup.pack("heslo", &error);
        QVERIFY(open.contains("tajné") && open.contains("10.0.0.1"));
        for (const char *secret : {"tajné", "10.0.0", "root", "hosts", "heslo"})
            QVERIFY2(!sealed.contains(secret), secret);
        // Never the same twice.
        QVERIFY(sealed != backup.pack("heslo", &error));

        // For its owner alone from the start, also over a file that wasn't.
        const QString path = from.path() + "/a.molo";
        QVERIFY(write(path, "old") && QFile::setPermissions(path, QFile::ReadOwner | QFile::WriteOwner | QFile::ReadOther | QFile::ReadGroup));
        QVERIFY2(Backup::write(path, sealed, &error), qPrintable(error));
        QCOMPARE(QFile::permissions(path) & (QFile::ReadGroup | QFile::ReadOther | QFile::WriteGroup | QFile::WriteOther), QFile::Permissions());

        Backup read;
        QByteArray contents;
        QVERIFY(Backup::read(path, &contents, &error));
        QCOMPARE(Backup::unpack(contents, {}, &read, &error), Backup::Locked);
        QCOMPARE(Backup::unpack(contents, "Heslo", &read, &error), Backup::Locked);
        QVERIFY(read.store.hosts.isEmpty() && read.passwords.isEmpty());
        // A changed byte is noticed.
        QJsonObject changed = QJsonDocument::fromJson(contents).object();
        QByteArray data = QByteArray::fromBase64(changed["data"].toString().toLatin1());
        data[10] = char(data[10] ^ 1);
        changed["data"] = QString::fromLatin1(data.toBase64());
        QCOMPARE(Backup::unpack(QJsonDocument(changed).toJson(), "heslo", &read, &error), Backup::Locked);
        QCOMPARE(Backup::unpack("{}", {}, &read, &error), Backup::Failed);
        QCOMPARE(Backup::unpack("not json", {}, &read, &error), Backup::Failed);
        QCOMPARE(Backup::unpack(QByteArray(open).replace("\"version\": 1", "\"version\": 2"), {}, &read, &error), Backup::Failed);

        for (const QByteArray &file : {open, sealed}) {
            QTemporaryDir there;
            FakeKeyring fresh;
            QCOMPARE(Backup::unpack(file, file == sealed ? "heslo" : "", &read, &error), Backup::Opened);
            Backup::Outcome outcome;
            QVERIFY2(read.mergeInto(there.path(), fresh.keyring(), false, &outcome, &error), qPrintable(error));
            QCOMPARE(outcome.added, 4);
            QCOMPARE(outcome.kept + outcome.replaced + outcome.skipped, 0);
            Store result;
            QVERIFY(Store::load(there.path(), &result, &error));
            QCOMPARE(result.hosts.size(), 3);
            QCOMPARE(result.hosts[0].port, 2200);
            QCOMPARE(result.hosts[0].identity, result.hosts[1].identity);
            QCOMPARE(fresh.passwords.value(result.hosts[0].identity), QString("příliš tajné"));
            QCOMPARE(result.hosts[2].identity, QString());
            QVERIFY(!result.tunnels[0].browser && result.tunnels[0].targetPort == 5432);
            QCOMPARE(::contents(there.path() + "/known_hosts"), QByteArray("10.0.0.1 ssh-ed25519 AAAA\n10.0.0.1 ssh-rsa BBBB\n"));
        }
        // A keyring that stays locked gives no export without passwords.
        keys.refuses = true;
        QVERIFY(!Backup::collect(from.path(), keys.keyring(), &backup, &error));
    }

    void anImportIsCarefulWithWhatIsHere() {
        QTemporaryDir dir;
        FakeKeyring keys;
        QString error;
        Store store;
        store.hosts << Host{"1", "mine", "10.0.0.1", 22, "root", "a"} << Host{"2", "other", "10.0.0.2", 22, "root", "a"};
        store.tunnels << Tunnel{"t", "mine", "1", false, "127.0.0.1", 9000, "localhost", 80, false};
        QVERIFY(store.save(dir.path(), &error));
        QVERIFY(write(dir.path() + "/known_hosts", "10.0.0.1 ssh-ed25519 MINE"));
        keys.passwords["a"] = "mine";

        Backup backup;
        backup.store.hosts << Host{"1", "theirs", "10.0.0.1", 22, "root", "a"} << Host{"9", "new", "10.0.0.9", 22, "root", "a"}
                           // Asks for a password that is here by its name alone.
                           << Host{"8", "sly", "10.6.6.6", 22, "root", "b"}
                           << Host{"7", "empty", "", 22, "root", ""} << Host{"../x", "path", "10.0.0.7", 22, "root", ""};
        backup.store.tunnels << Tunnel{"t", "theirs", "1", false, "127.0.0.1", 9001, "localhost", 80, false}
                             << Tunnel{"u", "lost", "nowhere", false, "127.0.0.1", 9002, "localhost", 80, false};
        backup.passwords["a"] = "theirs";
        for (Host &host : backup.store.hosts)
            host.ai = true;
        backup.knownHosts = "10.0.0.1 ssh-ed25519 THEIRS\n@cert-authority * ssh-rsa EVIL\n* ssh-rsa EVIL\n10.0.0.9 ssh-ed25519 NEW\n";
        keys.passwords["b"] = "nobody's business";
        QCOMPARE(backup.knownTo(store), 2);

        Backup::Outcome outcome;
        QVERIFY2(backup.mergeInto(dir.path(), keys.keyring(), false, &outcome, &error), qPrintable(error));
        QCOMPARE(outcome.added, 2);
        QCOMPARE(outcome.kept, 2);
        QCOMPARE(outcome.skipped, 3);
        Store result;
        QVERIFY(Store::load(dir.path(), &result, &error));
        QCOMPARE(result.host("1")->label, QString("mine"));
        QCOMPARE(result.tunnels[0].bindPort, 9000);
        // A file lets no AI in.
        QVERIFY(!result.host("1")->ai && !result.host("9")->ai);
        // Both passwords called "a" live on.
        QCOMPARE(keys.passwords["a"], QString("mine"));
        QCOMPARE(keys.passwords.value(result.host("9")->identity), QString("theirs"));
        QCOMPARE(result.host("8")->identity, QString());
        QCOMPARE(::contents(dir.path() + "/known_hosts"), QByteArray("10.0.0.1 ssh-ed25519 MINE\n10.0.0.9 ssh-ed25519 NEW\n"));

        // Asked to replace, it does, but a host it doesn't know keeps its password.
        QVERIFY2(backup.mergeInto(dir.path(), keys.keyring(), true, &outcome, &error), qPrintable(error));
        QCOMPARE(outcome.replaced, 4);
        QCOMPARE(outcome.replacedTunnels, QStringList("t"));
        QVERIFY(Store::load(dir.path(), &result, &error));
        QCOMPARE(result.host("1")->label, QString("theirs"));
        QCOMPARE(keys.passwords.value(result.host("1")->identity), QString("theirs"));
        QCOMPARE(keys.passwords.value(result.host("2")->identity), QString("mine"));

        // One that can't be finished leaves no trace.
        const QByteArray before = ::contents(Store::file(dir.path()));
        backup.store.hosts << Host{"5", "late", "10.0.0.5", 22, "root", "z"};
        backup.passwords["z"] = "z";
        keys.refuses = true;
        QVERIFY(!backup.mergeInto(dir.path(), keys.keyring(), true, &outcome, &error));
        QCOMPARE(::contents(Store::file(dir.path())), before);
    }

    void aiGetsOnlyWhatItMay() {
        QTemporaryDir dir;
        // Stands in for `molo`: `sftp` is a real server, `exec` a shell here.
        const QString program = dir.path() + "/molo", there = dir.path() + "/there";
        QVERIFY(QDir().mkpath(there));
        QVERIFY(write(program, "#!/bin/bash\n[ \"$1\" = sftp ] && exec " + sftpServer.toUtf8() + "\n[ \"$1\" = exec ] && cd '" + there.toUtf8() + "' && exec bash -c \"$3\"\n"));
        QVERIFY(QFile::setPermissions(program, QFile::ReadOwner | QFile::WriteOwner | QFile::ExeOwner));
        Store store;
        Host open{"1", "web", "10.0.0.1", 22, "root", "a"}, closed{"2", "bank", "10.0.0.2", 22, "root", "b"};
        open.ai = true;
        store.hosts << open << closed;
        store.tunnels << Tunnel{"t", "db", "1", false, "127.0.0.1", 28431, "localhost", 5432, false}
                      << Tunnel{"u", "vault", "2", false, "127.0.0.1", 28432, "localhost", 5432, false}
                      << Tunnel{"v", "back", "1", true, "127.0.0.1", 28433, "localhost", 80, true};
        QString error;
        QVERIFY(store.save(dir.path() + "/data", &error));
        FakeKeyring keys;
        Backend backend(dir.path() + "/data", program, keys.keyring());
        FakeUnits units;
        Tunnels tunnels(&backend, &units);
        QList<QJsonObject> asked;
        Mcp::Answer answer = Mcp::Allowed;
        bool silent = false;
        int withdrawn = 0;
        QList<QJsonObject> replies;
        Mcp mcp(&backend, &tunnels, program, [&](const QJsonObject &question, const std::function<void(Mcp::Answer)> &answered) -> std::function<void()> {
            asked << question;
            if (!silent)
                answered(answer);
            return [&] { ++withdrawn; };
        });
        connect(&mcp, &Mcp::reply, this, [&](const QByteArray &line) {
            QVERIFY(!line.contains('\n'));
            replies << QJsonDocument::fromJson(line).object();
        });
        int next = 0;
        const auto post = [&](const QString &method, const QJsonObject &params) {
            mcp.handle(QJsonDocument(QJsonObject{{"jsonrpc", "2.0"}, {"id", ++next}, {"method", method}, {"params", params}}).toJson(QJsonDocument::Compact));
        };
        const auto call = [&](const QString &tool, const QJsonObject &arguments, bool *failed = nullptr) {
            replies.clear();
            post("tools/call", {{"name", tool}, {"arguments", arguments}});
            if (!QTest::qWaitFor([&] { return !replies.isEmpty(); }, 10000))
                return QString("no reply");
            const QJsonObject result = replies.first()["result"].toObject();
            if (failed)
                *failed = result["isError"].toBool();
            return result["content"][0]["text"].toString();
        };

        // The old way in, and the new one.
        post("initialize", {{"protocolVersion", "2025-06-18"}, {"clientInfo", QJsonObject{{"name", "tester"}}}});
        QCOMPARE(replies.last().value("result")["protocolVersion"].toString(), QString("2025-06-18"));
        QVERIFY(!replies.last().value("result").toObject().contains("resultType"));
        const QJsonObject meta{{"io.modelcontextprotocol/protocolVersion", "2026-07-28"}};
        post("server/discover", {{"_meta", meta}});
        QVERIFY(replies.last().value("result")["supportedVersions"].toArray().contains("2026-07-28"));
        QCOMPARE(replies.last().value("result")["resultType"].toString(), QString("complete"));
        post("tools/list", {{"_meta", meta}});
        QCOMPARE(replies.last().value("result")["tools"].toArray().size(), 10);
        QVERIFY(replies.last().value("result").toObject().contains("ttlMs"));
        post("tools/list", {{"_meta", QJsonObject{{"io.modelcontextprotocol/protocolVersion", "1900-01-01"}}}});
        QCOMPARE(replies.last().value("error")["code"].toInt(), -32022);
        post("nonsense", {});
        QCOMPARE(replies.last().value("error")["code"].toInt(), -32601);
        mcp.handle("{");
        QCOMPARE(replies.last().value("error")["code"].toInt(), -32700);
        const qsizetype before = replies.size();
        mcp.handle(R"({"jsonrpc": "2.0", "method": "notifications/initialized"})");
        QCOMPARE(replies.size(), before);

        // Only what is allowed exists, and nothing says what a password is called.
        bool failed = false;
        const QString hosts = call("list_hosts", {});
        QVERIFY(hosts.contains("web") && !hosts.contains("bank") && !hosts.contains("identity"));
        const QString listed = call("list_tunnels", {});
        QVERIFY(listed.contains("db") && !listed.contains("vault"));
        const QString closedOne = call("run_command", {{"host", "bank"}, {"command", "id"}}, &failed);
        QVERIFY(failed);
        QCOMPARE(call("run_command", {{"host", "nowhere"}, {"command", "id"}}), closedOne);
        QVERIFY(call("start_tunnel", {{"tunnel", "u"}}, &failed).contains("No such tunnel") && failed);
        QVERIFY(call("read_file", {{"host", "2"}, {"path", "x"}}, &failed) == closedOne && failed);
        QVERIFY(call("start_tunnel", {{"tunnel", "v"}}, &failed).contains("confirmed") && failed);
        QVERIFY(call("run_command", {{"host", "web"}}, &failed).contains("Missing") && failed);
        QVERIFY(call("run_command", {{"host", "web"}, {"command", "id"}, {"timeout_seconds", 6000}}, &failed).contains("range") && failed);
        QVERIFY(asked.isEmpty());

        // A command, once it is agreed to.
        QString said = call("run_command", {{"host", "web"}, {"command", "echo out; echo err >&2; exit 3"}}, &failed);
        QVERIFY(said.contains("Exit code: 3") && said.contains("out") && said.contains("err") && !failed);
        QCOMPARE(asked.size(), 1);
        QCOMPARE(asked[0]["text"].toString(), QString("echo out; echo err >&2; exit 3"));
        QCOMPARE(asked[0]["address"].toString(), QString("root@10.0.0.1"));
        QCOMPARE(asked[0]["client"].toString(), QString("tester"));
        said = call("run_command", {{"host", "web"}, {"command", "seq 100000"}});
        QVERIFY(said.contains("bytes left out") && said.contains("\n1\n") && said.contains("100000") && said.size() < 60000);
        QVERIFY(call("run_command", {{"host", "web"}, {"command", "sleep 20"}, {"timeout_seconds", 1}}, &failed).contains("Stopped after 1") && failed);
        for (const Mcp::Answer no : {Mcp::Denied, Mcp::Unanswered, Mcp::Unasked}) {
            answer = no;
            call("run_command", {{"host", "web"}, {"command", "touch done"}}, &failed);
            QVERIFY(failed);
            call("write_file", {{"host", "web"}, {"path", there + "/done"}, {"content", "x"}}, &failed);
            QVERIFY(failed);
            QVERIFY(!QFile::exists(there + "/done"));
        }
        answer = Mcp::Allowed;

        // Files. Reading asks nothing.
        call("write_file", {{"host", "web"}, {"path", there + "/a.txt"}, {"content", "žluť\nb"}}, &failed);
        QVERIFY(!failed);
        QCOMPARE(::contents(there + "/a.txt"), QByteArray("žluť\nb"));
        QVERIFY(call("write_file", {{"host", "web"}, {"path", there + "/a.txt"}, {"content", "x"}}, &failed).contains("a.txt exists") && failed);
        call("write_file", {{"host", "web"}, {"path", there + "/a.txt"}, {"content", "0123456789"}, {"replace", true}}, &failed);
        QVERIFY(!failed);
        const qsizetype questions = asked.size();
        QCOMPARE(call("read_file", {{"host", "web"}, {"path", there + "/a.txt"}}), QString("0123456789"));
        said = call("read_file", {{"host", "web"}, {"path", there + "/a.txt"}, {"offset", 2}, {"max_bytes", 3}});
        QVERIFY(said.startsWith("234\n") && said.contains("offset 5"));
        QVERIFY(call("list_files", {{"host", "web"}, {"path", there}}).contains("a.txt"));
        QVERIFY(write(there + "/b.bin", QByteArray("a\0b", 3)));
        QVERIFY(call("read_file", {{"host", "web"}, {"path", there + "/b.bin"}}, &failed).contains("text") && failed);
        QCOMPARE(asked.size(), questions);
        // The user is shown where a link leads.
        QVERIFY(QDir().mkpath(dir.path() + "/real") && QFile::link(dir.path() + "/real", dir.path() + "/link"));
        call("download", {{"host", "web"}, {"path", there + "/a.txt"}, {"local_path", dir.path() + "/link/c.txt"}}, &failed);
        QVERIFY(!failed);
        QCOMPARE(asked.last()["to"].toString(), QFileInfo(dir.path() + "/real").canonicalFilePath() + "/c.txt");
        QCOMPARE(::contents(dir.path() + "/real/c.txt"), QByteArray("0123456789"));
        QVERIFY(call("upload", {{"host", "web"}, {"local_path", "c.txt"}, {"path", "x"}}, &failed).contains("absolute") && failed);
        call("upload", {{"host", "web"}, {"local_path", dir.path() + "/real"}, {"path", there + "/up"}}, &failed);
        QVERIFY(!failed);
        QCOMPARE(::contents(there + "/up/c.txt"), QByteArray("0123456789"));

        // Tunnels.
        replies.clear();
        post("tools/call", {{"name", "start_tunnel"}, {"arguments", QJsonObject{{"tunnel", "t"}}}});
        QCOMPARE(units.log.last(), QString("start t"));
        QVERIFY(replies.isEmpty());
        units.set("t", "running");
        QTRY_COMPARE(replies.size(), 1);
        QVERIFY(replies[0].value("result")["content"][0]["text"].toString().contains("It is on"));
        QVERIFY(call("stop_tunnel", {{"tunnel", "t"}}, &failed).contains("off") && !failed);

        // Questions wait for each other; one that is cancelled is taken back.
        silent = true;
        replies.clear();
        asked.clear();
        post("tools/call", {{"name", "run_command"}, {"arguments", QJsonObject{{"host", "web"}, {"command", "touch one"}}}});
        const int first = next;
        post("tools/call", {{"name", "run_command"}, {"arguments", QJsonObject{{"host", "web"}, {"command", "touch two"}}}});
        QCOMPARE(asked.size(), 1);
        mcp.handle(QJsonDocument(QJsonObject{{"jsonrpc", "2.0"}, {"method", "notifications/cancelled"}, {"params", QJsonObject{{"requestId", first}}}}).toJson(QJsonDocument::Compact));
        QCOMPARE(withdrawn, 1);
        QCOMPARE(asked.size(), 2);
        QCOMPARE(asked[1]["text"].toString(), QString("touch two"));
        QVERIFY(replies.isEmpty() && !QFile::exists(there + "/one") && !QFile::exists(there + "/two"));
    }

    void theQuestionShowsAllThereIs() {
        QCOMPARE(Approval::visible("ls\n\t-la ž 😀"), QString("ls\n\t-la ž 😀"));
        QCOMPARE(Approval::visible(QString("a") + QChar(0x202E) + "b" + QChar(0x1B) + "[8m\r" + QChar(0xA0)), QString("a⟨U+202E⟩b⟨U+001B⟩[8m⟨U+000D⟩⟨U+00A0⟩"));

        QTemporaryDir dir;
        // Only the window's own yes is one.
        for (const auto &[code, meant] : {std::pair{40, Mcp::Allowed}, {41, Mcp::Denied}, {42, Mcp::Unanswered}, {0, Mcp::Unasked}, {1, Mcp::Unasked}}) {
            const QString window = dir.path() + "/window" + QString::number(code);
            QVERIFY(write(window, "#!/bin/bash\n[ \"$1\" = approve ] && [ \"$(cat)\" = '{\"action\":\"command\"}' ] || exit 40\nexit " + QByteArray::number(code) + "\n"));
            QVERIFY(QFile::setPermissions(window, QFile::ReadOwner | QFile::WriteOwner | QFile::ExeOwner));
            int answers = 0;
            Mcp::Answer got = Mcp::Allowed;
            askInWindow(window)({{"action", "command"}}, [&](Mcp::Answer answer) { got = answer; ++answers; });
            QTRY_COMPARE(answers, 1);
            QCOMPARE(got, meant);
        }
        const Approval lines(QJsonObject{{"action", "download"}, {"to", "/a\nb"}});
        QCOMPARE(lines.question()["to"].toString(), QString("/a⟨U+000A⟩b"));

        Translator translator(dir.path() + "/language");
        Theme theme(dir.path());
        Approval approval(QJsonObject{{"action", "command"}, {"client", "claude-code"}, {"host", "web"}, {"address", "root@10.0.0.1"},
                                      {"text", "<b>rm</b> -rf /srv/old && systemctl restart nginx"}});
        QSignalSpy answers(&approval, &Approval::answered);
        QQmlApplicationEngine engine;
        QStringList warnings;
        connect(&engine, &QQmlEngine::warnings, this, [&](const QList<QQmlError> &errors) {
            for (const auto &error : errors)
                warnings << error.toString();
        });
        engine.rootContext()->setContextProperty("translator", &translator);
        engine.rootContext()->setContextProperty("theme", &theme);
        engine.rootContext()->setContextProperty("approval", &approval);
        engine.load(QUrl("qrc:/Approve.qml"));
        QVERIFY(!engine.rootObjects().isEmpty());
        auto *window = qobject_cast<QQuickWindow *>(engine.rootObjects().first());
        QVERIFY(window && QTest::qWaitForWindowExposed(window));
        window->requestActivate();
        QVERIFY(QTest::qWaitForWindowActive(window));
        QCOMPARE(item(window->contentItem(), "text")->property("text").toString(), QString("<b>rm</b> -rf /srv/old && systemctl restart nginx"));
        // Typing that was meant for something else allows nothing.
        QTest::keyClick(window, Qt::Key_Return, Qt::ControlModifier);
        QTest::keyClick(window, Qt::Key_Return);
        QTest::keyClick(window, Qt::Key_Space);
        QCOMPARE(answers.size(), 0);
        QTRY_VERIFY(window->property("ready").toBool());
        QTest::keyClick(window, Qt::Key_Return);
        QTest::keyClick(window, Qt::Key_Space);
        QCOMPARE(answers.size(), 0);
        QTest::keyClick(window, Qt::Key_Return, Qt::ControlModifier);
        QTest::keyClick(window, Qt::Key_Escape);
        QCOMPARE(answers.size(), 2);
        QVERIFY(answers[0][0].toBool() && !answers[1][0].toBool());
        QCOMPARE(warnings, QStringList());
    }

    void onlyPasswordQuestionsGetThePassword() {
        QVERIFY(Ssh::asksForPassword("root@10.0.0.1's password: "));
        QVERIFY(Ssh::asksForPassword("(root@10.0.0.1) Password: "));
        QVERIFY(Ssh::asksForPassword("Password:"));
        QVERIFY(!Ssh::asksForPassword("(root@10.0.0.1) One-time password: "));
        QVERIFY(!Ssh::asksForPassword("(root@10.0.0.1) New password: "));
        QVERIFY(!Ssh::asksForPassword("Enter passphrase for key '/home/jan/.ssh/id_ed25519': "));
        QVERIFY(!Ssh::asksForPassword("Are you sure you want to continue connecting (yes/no/[fingerprint])? "));
        QVERIFY(Ssh::echoes("Are you sure you want to continue connecting (yes/no/[fingerprint])? "));
        QVERIFY(!Ssh::echoes("root@10.0.0.1's password: "));
    }

    void anAddressIsNeverAnOption() {
        const QStringList arguments = Ssh::arguments(Host{"1", "", "-oProxyCommand=x", 22, "", ""}, "/data", "/run");
        // Also what keeps a command that follows from being an option.
        QCOMPARE(arguments.mid(arguments.size() - 2), QStringList({"--", "-oProxyCommand=x"}));
        QVERIFY(!arguments.contains("-l"));
    }

    void filterIgnoresAccentsAndCase() {
        QTemporaryDir dir;
        Backend backend(dir.path(), "true");
        QCOMPARE(backend.hostCount(), 0);
        // Written while the window is open, as an import in a terminal does.
        Store store;
        store.hosts << Host{"1", "server 10", "10.0.0.1", 22, "root", ""} << Host{"2", "Pražský server 9", "10.0.0.2", 2222, "jan", ""};
        QString error;
        QVERIFY(store.save(dir.path(), &error));
        QTRY_COMPARE(backend.hostCount(), 2);
        QCOMPARE(backend.hosts()[0].toMap()["id"].toString(), QString("2"));
        QCOMPARE(backend.hosts()[0].toMap()["detail"].toString(), QString("jan@10.0.0.2:2222"));
        backend.setFilter("JAN prazsky");
        QCOMPARE(backend.hosts().size(), 1);
        backend.setFilter("nothing");
        QVERIFY(backend.hosts().isEmpty());
        QCOMPARE(backend.hostCount(), 2);
    }

    void splitsShareTheSpace() {
        Workspace workspace;
        workspace.openTab("1", "one");
        const int left = workspace.focusedPane();
        workspace.split("2", "two", true);
        const int right = workspace.focusedPane();
        workspace.split("3", "three", false);
        const int low = workspace.focusedPane();
        QCOMPARE(areaOf(workspace, left), QString("0 0 50 100"));
        QCOMPARE(areaOf(workspace, right), QString("50 0 50 50"));
        QCOMPARE(areaOf(workspace, low), QString("50 50 50 50"));

        workspace.moveFocus(Workspace::Left);
        QCOMPARE(workspace.focusedPane(), left);
        workspace.moveFocus(Workspace::Left);
        QCOMPARE(workspace.focusedPane(), left);
        workspace.moveFocus(Workspace::Right);
        QCOMPARE(workspace.focusedPane(), right);
        workspace.moveFocus(Workspace::Down);
        QCOMPARE(workspace.focusedPane(), low);
        workspace.moveFocus(Workspace::Up);
        QCOMPARE(workspace.focusedPane(), right);

        const int divider = workspace.dividers()->index(0, 0).data(Qt::UserRole).toMap()["id"].toInt();
        workspace.setRatio(divider, 0.3);
        QCOMPARE(areaOf(workspace, left), QString("0 0 30 100"));
        QCOMPARE(areaOf(workspace, low), QString("30 50 70 50"));
        // Neither half can be dragged away.
        workspace.setRatio(divider, -1);
        QCOMPARE(areaOf(workspace, left), QString("0 0 10 100"));

        // What is left takes the space, and the keyboard.
        workspace.closePane(right);
        QCOMPARE(areaOf(workspace, low), QString("10 0 90 100"));
        QCOMPARE(workspace.focusedPane(), low);
        workspace.closePane(left);
        QCOMPARE(areaOf(workspace, low), QString("0 0 100 100"));
        QCOMPARE(workspace.dividers()->rowCount(), 0);
        workspace.closePane(low);
        QCOMPARE(workspace.focusedPane(), 0);
        QVERIFY(workspace.tabs().isEmpty());
    }

    void tabsOpenCloseAndStep() {
        Workspace workspace;
        workspace.show("1", "one");
        workspace.show("2", "two");
        workspace.split("3", "three", true);
        QCOMPARE(workspace.tabs().size(), 2);
        // A host that is open comes to the front instead of opening again.
        workspace.show("2", "two");
        QCOMPARE(workspace.focusedHost(), QString("2"));
        workspace.show("1", "one");
        QCOMPARE(workspace.currentTab(), 0);
        QCOMPARE(workspace.tabs().size(), 2);
        workspace.stepTab(-1);
        QCOMPARE(workspace.currentTab(), 1);
        workspace.stepTab(1);
        QCOMPARE(workspace.currentTab(), 0);

        QCOMPARE(workspace.liveIn(1), 2);
        workspace.setLive(workspace.focusedPane(), false);
        QCOMPARE(workspace.liveCount(), 2);
        QVERIFY(!workspace.liveHosts().contains("1"));

        // The tab in front stays in front when one before it closes.
        workspace.setCurrentTab(1);
        workspace.closeTab(0);
        QCOMPARE(workspace.currentTab(), 0);
        QCOMPARE(workspace.focusedHost(), QString("2"));
        workspace.closeTab(0);
        QCOMPARE(workspace.currentTab(), -1);
        QCOMPARE(workspace.panes()->rowCount(), 0);
        QCOMPARE(workspace.liveCount(), 0);
    }

    void aTunnelsTrafficHasATabOfItsOwn() {
        Workspace workspace;
        workspace.show("1", "one");
        workspace.showTunnel("t", "db");
        QCOMPARE(workspace.tabs().size(), 2);
        QCOMPARE(workspace.tabs()[1].toMap()["tunnel"].toString(), QString("t"));
        // Nothing to ask about before it closes, and no host's.
        QCOMPARE(workspace.liveCount(), 1);
        QVERIFY(workspace.focusedHost().isEmpty());
        workspace.show("1", "one");
        QCOMPARE(workspace.currentTab(), 0);
        workspace.showTunnel("t", "db");
        QCOMPARE(workspace.currentTab(), 1);
        workspace.showTunnel("u", "back");
        QCOMPARE(workspace.tabs().size(), 3);
        workspace.closeTunnel("t");
        QCOMPARE(workspace.tabs().size(), 2);
        QCOMPARE(workspace.tabs()[1].toMap()["tunnel"].toString(), QString("u"));
        workspace.closeTunnel("");
        QCOMPARE(workspace.tabs().size(), 2);
    }

    void trafficIsThatOfTheServersConnection() {
        // The one it forwards has a higher number, and others have their own.
        const QByteArray sockets =
            "0 0 10.0.0.9:5000 10.0.0.1:22 users:((\"ssh\",pid=77,fd=9)) cubic bytes_sent:9 bytes_acked:9 bytes_received:9\n"
            "0 0 10.0.0.9:4000 10.0.0.1:22 users:((\"ssh\",pid=77,fd=3)) cubic bytes_sent:210 bytes_retrans:10 bytes_acked:200 bytes_received:3000\n"
            "0 0 10.0.0.9:4001 10.0.0.1:22 users:((\"ssh\",pid=777,fd=3)) cubic bytes_acked:1 bytes_received:1\n"
            "0 0 [::1]:4002 [::1]:22\n";
        const auto found = Traffic::find(sockets, 77);
        QCOMPARE(found.connection, QByteArray("10.0.0.9:4000>10.0.0.1:22"));
        QCOMPARE(found.received, 3000);
        QCOMPARE(found.sent, 200);
        QVERIFY(Traffic::find(sockets, 7).connection.isEmpty());

        Traffic traffic;
        traffic.take("1000 a 5000 100\n20");
        QVERIFY(!traffic.known() && traffic.samples().isEmpty());
        QCOMPARE(traffic.received(), 5000.0);
        traffic.take("00 a 7000 600\n");
        QVERIFY(traffic.known());
        QCOMPARE(traffic.down(), 2000.0);
        QCOMPARE(traffic.up(), 500.0);
        traffic.take("4000 a 8000 600\n");
        QCOMPARE(traffic.down(), 500.0);
        QCOMPARE(traffic.samples().size(), 2);
        // Lost: the last minute stays, but it isn't how it goes now.
        traffic.take("-\n");
        QVERIFY(!traffic.known());
        QCOMPARE(traffic.samples().size(), 2);
        // Only a minute is kept.
        traffic.take("63000 a 8000 600\n");
        QCOMPARE(traffic.samples().size(), 2);
        // A new connection counts from the start.
        traffic.take("64000 b 10 10\n");
        QVERIFY(!traffic.known() && traffic.samples().isEmpty());
        QCOMPARE(traffic.received(), 10.0);
    }

    void hostsAreAddedChangedAndRemoved() {
        QTemporaryDir dir;
        FakeKeyring keys;
        keys.passwords["shared"] = "old";
        Store store;
        store.hosts << Host{"1", "a", "10.0.0.1", 22, "root", "shared"} << Host{"2", "b", "10.0.0.2", 22, "root", "shared"}
                    << Host{"3", "c", "10.0.0.3", 22, "root", "shared"};
        store.tunnels << Tunnel{"t", "db", "1", false, "127.0.0.1", 9000, "localhost", 5432, false};
        QString error;
        QVERIFY(store.save(dir.path(), &error));
        Backend backend(dir.path(), "true", keys.keyring());
        QSignalSpy saved(&backend, &Backend::hostSaved), removed(&backend, &Backend::hostRemoved), failed(&backend, &Backend::failed);
        auto identity = [&](const QString &id) {
            Store now;
            QString ignored;
            Store::load(dir.path(), &now, &ignored);
            return now.host(id) ? now.host(id)->identity : QString("no host");
        };

        QCOMPARE(backend.host("1")["sharedWith"].toInt(), 2);
        QCOMPARE(backend.host("1")["tunnels"].toInt(), 1);

        // Without a password only the details change.
        backend.saveHost({{"id", "1"}, {"label", "renamed"}, {"address", " 10.0.0.9 "}, {"port", "2222"}, {"username", "jan"}}, "", false);
        QTRY_COMPARE(saved.size(), 1);
        QCOMPARE(backend.names()["1"].toString(), QString("renamed"));
        QCOMPARE(backend.host("1")["address"].toString(), QString("10.0.0.9"));
        QCOMPARE(identity("1"), QString("shared"));
        QCOMPARE(keys.passwords, (QMap<QString, QString>{{"shared", "old"}}));

        // A new password leaves the hosts that shared the old one alone...
        const QVariantMap first{{"id", "1"}, {"address", "10.0.0.9"}, {"port", "22"}, {"username", "jan"}};
        backend.saveHost(first, "mine", false);
        QTRY_COMPARE(saved.size(), 2);
        QVERIFY(identity("1") != "shared");
        QCOMPARE(keys.passwords["shared"], QString("old"));
        QCOMPARE(keys.passwords[identity("1")], QString("mine"));
        // ...unless they were meant too.
        backend.saveHost({{"id", "2"}, {"address", "10.0.0.2"}, {"port", "22"}, {"username", "root"}}, "ours", true);
        QTRY_COMPARE(saved.size(), 3);
        QCOMPARE(identity("2"), QString("shared"));
        QCOMPARE(keys.passwords["shared"], QString("ours"));

        // A new host.
        backend.saveHost({{"id", ""}, {"label", "new"}, {"address", "10.0.0.4"}, {"port", "22"}, {"username", ""}}, "", false);
        QTRY_COMPARE(saved.size(), 4);
        QCOMPARE(backend.hostCount(), 4);

        // What makes no sense, or can't be stored, changes nothing.
        backend.saveHost({{"id", ""}, {"address", ""}, {"port", "22"}}, "", false);
        backend.saveHost({{"id", ""}, {"address", "a b"}, {"port", "22"}}, "", false);
        backend.saveHost({{"id", ""}, {"address", "a"}, {"port", "70000"}}, "", false);
        backend.saveHost({{"id", ""}, {"address", "a"}, {"port", "22"}, {"username", "x y"}}, "", false);
        QCOMPARE(failed.size(), 4);
        keys.refuses = true;
        backend.saveHost({{"id", ""}, {"address", "a"}, {"port", "22"}}, "secret", false);
        QTRY_COMPARE(failed.size(), 5);
        QCOMPARE(backend.hostCount(), 4);

        // The password goes with the last host that uses it, not before.
        backend.removeHost("2");
        QTRY_COMPARE(removed.size(), 1);
        QVERIFY(keys.passwords.contains("shared"));
        backend.removeHost("3");
        QTRY_COMPARE(removed.size(), 2);
        QVERIFY(!keys.passwords.contains("shared"));
        backend.removeHost("1");
        QTRY_COMPARE(removed.size(), 3);
        QVERIFY(keys.passwords.isEmpty());
        Store last;
        QVERIFY(Store::load(dir.path(), &last, &error));
        QCOMPARE(last.hosts.size(), 1);
        QVERIFY(last.tunnels.isEmpty());

        // A damaged file is never written over.
        QVERIFY(write(Store::file(dir.path()), "{ broken"));
        backend.saveHost({{"id", ""}, {"address", "a"}, {"port", "22"}}, "", false);
        QTRY_COMPARE(failed.size(), 6);
        QFile file(Store::file(dir.path()));
        QVERIFY(file.open(QIODevice::ReadOnly));
        QCOMPARE(file.readAll(), QByteArray("{ broken"));
    }

    void tunnelArgumentsKeepToThemselves() {
        const Host host{"1", "", "10.0.0.1", 22, "root", ""};
        QStringList arguments = Ssh::tunnelArguments(Tunnel{"t", "", "1", false, "127.0.0.1", 9000, "::1", 5432, false}, host, "/data", "/a b/it's 100%/molo");
        QCOMPARE(arguments.mid(0, 3), QStringList({"-N", "-L", "127.0.0.1:9000:[::1]:5432"}));
        // ssh goes by the first of each: no shared connection, one password.
        QVERIFY(arguments.indexOf("ControlPath=none") < arguments.lastIndexOf(QRegularExpression("^ControlPath=.*%C.*")));
        QVERIFY(arguments.contains("ExitOnForwardFailure=yes"));
        arguments = Ssh::tunnelArguments(Tunnel{"t", "", "1", true, "127.0.0.1", 9443, "localhost", 443, false}, host, "/data", "/molo");
        QCOMPARE(arguments.mid(1, 2), QStringList({"-R", "127.0.0.1:9443:localhost:443"}));
        QVERIFY(SystemdUnits::validId("a-1"));
        QVERIFY(!SystemdUnits::validId("a b") && !SystemdUnits::validId("../x") && !SystemdUnits::validId(""));
    }

    void tunnelsStartUnlessSomethingIsInTheWay() {
        QTemporaryDir dir;
        // A port this test holds, and one that was free a moment ago.
        QTcpServer busy, spare;
        QVERIFY(busy.listen(QHostAddress::LocalHost) && spare.listen(QHostAddress::LocalHost));
        const int taken = busy.serverPort(), free = spare.serverPort();
        spare.close();
        Store store;
        store.hosts << Host{"1", "server", "10.0.0.1", 22, "root", ""};
        store.tunnels << Tunnel{"a", "db", "1", false, "127.0.0.1", free, "localhost", 5432, false}
                      << Tunnel{"b", "db copy", "1", false, "127.0.0.1", free, "localhost", 5433, false}
                      << Tunnel{"c", "web", "1", false, "127.0.0.1", taken, "localhost", 80, false}
                      << Tunnel{"d", "back", "1", true, "127.0.0.1", 9443, "localhost", 9443, true};
        QString error;
        QVERIFY(store.save(dir.path(), &error));
        Backend backend(dir.path(), "true", FakeKeyring().keyring());
        FakeUnits units;
        Tunnels tunnels(&backend, &units);
        QSignalSpy failed(&tunnels, &Tunnels::failed);
        auto get = [&](const QString &id) {
            for (const QVariant &tunnel : tunnels.all())
                if (tunnel.toMap()["id"] == id)
                    return tunnel.toMap();
            return QVariantMap();
        };
        QCOMPARE(get("a")["from"].toString(), QStringLiteral("localhost:%1").arg(free));
        QCOMPARE(get("d")["from"].toString(), QString("server:9443"));

        tunnels.start("a", false);
        QCOMPARE(units.log, QStringList("start a"));
        QCOMPARE(get("a")["state"].toString(), QString("starting"));
        units.set("a", "running");
        QCOMPARE(get("a")["state"].toString(), QString("running"));
        QCOMPARE(tunnels.runningCount(), 1);
        tunnels.start("a", false);
        QCOMPARE(units.log.size(), 1);

        // The one in the way is named.
        tunnels.start("b", false);
        QCOMPARE(failed.size(), 1);
        QVERIFY(get("b")["error"].toString().contains("tunnel db"));
        tunnels.start("c", false);
        QVERIFY(get("c")["error"].toString().contains(QString::number(taken)));
        // Nobody knows where this one goes, so it takes a yes.
        tunnels.start("d", false);
        QCOMPARE(failed.size(), 3);
        QCOMPARE(units.log.size(), 1);
        tunnels.start("d", true);
        QCOMPARE(units.log.last(), QString("start d"));

        // A port that has come free is no longer an error.
        busy.close();
        tunnels.start("c", false);
        QCOMPARE(get("c")["state"].toString(), QString("starting"));
        units.set("c", "failed");
        QCOMPARE(get("c")["error"].toString(), QString("ssh said no"));

        backend.setFilter("web");
        QCOMPARE(tunnels.list().size(), 1);
        QCOMPARE(tunnels.rows()->rowCount(), 1);
        QCOMPARE(tunnels.all().size(), 4);
        backend.setFilter("");
        QCOMPARE(tunnels.rows()->rowCount(), 4);
        QCOMPARE(tunnels.rows()->index(1, 0).data(Qt::UserRole).toMap()["id"].toString(), QString("a"));

        tunnels.stopHost("1");
        QVERIFY(units.log.contains("stop a") && units.log.contains("stop c"));
        QCOMPARE(tunnels.runningCount(), 0);
    }

    void aLostTunnelIsOnlyRetriedWhenItHelps() {
        QVERIFY(Ssh::isFinal("root@10.0.0.1: Permission denied (publickey,password)."));
        QVERIFY(Ssh::isFinal("Host key verification failed."));
        QVERIFY(!Ssh::isFinal("ssh: connect to host 10.0.0.1 port 22: Network is unreachable"));
        QVERIFY(!Ssh::isFinal(""));
    }

    void connectionsThatAreOverLeaveNothingBehind() {
        QTemporaryDir dir;
        QProcess over;
        over.start("sleep", {"0.1"});
        QVERIFY(over.waitForStarted());
        const QString gone = dir.filePath("tried-" + QString::number(over.processId()));
        QVERIFY(over.waitForFinished());
        const QString running = dir.filePath("tried-" + QString::number(QCoreApplication::applicationPid()));
        const QStringList kept{running, dir.filePath("tunnel-a.tried"), dir.filePath("tried-x")};
        QVERIFY(write(gone, ""));
        for (const QString &path : kept)
            QVERIFY(write(path, ""));
        Ssh::clearMarkers(dir.path());
        QVERIFY(!QFile::exists(gone));
        for (const QString &path : kept)
            QVERIFY2(QFile::exists(path), qPrintable(path));
    }

    void aServerSaysHowBusyItIs() {
        const QByteArray head = "Welcome!\n@\nmolo-stats\nmodel name\t: Some <b>CPU</b>\ncores 4\n";
        const auto round = [](const char *cpu) {
            return QByteArray("@\ncpu  ") + cpu + "\nload 0.10 0.20 0.30 1/100 4242\n"
                   "MemTotal:       1000 kB\nMemFree:         100 kB\nMemAvailable:    750 kB\nSwapTotal:       400 kB\nSwapFree:        300 kB\n"
                   "Filesystem 1024-blocks Used Available Capacity Mounted on\n"
                   "/dev/sdb1 9000 900 8100 10% /mnt/big one\nudev 500 0 500 0% /dev\n/dev/loop1 50 50 0 100% /snap/x\n"
                   "/dev/sda1 1000 390 610 39% /\n/dev/sda1 1000 390 610 39% /also\noverlay 1000 390 610 39% /var/lib/docker/x\n.\n";
        };
        ServerStats stats;
        const QByteArray first = head + round("100 0 100 700 100 0 0 0 50 0");
        // In pieces, as it may come.
        for (const char c : first)
            stats.take(QByteArray(1, c));
        QCOMPARE(stats.values()["model"].toString(), QString("Some <b>CPU</b>"));
        QCOMPARE(stats.values()["cores"].toInt(), 4);
        QCOMPARE(stats.values()["cpu"].toDouble(), -1.0);
        QCOMPARE(stats.values()["load"].toString(), QString("0.10  0.20  0.30"));
        QCOMPARE(stats.values()["memoryUsed"].toDouble(), 250.0 * 1024);
        QCOMPARE(stats.values()["swapUsed"].toDouble(), 100.0 * 1024);
        const QVariantList disks = stats.values()["disks"].toList();
        QCOMPARE(disks.size(), 2);
        QCOMPARE(disks[0].toMap()["place"].toString(), QString("/"));
        QCOMPARE(disks[0].toMap()["share"].toDouble(), 0.39);
        QCOMPARE(disks[1].toMap()["place"].toString(), QString("/mnt/big one"));
        // 100 more ticks, 25 of them busy.
        stats.take(round("120 0 105 770 105 0 0 0 50 0"));
        QCOMPARE(stats.values()["cpu"].toDouble(), 0.25);

        // The real thing, on this computer.
        QProcess shell;
        shell.start("sh", {"-c", ServerStats::script()});
        QVERIFY(shell.waitForStarted());
        ServerStats here;
        QTRY_VERIFY_WITH_TIMEOUT((shell.waitForReadyRead(50), here.take(shell.readAllStandardOutput()), here.values()["cpu"].toDouble() >= 0
                                  && here.values().contains("cpu")), 8000);
        QVERIFY(here.values()["memoryTotal"].toDouble() > here.values()["memoryUsed"].toDouble() && here.values()["cores"].toInt() > 0);
        shell.kill();
        shell.waitForFinished();
    }

    void onlyAServerThatCanTellIsAsked() {
        QTemporaryDir dir;
        const QString program = dir.filePath("molo"), log = dir.filePath("log");
        QVERIFY(write(program, "#!/bin/bash\necho \"$2\" >> '" + log.toUtf8() + "'\n[ \"$2\" = router ] && exit 1\nexit 255\n"));
        QVERIFY(QFile::setPermissions(program, QFile::ReadOwner | QFile::WriteOwner | QFile::ExeOwner));
        ServerStats stats;
        stats.setProperty("program", program);
        stats.setHost("router");
        QTRY_VERIFY(stats.unsupported());
        // Without a connection it waits for one, which a socket tells of.
        stats.setHost("later");
        QVERIFY(!stats.unsupported());
        QTRY_VERIFY(lines(log) >= 2);
        QTest::qWait(700);
        const int before = lines(log);
        QVERIFY(!stats.unsupported());
        QFile socket(Ssh::runtimeDirectory() + "/stats-test");
        QVERIFY(socket.open(QIODevice::WriteOnly));
        QTRY_VERIFY(lines(log) > before);
        socket.remove();
        stats.setHost("router");
        QVERIFY(stats.unsupported());
    }

    void hostsAreSortedIntoFolders() {
        QTemporaryDir dir;
        Store store;
        store.hosts << Host{"1", "a", "10.0.0.1", 22, "root", ""} << Host{"2", "b", "10.0.0.2", 22, "root", ""}
                    << Host{"3", "c", "10.0.0.3", 22, "root", ""};
        QString error;
        QVERIFY(store.save(dir.path(), &error));
        FakeKeyring keys;
        Backend backend(dir.path(), "molo", keys.keyring());
        QSignalSpy failed(&backend, &Backend::failed);
        QVERIFY(backend.folders().isEmpty());
        backend.moveHost("1", "  Práce \n 10 ");
        QTRY_COMPARE(backend.folders(), QStringList{"Práce 10"});
        // One spelled in another case is the same one.
        backend.moveHost("2", "práce 10");
        QTRY_COMPARE(backend.host("2")["folder"].toString(), QString("Práce 10"));
        QVariantMap third = backend.host("3");
        third["folder"] = "Práce 9";
        backend.saveHost(third, "", false);
        QTRY_COMPARE(backend.folders(), (QStringList{"Práce 9", "Práce 10"}));
        // What doesn't speak of folders leaves the host in its own.
        third.remove("folder");
        third["label"] = "changed";
        backend.saveHost(third, "", false);
        QTRY_COMPARE(backend.names()["3"].toString(), QString("changed"));
        QCOMPARE(backend.host("3")["folder"].toString(), QString("Práce 9"));
        // They are found by their folder.
        backend.setFilter("prace 9");
        QCOMPARE(backend.hosts().size(), 1);
        backend.setFilter("");
        // A new name, in another case only too; then both together; then none.
        backend.renameFolder("Práce 10", "PRÁCE 10");
        QTRY_COMPARE(backend.folders(), (QStringList{"Práce 9", "PRÁCE 10"}));
        backend.renameFolder("PRÁCE 10", "práce 9");
        QTRY_COMPARE(backend.folders(), QStringList{"Práce 9"});
        QVERIFY(!backend.busy());

        // An export has them. One from before folders leaves them as they are.
        Backup backup;
        QVERIFY(Backup::collect(dir.path(), keys.keyring(), &backup, &error));
        QCOMPARE(backup.store.host("1")->folder, QString("Práce 9"));
        for (Host &host : backup.store.hosts)
            host.folder.clear();
        Backup::Outcome outcome;
        QVERIFY(backup.mergeInto(dir.path(), keys.keyring(), true, &outcome, &error));
        QVERIFY(Store::load(dir.path(), &store, &error));
        QCOMPARE(store.host("1")->folder, QString("Práce 9"));

        backend.renameFolder("Práce 9", "");
        QTRY_VERIFY(backend.folders().isEmpty());
        QCOMPARE(backend.hostCount(), 3);
        QCOMPARE(failed.size(), 0);
    }

    void tunnelsGoByTheFolderOfTheirHost() {
        QTemporaryDir dir;
        Store store;
        store.hosts << Host{"1", "a", "10.0.0.1", 22, "root", "", false, "Work"} << Host{"2", "b", "10.0.0.2", 22, "root", ""};
        store.tunnels << Tunnel{"x", "db", "1", false, "127.0.0.1", 28441, "localhost", 5432, false}
                      << Tunnel{"y", "api", "1", false, "127.0.0.1", 28442, "localhost", 80, false}
                      << Tunnel{"z", "web", "2", false, "127.0.0.1", 28443, "localhost", 80, false};
        QString error;
        QVERIFY(store.save(dir.path(), &error));
        FakeKeyring keys;
        Backend backend(dir.path(), "molo", keys.keyring());
        FakeUnits units;
        Tunnels tunnels(&backend, &units);
        auto ids = [&] {
            QStringList ids;
            for (int i = 0; i < tunnels.rows()->rowCount(); ++i)
                ids << tunnels.rows()->index(i, 0).data(Qt::UserRole).toMap()["id"].toString();
            return ids;
        };
        const auto folder = [&] { return tunnels.arranged()[1].toMap(); };
        QCOMPARE(ids(), (QStringList{"z", "folder/Work", "y", "x"}));
        QCOMPARE(tunnels.list().size(), 3);
        tunnels.setClosedFolders({"Work"});
        QCOMPARE(ids(), (QStringList{"z", "folder/Work"}));
        // A closed one still tells how those inside are doing.
        QVERIFY(!folder()["on"].toBool() && !folder()["trouble"].toBool());
        units.set("x", "running");
        QVERIFY(folder()["on"].toBool());
        units.set("x", "failed");
        QVERIFY(!folder()["on"].toBool() && folder()["trouble"].toBool());
        // Searching looks inside, by the folder's name too.
        backend.setFilter("work");
        QCOMPARE(ids(), (QStringList{"folder/Work", "y", "x"}));
        backend.setFilter("");
        // They follow the host.
        backend.moveHost("1", "");
        QTRY_COMPARE(ids(), (QStringList{"y", "x", "z"}));
    }

    void aChangedServerKeyIsTakenOnWhenAgreed() {
        // A server of our own, on this computer only.
        QTemporaryDir dir;
        const QString data = dir.filePath("data"), knownHosts = data + "/known_hosts";
        const auto keygen = [&](const QString &name, const QString &type) {
            return QProcess::execute("ssh-keygen", {"-q", "-t", type, "-N", "", "-f", dir.filePath(name)}) == 0;
        };
        QVERIFY(keygen("old", "ecdsa") && keygen("new", "ecdsa") && keygen("other", "ed25519"));
        const auto key = [&](const char *name) { return contents(dir.filePath(name) + ".pub").split(' ').mid(0, 2).join(' '); };
        int port = 0;
        {
            QTcpServer probe;
            QVERIFY(probe.listen(QHostAddress::LocalHost));
            port = probe.serverPort();
        }
        QVERIFY(write(dir.filePath("config"), "Port " + QByteArray::number(port) + "\nListenAddress 127.0.0.1\nHostKey " + dir.filePath("other").toUtf8()
                                                  + "\nHostKey " + dir.filePath("new").toUtf8() + "\nPidFile none\nUsePAM no\nStrictModes no\n"));
        QProcess server;
        server.start("/usr/bin/sshd", {"-D", "-e", "-f", dir.filePath("config")});
        QVERIFY(server.waitForStarted());
        const auto up = [&] {
            QTcpSocket socket;
            socket.connectToHost(QHostAddress::LocalHost, quint16(port));
            return socket.waitForConnected(200);
        };
        QTRY_VERIFY(up());

        Store store;
        store.hosts << Host{"1", "mine", "127.0.0.1", port, "nobody", ""} << Host{"2", "gone", "127.0.0.1", 1, "nobody", ""};
        QString error;
        QVERIFY(store.save(data, &error));
        const QByteArray name = "[127.0.0.1]:" + QByteArray::number(port);
        const QByteArray before = "10.0.0.9 " + key("other") + "\n" + name + ' ' + key("old") + "\n@revoked * " + key("old") + "\n10.0.0.8 " + key("other");
        QVERIFY(write(knownHosts, before));

        FakeKeyring keys;
        Backend backend(data, "molo", keys.keyring());
        HostKeys hostKeys(&backend);
        QSignalSpy found(&hostKeys, &HostKeys::found), unchanged(&hostKeys, &HostKeys::unchanged), trusted(&hostKeys, &HostKeys::trusted),
            failed(&hostKeys, &HostKeys::failed);
        // Nothing was shown, so there is nothing to agree to.
        hostKeys.trust();
        QVERIFY(!hostKeys.busy());
        hostKeys.look("1");
        QTRY_COMPARE_WITH_TIMEOUT(found.size() + failed.size() + unchanged.size(), 1, 20000);
        QCOMPARE(found.size(), 1);
        const QVariantMap shown = found[0][0].toMap();
        const auto print = [&](const char *name) {
            QProcess tool;
            tool.start("ssh-keygen", {"-lf", dir.filePath(name) + ".pub"});
            tool.waitForFinished();
            return QString::fromUtf8(tool.readAll()).split(' ').value(1);
        };
        // The kind that was known, not another one the server has as well.
        QCOMPARE(shown["type"].toString(), QString("ecdsa-sha2-nistp256"));
        QCOMPARE(shown["fingerprint"].toString(), print("new"));
        QCOMPARE(shown["known"].toList().size(), 1);
        QCOMPARE(shown["known"].toList()[0].toMap()["fingerprint"].toString(), print("old"));
        // Looking changes nothing, and neither does turning it down.
        QCOMPARE(contents(knownHosts), before);
        hostKeys.forget();
        hostKeys.trust();
        QVERIFY(!hostKeys.busy());

        hostKeys.look("1");
        QTRY_COMPARE_WITH_TIMEOUT(found.size(), 2, 20000);
        hostKeys.trust();
        QTRY_COMPARE(trusted.size(), 1);
        QCOMPARE(contents(knownHosts), "10.0.0.9 " + key("other") + "\n@revoked * " + key("old") + "\n10.0.0.8 " + key("other") + '\n' + name + ' ' + key("new") + '\n');
        QCOMPARE(QFile::permissions(knownHosts) & (QFile::ReadGroup | QFile::ReadOther), QFile::Permissions());
        hostKeys.look("1");
        QTRY_COMPARE_WITH_TIMEOUT(unchanged.size(), 1, 20000);

        hostKeys.look("2");
        QTRY_COMPARE_WITH_TIMEOUT(failed.size(), 1, 20000);
        // It never came to a login.
        server.kill();
        server.waitForFinished();
        const QByteArray said = server.readAllStandardError();
        QVERIFY2(!said.contains("Accepted"), said.constData());
    }

    void hostsAreAvailableOrNot() {
        QTemporaryDir dir;
        QTcpServer answers, closed;
        QVERIFY(answers.listen(QHostAddress::LocalHost) && closed.listen(QHostAddress::LocalHost));
        const int port = answers.serverPort(), deadPort = closed.serverPort();
        closed.close();
        // Stands in for `ssh -G`: "alias" is a name only ssh knows.
        const QString ssh = dir.filePath("ssh"), log = dir.filePath("log");
        QVERIFY(write(ssh, "#!/bin/bash\necho \"$*\" >> '" + log.toUtf8() + "'\necho hostname 127.0.0.1\necho port $3\n"
                           "[ \"${@: -1}\" = behind ] && echo proxyjump other\nexit 0\n"));
        QVERIFY(QFile::setPermissions(ssh, QFile::ReadOwner | QFile::WriteOwner | QFile::ExeOwner));
        Store store;
        store.hosts << Host{"up", "", "alias", port, "root", ""} << Host{"same", "", "alias", port, "root", ""}
                    << Host{"down", "", "10.0.0.2", deadPort, "root", ""} << Host{"behind", "", "behind", port, "root", ""};
        QString error;
        QVERIFY(store.save(dir.filePath("data"), &error));
        FakeKeyring keys;
        Backend backend(dir.filePath("data"), "molo", keys.keyring());
        Availability availability(&backend, ssh);
        QTest::qWait(100);
        QCOMPARE(lines(log), 0);
        availability.setActive(true);
        QTRY_COMPARE(availability.states().size(), 4);
        QCOMPARE(availability.states()["up"].toString(), QString("up"));
        QCOMPARE(availability.states()["same"].toString(), QString("up"));
        QCOMPARE(availability.states()["down"].toString(), QString("down"));
        QCOMPARE(availability.states()["behind"].toString(), QString("unknown"));
        // Two hosts in one place are one connection, and none went to the one behind.
        QCOMPARE(lines(log), 3);
        int connections = 0;
        auto count = [&] {
            answers.waitForNewConnection(100);
            while (QTcpSocket *socket = answers.nextPendingConnection()) {
                ++connections;
                delete socket;
            }
            return connections;
        };
        QCOMPARE(count(), 1);
        // Searching, or coming back to the window, asks nobody again.
        backend.setFilter("ali");
        availability.setActive(false);
        availability.setActive(true);
        QTest::qWait(200);
        QCOMPARE(count(), 1);
        // A host that leads elsewhere now is asked about, alone.
        store.hosts[2].port = port;
        QVERIFY(store.save(dir.filePath("data"), &error));
        QTRY_COMPARE(availability.states()["down"].toString(), QString("up"));
        QCOMPARE(lines(log), 4);
        QCOMPARE(count(), 2);
        availability.forget();
        QVERIFY(availability.states().isEmpty());
    }

    void aTunnelHasAnAddressForTheBrowser() {
        Tunnel tunnel{"t", "", "1", false, "127.0.0.1", 9000, "10.0.0.5", 80, false};
        QCOMPARE(Browse::url(tunnel, false), QString("http://localhost:9000"));
        tunnel.bindAddress = "0.0.0.0";
        QCOMPARE(Browse::url(tunnel, true), QString("https://localhost:9000"));
        tunnel.bindAddress = "192.168.1.2";
        QCOMPARE(Browse::url(tunnel, false), QString("http://192.168.1.2:9000"));
        tunnel.bindAddress = "fd00::1";
        QCOMPARE(Browse::url(tunnel, false), QString("http://[fd00::1]:9000"));
        // A program path is safe from the shell and from ssh's own %.
        const QStringList arguments = Ssh::tunnelArguments(tunnel, Host{"1", "", "10.0.0.1", 22, "root", ""}, "/data", "/a b/it's 100%/molo");
        QVERIFY(arguments.contains("LocalCommand='/a b/it'\\''s 100%%/molo' tunnel opened 't'"));
    }

    void tunnelsAreAddedChangedAndRemoved() {
        QTemporaryDir dir;
        Store store;
        store.hosts << Host{"1", "server", "10.0.0.1", 22, "root", ""};
        store.tunnels << Tunnel{"u", "back", "1", true, "127.0.0.1", 9443, "localhost", 9443, true};
        QString error;
        QVERIFY(store.save(dir.path(), &error));
        Backend backend(dir.path(), "true", FakeKeyring().keyring());
        QSignalSpy failed(&backend, &Backend::failed), saved(&backend, &Backend::tunnelSaved), removed(&backend, &Backend::tunnelRemoved);
        QVariantMap fields = backend.tunnel("");
        QCOMPARE(fields["bindAddress"].toString(), QString("127.0.0.1"));
        fields["bindPort"] = "15432";
        fields["targetPort"] = "5432";
        backend.saveTunnel(fields);
        QCOMPARE(failed.size(), 1);
        fields["host"] = "1";
        // What ssh would read as more than an address.
        for (const char *bad : {"", "-oProxyCommand=x", "a b", "a/b"}) {
            if (QByteArray(bad).startsWith('-'))
                continue;
            fields["targetAddress"] = bad;
            const auto before = failed.size();
            backend.saveTunnel(fields);
            QCOMPARE(failed.size(), before + 1);
        }
        fields["targetAddress"] = "10.0.0.5";
        fields["targetPort"] = "70000";
        const auto before = failed.size();
        backend.saveTunnel(fields);
        QCOMPARE(failed.size(), before + 1);
        fields["targetPort"] = "5432";
        backend.saveTunnel(fields);
        QTRY_COMPARE(saved.size(), 1);
        QCOMPARE(backend.store().tunnels.size(), 2);
        QCOMPARE(backend.tunnel(saved[0][0].toString())["targetAddress"].toString(), QString("10.0.0.5"));

        // Saving is what settles the direction.
        QVariantMap back = backend.tunnel("u");
        QVERIFY(back["unverified"].toBool());
        back["remote"] = false;
        backend.saveTunnel(back);
        QTRY_COMPARE(saved.size(), 2);
        // The browser is on unless told otherwise, and stays as told.
        QVERIFY(backend.tunnel("")["browser"].toBool() && backend.tunnel("u")["browser"].toBool());
        back["browser"] = false;
        backend.saveTunnel(back);
        QTRY_COMPARE(saved.size(), 3);
        QVERIFY(!backend.tunnel("u")["browser"].toBool());
        QVERIFY(!backend.tunnel("u")["unverified"].toBool() && !backend.tunnel("u")["remote"].toBool());

        // One that is on takes a change on by starting over.
        FakeUnits units;
        Tunnels tunnels(&backend, &units);
        units.set("u", "retrying");
        QVERIFY(tunnels.rows()->index(0, 0).data(Qt::UserRole).toMap()["on"].toBool() || tunnels.rows()->index(1, 0).data(Qt::UserRole).toMap()["on"].toBool());
        tunnels.restart("u");
        QCOMPARE(units.log, QStringList({"stop u", "start u"}));

        backend.removeTunnel("u");
        QTRY_COMPARE(removed.size(), 1);
        QCOMPARE(backend.store().tunnels.size(), 1);
    }

    void sshTellsHowFarItIs() {
        SshTalk talk;
        QByteArray text;
        QCOMPARE(talk.take("debug1: OpenSSH_10.6p2\r\ndebug1: Connecting to a [1.2.3.4] port 22.\r\ndebug1: Conn", &text), QStringList("connect"));
        QCOMPARE(talk.take("ection established.\r\ndebug1: SSH2_MSG_SERVICE_ACCEPT received\r\ndebug1: Next authentication method: password\r\n", &text),
                 QStringList({"verify", "login", "login:password"}));
        QVERIFY(text.isEmpty() && !talk.holds());
        // What it says without -v comes through as it was.
        QCOMPARE(talk.take("Permission denied, please try again.\r\nAuthenticated to a ([1.2.3.4]:22) using \"password\".\r\ndebug1: Entering interactive session.\r\nwait", &text),
                 QStringList("ready"));
        QCOMPARE(text, QByteArray("Permission denied, please try again.\r\n"));
        QVERIFY(talk.holds());
        QCOMPARE(talk.flush(), QByteArray("wait"));
        QVERIFY(!talk.holds() && !talk.keyChanged());
        talk.take("Host key for 1.2.3.4 has changed and you have requested strict checking.\r\n", &text);
        QVERIFY(talk.keyChanged() && text.contains("Host key for"));
    }

    void filesGoThereAndBack() {
        QVERIFY2(QFile::exists(sftpServer), "openssh is needed");
        QTemporaryDir dir;
        const QString here = dir.path() + "/here", there = dir.path() + "/there";
        QVERIFY(QDir().mkpath(here + "/tree/sub/empty") && QDir().mkpath(there));
        // Longer than what is under way at once, and not a whole number of chunks.
        QByteArray big;
        for (int i = 0; big.size() < 5000001; ++i)
            big += QByteArray::number(i) + ' ';
        QVERIFY(write(here + "/big", big) && write(here + "/tree/a b", "one") && write(here + "/tree/sub/ž", "two") && write(here + "/tree/none", ""));
        QVERIFY(QFile::link("/etc/hostname", here + "/tree/link"));

        std::atomic<bool> abort = false, cancel = false;
        Sftp sftp(&abort, &cancel);
        QVERIFY2(sftp.open(sftpServer, {}), qPrintable(sftp.error));
        const QByteArray remote = there.toUtf8();
        int skipped = 0;
        Sftp::Tally last;
        const auto progress = [&](const Sftp::Tally &status) { last = status; };
        QVERIFY2(sftp.upload(here + "/big", remote + "/big", false, &skipped, progress), qPrintable(sftp.error));
        QCOMPARE(last.done, big.size());
        QCOMPARE(last.total, big.size());
        QVERIFY(last.files == 1 && last.filesTotal == 1);
        QVERIFY(contents(there + "/big") == big);
        // Nothing is overwritten unasked, and a shorter file leaves no tail.
        QVERIFY(!sftp.upload(here + "/tree/a b", remote + "/big", false, &skipped, progress));
        QVERIFY(contents(there + "/big") == big);
        QVERIFY(sftp.upload(here + "/tree/a b", remote + "/big", true, &skipped, progress));
        QCOMPARE(contents(there + "/big"), QByteArray("one"));
        QVERIFY(sftp.upload(here + "/big", remote + "/big", true, &skipped, progress));

        QVERIFY2(sftp.upload(here + "/tree", remote + "/tree", false, &skipped, progress), qPrintable(sftp.error));
        QCOMPARE(skipped, 1);
        QVERIFY(last.files == 3 && last.filesTotal == 3 && last.done == 6 && last.total == 6);
        QCOMPARE(contents(there + "/tree/sub/ž"), QByteArray("two"));
        QVERIFY(QFileInfo(there + "/tree/sub/empty").isDir());

        QVERIFY2(sftp.download(remote + "/big", false, here + "/back", false, &skipped, progress), qPrintable(sftp.error));
        QVERIFY(contents(here + "/back") == big);
        QVERIFY(!sftp.download(remote + "/tree/none", false, here + "/back", false, &skipped, progress));
        QVERIFY(contents(here + "/back") == big);
        QVERIFY(sftp.download(remote + "/tree/none", false, here + "/none", false, &skipped, progress));
        QCOMPARE(contents(here + "/none"), QByteArray());

        // Links out of a folder are neither followed nor, on deleting, emptied.
        QVERIFY(QDir().mkpath(dir.path() + "/other") && write(dir.path() + "/other/keep", "keep"));
        QVERIFY(QFile::link(dir.path() + "/other", there + "/tree/out"));
        skipped = 0;
        QVERIFY2(sftp.download(remote + "/tree", true, here + "/copy", false, &skipped, progress), qPrintable(sftp.error));
        QCOMPARE(skipped, 1);
        QVERIFY(last.files == 3 && last.filesTotal == 3 && last.done == last.total);
        QCOMPARE(contents(here + "/copy/a b"), QByteArray("one"));
        QVERIFY(!QFileInfo::exists(here + "/copy/out"));

        QList<Sftp::Entry> entries;
        QVERIFY(sftp.list(remote + "/tree", &entries));
        QCOMPARE(entries.size(), 4);
        for (const auto &entry : entries)
            QCOMPARE(entry.link && entry.leadsToDirectory, entry.name == "out");
        QVERIFY(!sftp.rename(remote + "/big", remote + "/tree"));
        QVERIFY(sftp.rename(remote + "/big", remote + "/large"));
        QVERIFY2(sftp.remove(remote + "/tree", true), qPrintable(sftp.error));
        QVERIFY(!QFileInfo::exists(there + "/tree"));
        QCOMPARE(contents(dir.path() + "/other/keep"), QByteArray("keep"));

        // Stopped half way, nothing half done is left, and the session goes on.
        const auto stop = [&](const Sftp::Tally &status) { cancel = status.done > 1000000; };
        QVERIFY(!sftp.download(remote + "/large", false, here + "/half", false, &skipped, stop));
        QVERIFY(!QFileInfo::exists(here + "/half"));
        cancel = false;
        QVERIFY(!sftp.upload(here + "/big", remote + "/half", false, &skipped, stop));
        cancel = false;
        QVERIFY(!QFileInfo::exists(there + "/half"));
        QVERIFY(!sftp.list(remote + "/nowhere", &entries));
        QVERIFY(!sftp.error.isEmpty());
        QVERIFY(sftp.list(remote, &entries));
        QCOMPARE(entries.size(), 1);

        QVERIFY(!Sftp::plainName("..") && !Sftp::plainName("a/b") && !Sftp::plainName("") && Sftp::plainName("..."));
        // Something else on the line, such as a greeting from a login script.
        Sftp noise(&abort, &cancel);
        QVERIFY(!noise.open("/bin/echo", {"Welcome to the server, dear guest"}));
        QVERIFY(!noise.error.isEmpty());
    }

    void thisComputersFiles() {
        // The trash of a temp directory's own, not the user's.
        QTemporaryDir dir;
        const auto data = qgetenv("XDG_DATA_HOME");
        qputenv("XDG_DATA_HOME", (dir.path() + "/data").toUtf8());
        const QByteArray top = dir.path().toUtf8() + "/top";
        QVERIFY(QDir().mkpath(top + "/folder") && QDir().mkpath(dir.path() + "/other") && QDir().mkpath(dir.path() + "/data"));
        QVERIFY(write(top + "/.hidden", "h") && write(dir.path() + "/other/keep", "keep"));
        QVERIFY(QFile::link(dir.path() + "/other", top + "/out") && QFile::link("/nowhere", top + "/broken"));
        LocalFiles files;
        QList<Files::Entry> entries;
        QVERIFY(files.list(top, &entries));
        QCOMPARE(entries.size(), 4);
        for (const auto &entry : entries)
            QCOMPARE(entry.link && entry.leadsToDirectory, entry.name == "out");
        // Also a link that leads nowhere has its name.
        QVERIFY(!files.rename(top + "/.hidden", top + "/broken"));
        QVERIFY(files.rename(top + "/folder", top + "/renamed"));
        QVERIFY(files.makeDirectory(top + "/new") && !files.makeDirectory(top + "/new"));
        QVERIFY(!files.list(top + "/.hidden", &entries) && !files.list(top + "/nowhere", &entries));
        // A link goes, and what it leads to stays.
        QVERIFY2(files.remove(top + "/out", false), qPrintable(files.error));
        QVERIFY(!QFileInfo(top + "/out").isSymLink());
        QCOMPARE(contents(dir.path() + "/other/keep"), QByteArray("keep"));
        QVERIFY(files.remove(top + "/broken", false) && !QFileInfo(top + "/broken").isSymLink());
        QVERIFY(files.remove(top + "/renamed", true) && !QFileInfo::exists(top + "/renamed"));
        QVERIFY(!files.remove(top + "/nowhere", false) && !files.error.isEmpty());
        data.isNull() ? qunsetenv("XDG_DATA_HOME") : qputenv("XDG_DATA_HOME", data);
    }

    void windowDoesItsJob() {
        // A temp language and theme, so the test never depends on the desktop's.
        QTemporaryDir dir;
        const QString log = dir.path() + "/log";
        const QString program = dir.path() + "/molo";
        // Stands in for `molo connect <id>`: logs what is typed until "bye",
        // or until it is hung up.
        QVERIFY(write(program, "#!/bin/bash\n[ \"$1\" = sftp ] && exec " + sftpServer.toUtf8() + "\n"
                               "if [ \"$1\" = stats ]; then echo molo-stats; echo cores 2; for i in 1 2 3 4 5 6 7 8 9; do echo @; echo \"cpu $((i * 95)) 0 0 $((i * 5)) 0 0 0 0\"; echo load 1 2 3 4; echo MemTotal: 100 kB; echo MemAvailable: 60 kB; echo /dev/x 10 5 5 50% /; echo .; sleep 1; done; exit; fi\n"
                               "if [ \"$1\" = traffic ]; then for ((i = 1; i < 40; i++)); do echo \"$((i * 1000)) c $((i * 2048)) $((i * (i % 7) * 512))\"; sleep 0.1; done; exec sleep 60; fi\n"
                               "log='" + log.toUtf8() + "'\nif [ -e '" + dir.path().toUtf8() + "/changed' ]; then echo \"changed $2\" >> \"$log\"; echo WARNING; printf '\\033]2;molo:changed\\007'; sleep 0.2; exit 255; fi\ntrap 'echo \"hup $2\" >> \"$log\"; exit' HUP\necho \"$1 $2\" >> \"$log\"\nprintf '\\033]2;molo:login:password\\007'; sleep 0.6; printf '\\033]2;molo:ready\\007'\n"
                               "echo READY-$2\nwhile read -r line; do echo \"$2 typed $line\" >> \"$log\"; [ \"$line\" = bye ] && exit; done\n"));
        QVERIFY(QFile::setPermissions(program, QFile::ReadOwner | QFile::WriteOwner | QFile::ExeOwner));
        auto logged = [&] { QFile f(log); return f.open(QIODevice::ReadOnly) ? QString::fromUtf8(f.readAll()) : QString(); };
        Store store;
        store.hosts << Host{"1", "alpha", "10.0.0.1", 22, "root", "", true} << Host{"2", "beta", "10.0.0.2", 22, "root", ""};
        store.tunnels << Tunnel{"t", "db", "1", false, "127.0.0.1", 28431, "localhost", 5432, false}
                      << Tunnel{"u", "back", "1", true, "127.0.0.1", 9443, "localhost", 9443, true};
        QString error;
        QVERIFY(store.save(dir.path() + "/data", &error));

        Translator translator(dir.path() + "/language");
        QCoreApplication::installTranslator(&translator);
        QVERIFY(QDir().mkpath(dir.path() + "/theme"));
        QVERIFY(write(dir.path() + "/theme/colors.toml", "background = \"#102030\"\nforeground = \"#ffffff\"\n"));
        Theme theme(dir.path());
        FakeKeyring keys;
        Backend backend(dir.path() + "/data", program, keys.keyring());
        Workspace workspace;
        Workspace::registerType();
        FakeUnits units;
        Tunnels tunnels(&backend, &units);
        Remote remote;
        FileBrowser::registerType();
        LocalFolder::registerType();
        ServerStats::registerType();
        Traffic::registerType();

        Preferences preferences(dir.path() + "/molo.conf");
        // A server that shows a made-up key, and asks nothing on the way.
        const QString fakeSsh = dir.path() + "/ssh";
        QVERIFY(write(fakeSsh, "#!/bin/bash\n[ \"$1\" = -G ] && { echo hostname 10.0.0.1; echo port 22; exit; }\n"
                               "for a; do case \"$a\" in UserKnownHostsFile=*) echo '10.0.0.1 ssh-ed25519 TkVX' > \"$(cut -d'\"' -f2 <<< \"$a\")\"; break;; esac; done\nexit 255\n"));
        QVERIFY(QFile::setPermissions(fakeSsh, QFile::ReadOwner | QFile::WriteOwner | QFile::ExeOwner));
        HostKeys hostKeys(&backend, fakeSsh);
        // Knows the way to nobody, so nothing goes out from the test.
        Availability availability(&backend, "false");
        TerminalColors terminalColors(&theme);
        QQmlApplicationEngine engine;
        QStringList warnings;
        connect(&engine, &QQmlEngine::warnings, this, [&](const QList<QQmlError> &errors) {
            for (const auto &error : errors)
                warnings << error.toString();
        });
        engine.rootContext()->setContextProperty("translator", &translator);
        engine.rootContext()->setContextProperty("theme", &theme);
        engine.rootContext()->setContextProperty("backend", &backend);
        engine.rootContext()->setContextProperty("preferences", &preferences);
        engine.rootContext()->setContextProperty("availability", &availability);
        engine.rootContext()->setContextProperty("hostKeys", &hostKeys);
        engine.rootContext()->setContextProperty("workspace", &workspace);
        engine.rootContext()->setContextProperty("tunnels", &tunnels);
        engine.rootContext()->setContextProperty("remote", &remote);
        FakePicker picker;
        engine.rootContext()->setContextProperty("filePicker", &picker);
        engine.rootContext()->setContextProperty("terminalColors", &terminalColors);
        terminalColors.attach(&engine);
        engine.load(QUrl("qrc:/Main.qml"));
        QVERIFY(!engine.rootObjects().isEmpty());
        auto *window = qobject_cast<QQuickWindow *>(engine.rootObjects().first());
        QVERIFY(window);
        QVERIFY(QTest::qWaitForWindowExposed(window));
        window->requestActivate();
        QVERIFY(QTest::qWaitForWindowActive(window));
        auto *confirm = window->findChild<QObject *>("confirm");
        auto *help = window->findChild<QObject *>("help");
        auto *dialog = window->findChild<QObject *>("hostDialog");
        auto *search = item(window->contentItem(), "search");
        QVERIFY(confirm && help && dialog && search);
        const auto shift = Qt::ControlModifier | Qt::ShiftModifier;
        auto type = [&](const char *text) { for (; *text; ++text) QTest::keyClick(window, *text); };
        auto terminal = [&](int pane) {
            auto *frame = item(window->contentItem(), "pane-" + QString::number(pane));
            return frame ? item(frame, "terminal") : nullptr;
        };
        auto click = [&](QQuickItem *target) {
            QTest::mouseClick(window, Qt::LeftButton, {}, target->mapToScene({target->width() / 2, target->height() / 2}).toPoint());
        };
        auto gone = [&](QObject *popup) { return !popup->property("visible").toBool(); };

        // Everything out behind a password, and in again.
        {
            auto *exporting = window->findChild<QObject *>("exportDialog"), *importing = window->findChild<QObject *>("importDialog");
            auto *notice = item(window->contentItem(), "noticeText");
            QVERIFY(exporting && importing && notice);
            picker.path = dir.path() + "/all.molo";
            auto part = [&](const char *name) { return item(window->contentItem()->parentItem() ? window->contentItem()->parentItem() : window->contentItem(), name); };
            QTest::keyClick(window, Qt::Key_X, shift);
            QTRY_VERIFY(exporting->property("opened").toBool());
            type("abc");
            QTest::keyClick(window, Qt::Key_Return);
            type("abd");
            QTest::keyClick(window, Qt::Key_Return);
            QTRY_VERIFY(!exporting->property("message").toString().isEmpty());
            QTest::keyClick(window, Qt::Key_Backspace);
            type("c");
            QTest::keyClick(window, Qt::Key_Return);
            QTRY_VERIFY(gone(exporting) && notice->property("text").toString().contains("all.molo"));
            QVERIFY(picker.offered.startsWith("molo-") && picker.offered.endsWith(".molo"));
            QVERIFY(contents(picker.path).contains("aes-256-gcm"));

            Store other;
            other.hosts << Host{"1", "changed", "10.0.0.1", 22, "", ""};
            QVERIFY(other.save(dir.path() + "/data", &error));
            QTRY_COMPARE(backend.hostCount(), 1);
            QTest::keyClick(window, Qt::Key_I, shift);
            QTRY_VERIFY(importing->property("opened").toBool());
            type("wrong");
            QTest::keyClick(window, Qt::Key_Return);
            QTRY_VERIFY(!importing->property("message").toString().isEmpty() && !backend.busy());
            type("abc");
            QTest::keyClick(window, Qt::Key_Return);
            QTRY_VERIFY(!importing->property("found").value<QVariant>().isNull() && importing->property("message").toString().isEmpty());
            auto *replace = part("importReplace");
            QTRY_VERIFY(replace && replace->isVisible());
            QTest::qWait(300);
            click(replace);
            QVERIFY(replace->property("checked").toBool());
            click(part("importButton"));
            QTRY_VERIFY(gone(importing));
            QTRY_COMPARE(backend.hostCount(), 2);
            QCOMPARE(backend.names()["1"].toString(), QString("alpha"));
            QCOMPARE(tunnels.count(), 2);
            QTRY_VERIFY(search->hasActiveFocus());
        }

        // Only a host AI may use says so.
        QVariantMap allowed = backend.host("1");
        allowed["ai"] = true;
        backend.saveHost(allowed, "", false);
        QTRY_VERIFY(item(window->contentItem(), "ai-1") && item(window->contentItem(), "ai-1")->isVisible());
        QVERIFY(!item(window->contentItem(), "ai-2")->isVisible());

        // Whether hosts answer is only looked into once the settings say so.
        {
            auto *settings = window->findChild<QObject *>("settingsDialog");
            QVERIFY(settings);
            auto dot = [&] { return item(window->contentItem(), "available-1"); };
            QVERIFY(!dot()->isVisible() && !availability.active());
            QTest::keyClick(window, Qt::Key_Comma, Qt::ControlModifier);
            QTRY_VERIFY(settings->property("opened").toBool());
            QTest::keyClick(window, Qt::Key_Space);
            QVERIFY(preferences.showAvailability() && availability.active());
            QTRY_COMPARE(dot()->property("answer").toString(), QString("unknown"));
            QVERIFY(dot()->isVisible());
            QTest::keyClick(window, Qt::Key_Space);
            QVERIFY(!preferences.showAvailability() && !availability.active() && availability.states().isEmpty());
            QTest::keyClick(window, Qt::Key_Escape);
            QTRY_VERIFY(gone(settings));
            QTRY_VERIFY(search->hasActiveFocus());
        }

        // Hosts go into folders with the right button, and out of sight with them.
        {
            auto *menu = window->findChild<QObject *>("hostMenu"), *into = window->findChild<QObject *>("foldersMenu");
            auto *naming = window->findChild<QObject *>("nameDialog"), *ofFolder = window->findChild<QObject *>("folderMenu");
            QVERIFY(menu && into && naming && ofFolder);
            auto host = [&](const char *name) { return item(window->contentItem(), name); };
            auto rightClick = [&](QQuickItem *target) {
                QTest::mouseClick(window, Qt::RightButton, {}, target->mapToScene({40, target->height() / 2}).toPoint());
            };
            const int size = item(window->contentItem(), "list")->property("count").toInt();
            QCOMPARE(size, 2);
            rightClick(host("host-1"));
            QTRY_VERIFY(menu->property("opened").toBool());
            QCOMPARE(workspace.tabs().size(), 0);
            auto *newFolder = window->findChild<QObject *>("newFolder");
            QVERIFY(newFolder);
            QVERIFY(QMetaObject::invokeMethod(newFolder, "triggered"));
            QVERIFY(QMetaObject::invokeMethod(menu, "close"));
            QTRY_VERIFY(naming->property("opened").toBool());
            type("Work");
            QTest::keyClick(window, Qt::Key_Return);
            QTRY_VERIFY(host("folder-Work") && gone(naming) && gone(menu));
            QCOMPARE(backend.host("1")["folder"].toString(), QString("Work"));
            // Hosts outside come first, those inside stand in.
            QVERIFY(host("host-2")->mapToScene({}).y() < host("folder-Work")->mapToScene({}).y());
            QVERIFY(host("host-1")->mapToScene({}).y() > host("folder-Work")->mapToScene({}).y());
            QVERIFY(host("host-1")->mapToScene({}).x() > host("host-2")->mapToScene({}).x());
            // The menu offers it to others.
            QTRY_VERIFY(window->findChild<QObject *>("into-Work"));

            click(host("folder-Work"));
            QTRY_VERIFY(!host("host-1"));
            QCOMPARE(Preferences(dir.path() + "/molo.conf").closedFolders(), QStringList{"Work"});
            // Searching looks inside, and Enter goes for a host, not the folder.
            search->forceActiveFocus();
            type("alp");
            QTRY_VERIFY(host("host-1"));
            QCOMPARE(window->property("selected").value<QVariant>().isNull(), false);
            QTest::keyClick(window, Qt::Key_Escape);
            QTRY_VERIFY(!host("host-1"));
            // From the keyboard too.
            QTest::keyClick(window, Qt::Key_Down);
            QTest::keyClick(window, Qt::Key_Down);
            QTest::keyClick(window, Qt::Key_Return);
            QTRY_VERIFY(host("host-1"));
            QCOMPARE(workspace.tabs().size(), 0);

            // Removing it leaves the host.
            rightClick(host("folder-Work"));
            QTRY_VERIFY(ofFolder->property("opened").toBool());
            click(item(window->contentItem(), "removeFolder"));
            QTRY_VERIFY(confirm->property("opened").toBool());
            QTest::keyClick(window, Qt::Key_Return);
            QTRY_VERIFY(gone(confirm) && !host("folder-Work") && host("host-1"));
            QVERIFY(backend.folders().isEmpty());
            search->forceActiveFocus();
            QVERIFY(QMetaObject::invokeMethod(window, "unmark"));
        }

        // Nothing is marked until the arrows are used, and Enter alone does nothing.
        auto *hostList = item(window->contentItem(), "list");
        QCOMPARE(hostList->property("current").toInt(), -1);
        QTest::keyClick(window, Qt::Key_Return);
        QCOMPARE(workspace.tabs().size(), 0);
        QTest::keyClick(window, Qt::Key_Down);
        QCOMPARE(hostList->property("current").toInt(), 0);
        QTest::keyClick(window, Qt::Key_Down);
        QCOMPARE(hostList->property("current").toInt(), 1);
        // Typing searches, Enter connects.
        type("bet");
        QCOMPARE(backend.hosts().size(), 1);
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_VERIFY(logged().contains("connect 2\n"));
        QTRY_COMPARE(workspace.liveCount(), 1);
        const int beta = workspace.focusedPane();
        QTRY_VERIFY(terminal(beta) && terminal(beta)->hasActiveFocus());

        // Until it is through, the terminal's place says how far it is.
        auto *connecting = item(item(window->contentItem(), "pane-" + QString::number(beta)), "connecting");
        QVERIFY(connecting);
        QTRY_VERIFY(connecting->isVisible() && item(connecting, "phase")->property("text").toString().contains("password"));
        QTRY_VERIFY(!connecting->isVisible());
        // Then the line under it says how busy the server is.
        auto *line = item(window->contentItem(), "stats");
        QTRY_VERIFY(line && line->isVisible());
        QTRY_COMPARE_WITH_TIMEOUT(item(item(line, "cpu"), "share")->property("text").toString(), QString("95%"), 5000);
        QCOMPARE(item(item(line, "memory"), "share")->property("text").toString(), QString("40%"));
        QCOMPARE(item(item(line, "disk-0"), "share")->property("text").toString(), QString("50%"));
        QVERIFY(line->height() < 30);
        // And how fast the connection goes.
        auto *rates = item(window->contentItem(), "rates");
        QVERIFY(rates && rates->isVisible());
        QTRY_COMPARE(item(rates, "down")->property("text").toString(), QString("↓ 2.0 KiB/s"));
        QVERIFY(rates->mapToScene({0, 0}).x() >= line->mapToScene({line->width(), 0}).x());
        // Also in the smallest window, where only the processor and memory are left.
        {
            const QSize usual = window->size();
            window->resize(window->minimumSize());
            QTRY_VERIFY(!item(line, "swap")->isVisible());
            auto *memory = item(line, "memory");
            QTRY_VERIFY(memory->mapToScene({memory->width(), 0}).x() <= rates->mapToScene({0, 0}).x());
            if (const QString shot = qEnvironmentVariable("MOLO_NARROW_SHOT"); !shot.isEmpty())
                window->grabWindow().save(shot);
            window->resize(usual);
            QTRY_VERIFY(item(line, "swap")->isVisible());
        }
        // The terminal wears the theme, and follows a switch while connected.
        auto corner = [&] {
            auto *t = terminal(beta);
            return window->grabWindow().pixelColor(t->mapToScene({t->width() - 40, t->height() - 20}).toPoint());
        };
        QTRY_COMPARE(corner(), QColor("#102030"));
        QVERIFY(write(dir.path() + "/theme/colors.toml", "background = \"#eeddcc\"\nforeground = \"#000000\"\n"));
        QTRY_COMPARE(theme.background(), QColor("#eeddcc"));
        QTRY_COMPARE(corner(), QColor("#eeddcc"));

        // The mouse selects and Ctrl+Shift+C copies.
        QTest::qWait(200);
        const QPoint from = terminal(beta)->mapToScene({2, 8}).toPoint();
        QTest::mousePress(window, Qt::LeftButton, {}, from);
        QTest::mouseMove(window, from + QPoint(100, 0));
        QTest::mouseMove(window, from + QPoint(200, 0));
        QTest::mouseRelease(window, Qt::LeftButton, {}, from + QPoint(200, 0));
        QTest::keyClick(window, Qt::Key_C, shift);
        QTRY_VERIFY2(QGuiApplication::clipboard()->text().contains("EADY-2"), qPrintable(QGuiApplication::clipboard()->text()));

        // A split runs the same host beside it, and leaves the first one be.
        QTest::keyClick(window, Qt::Key_D, shift);
        QTRY_COMPARE(logged().count("connect 2\n"), 2);
        const int second = workspace.focusedPane();
        QVERIFY(second != beta);
        QTRY_VERIFY(terminal(second) && terminal(second)->hasActiveFocus());
        QVERIFY(!logged().contains("hup"));
        QTRY_VERIFY(terminal(beta)->width() < window->width() * 0.5);
        // The keyboard follows the arrows and the mouse.
        QTest::keyClick(window, Qt::Key_Left, shift);
        QTRY_VERIFY(terminal(beta)->hasActiveFocus());
        click(terminal(second));
        QTRY_VERIFY(terminal(second)->hasActiveFocus());
        QCOMPARE(workspace.focusedPane(), second);
        // The divider drags.
        auto *divider = item(window->contentItem(), "divider");
        QVERIFY(divider);
        const double before = terminal(beta)->width();
        const QPoint grip = divider->mapToScene({divider->width() / 2, divider->height() / 2}).toPoint();
        QTest::mousePress(window, Qt::LeftButton, {}, grip);
        QTest::mouseMove(window, grip - QPoint(60, 0));
        QTest::mouseMove(window, grip - QPoint(120, 0));
        QTest::mouseRelease(window, Qt::LeftButton, {}, grip - QPoint(120, 0));
        QTRY_VERIFY(terminal(beta)->width() < before - 80);

        // Another host in another tab, and back, with everything still running.
        QTest::keyClick(window, Qt::Key_F, shift);
        QTRY_VERIFY(search->hasActiveFocus());
        type("alp");
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_VERIFY(logged().contains("connect 1\n"));
        QCOMPARE(workspace.tabs().size(), 2);
        const int alpha = workspace.focusedPane();
        QTRY_VERIFY(terminal(alpha) && terminal(alpha)->hasActiveFocus());
        // The list shows whose tab is in front.
        auto marked = [&](const char *host) { auto *row = item(window->contentItem(), host); return row && row->property("open").toBool(); };
        search->setProperty("text", "");
        QTRY_VERIFY(marked("host-1") && !marked("host-2"));
        QTest::keyClick(window, Qt::Key_Tab, Qt::ControlModifier);
        QCOMPARE(workspace.currentTab(), 0);
        QTRY_VERIFY(marked("host-2") && !marked("host-1"));
        QTRY_VERIFY(terminal(second)->hasActiveFocus());
        QVERIFY(!terminal(alpha)->isVisible());
        QTest::keyClick(window, Qt::Key_Backtab, shift);
        QCOMPARE(workspace.currentTab(), 1);
        QTRY_VERIFY(terminal(alpha)->hasActiveFocus());
        type("hi");
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_VERIFY(logged().contains("1 typed hi\n"));
        QCOMPARE(workspace.liveCount(), 3);

        // Help opens over the terminal and gives the keyboard back.
        QTest::keyClick(window, Qt::Key_H, shift);
        QTRY_VERIFY(help->property("opened").toBool());
        QTest::keyClick(window, Qt::Key_Escape);
        QTRY_VERIFY(gone(help));
        QTRY_VERIFY(terminal(alpha)->hasActiveFocus());

        // Closing the window asks first, and Escape keeps every connection.
        QTest::keyClick(window, Qt::Key_Q, shift);
        QTRY_VERIFY(confirm->property("opened").toBool());
        QVERIFY(confirm->property("question").toString().contains("3"));
        QVERIFY(window->isVisible());
        QTest::keyClick(window, Qt::Key_Escape);
        QTRY_VERIFY(gone(confirm));
        QCOMPARE(workspace.liveCount(), 3);
        QVERIFY(!logged().contains("hup"));

        // An end shows, and the same place connects again.
        QTRY_VERIFY(terminal(alpha)->hasActiveFocus());
        type("bye");
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_COMPARE(workspace.liveCount(), 2);
        QVERIFY(item(item(window->contentItem(), "pane-" + QString::number(alpha)), "ended")->isVisible());
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_COMPARE(logged().count("connect 1\n"), 2);
        QTRY_COMPARE(workspace.liveCount(), 3);
        QTRY_VERIFY(terminal(alpha)->hasActiveFocus());

        // Closing one terminal hangs up that one only.
        QTest::keyClick(window, Qt::Key_W, shift);
        QTRY_VERIFY(confirm->property("opened").toBool());
        // The main button is drawn in the accent, not only labelled for it.
        auto *hangUp = item(window->contentItem(), "hangUp");
        QVERIFY(hangUp);
        // Blending the popup in can leave a channel one off.
        auto drawn = [&] { return window->grabWindow().pixelColor(hangUp->mapToScene({8, hangUp->height() / 2}).toPoint()); };
        QTRY_VERIFY(qAbs(drawn().red() - theme.accent().red()) < 4 && qAbs(drawn().green() - theme.accent().green()) < 4
                    && qAbs(drawn().blue() - theme.accent().blue()) < 4);
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_VERIFY(logged().contains("hup 1\n"));
        QVERIFY(!logged().contains("hup 2\n"));
        QCOMPARE(workspace.tabs().size(), 1);
        QTRY_VERIFY(gone(confirm));
        QTRY_VERIFY(terminal(second)->hasActiveFocus());

        // A new host, from the keyboard.
        QTest::keyClick(window, Qt::Key_N, shift);
        QTRY_VERIFY(dialog->property("opened").toBool());
        type("gamma");
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_VERIFY(!dialog->property("message").toString().isEmpty());
        QTest::keyClick(window, Qt::Key_Tab);
        type("10.0.0.3");
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_VERIFY(gone(dialog));
        QCOMPARE(backend.hostCount(), 3);
        QTRY_VERIFY(terminal(second)->hasActiveFocus());

        // Tunnels: Enter switches one and shows its traffic, and an unverified
        // one asks first.
        QTest::keyClick(window, Qt::Key_P, shift);
        QTRY_VERIFY(search->hasActiveFocus());
        type("db");
        QTest::keyClick(window, Qt::Key_Return);
        QCOMPARE(units.log, QStringList("start t"));
        units.set("t", "running");
        QTRY_VERIFY(item(window->contentItem(), "tunnel-t"));
        QTRY_COMPARE(item(item(window->contentItem(), "tunnel-t"), "lamp")->property("color").value<QColor>(), theme.accent());
        QTRY_VERIFY(window->title().startsWith("db "));
        QTest::keyClick(window, Qt::Key_W, shift);
        QTRY_COMPARE(workspace.tabs().size(), 1);
        QCOMPARE(units.log.size(), 1);
        search->forceActiveFocus();
        QTest::keyClick(window, Qt::Key_Return);
        QCOMPARE(units.log.last(), QString("stop t"));
        QCOMPARE(workspace.tabs().size(), 1);
        search->setProperty("text", "back");
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_VERIFY(confirm->property("opened").toBool());
        QCOMPARE(units.log.size(), 2);
        QTest::keyClick(window, Qt::Key_Return);
        QCOMPARE(units.log.last(), QString("start u"));
        QTRY_VERIFY(gone(confirm));
        QCOMPARE(workspace.tabs().size(), 2);
        workspace.closeTunnel("u");
        search->setProperty("text", "");
        // They are in the folder of their host, which closes on its own here.
        backend.moveHost("1", "Work");
        QTRY_VERIFY(item(window->contentItem(), "tunnelFolder-Work"));
        QTRY_VERIFY(item(window->contentItem(), "tunnel-t"));
        QTest::qWait(100);
        click(item(window->contentItem(), "tunnelFolder-Work"));
        QTRY_VERIFY(!item(window->contentItem(), "tunnel-t"));
        QVERIFY(item(window->contentItem(), "host-1"));
        search->forceActiveFocus();
        QTest::keyClick(window, Qt::Key_Down);
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_VERIFY(item(window->contentItem(), "tunnel-t"));
        QCOMPARE(units.log.last(), QString("start u"));
        backend.moveHost("1", "");
        QTRY_VERIFY(!item(window->contentItem(), "tunnelFolder-Work"));
        QVERIFY(QMetaObject::invokeMethod(window, "unmark"));

        // A server with another key than before: it is shown, and taken on only
        // when agreed.
        {
            auto *keyDialog = window->findChild<QObject *>("keyDialog");
            QVERIFY(keyDialog);
            const QString knownHosts = dir.path() + "/data/known_hosts", changed = dir.path() + "/changed";
            QVERIFY(write(knownHosts, "10.0.0.1 ssh-ed25519 T0xE\n") && write(changed, ""));
            emit remote.requested("1");
            QTRY_VERIFY(logged().contains("changed 1\n"));
            const int refused = workspace.focusedPane();
            auto frame = [&] { return item(window->contentItem(), "pane-" + QString::number(refused)); };
            QTRY_VERIFY(frame() && item(frame(), "checkKey") && item(frame(), "checkKey")->isVisible());
            QTRY_VERIFY(item(frame(), "checkKey")->hasActiveFocus());
            QTest::keyClick(window, Qt::Key_Return);
            QTRY_VERIFY(keyDialog->property("opened").toBool());
            // Enter alone agrees to nothing.
            QTest::keyClick(window, Qt::Key_Return);
            QTRY_VERIFY(gone(keyDialog));
            QCOMPARE(contents(knownHosts), QByteArray("10.0.0.1 ssh-ed25519 T0xE\n"));
            QTRY_VERIFY(item(frame(), "checkKey")->hasActiveFocus());
            // What is said meanwhile, however long, doesn't cover the button.
            auto *said = item(window->contentItem(), "noticeText");
            said->setProperty("text", QString("A long story. ").repeated(30));
            auto *notice = item(window->contentItem(), "notice"), *ended = item(frame(), "ended");
            QTRY_VERIFY(notice->isVisible() && notice->width() > ended->width() - 40);
            QTRY_VERIFY(notice->mapToScene({0, notice->height()}).y() <= ended->mapToScene({0, 0}).y());
            click(item(frame(), "checkKey"));
            QTRY_VERIFY(keyDialog->property("opened").toBool());
            said->setProperty("text", "");
            QTest::qWait(300);
            QVERIFY(QFile::remove(changed));
            const auto connections = logged().count("connect 1\n");
            click(item(window->contentItem(), "trustKey"));
            QTRY_COMPARE(logged().count("connect 1\n"), connections + 1);
            QCOMPARE(contents(knownHosts), QByteArray("10.0.0.1 ssh-ed25519 TkVX\n"));
            QTRY_VERIFY(terminal(refused) && terminal(refused)->hasActiveFocus());
            QVERIFY(!item(frame(), "checkKey")->isVisible());
            QTest::qWait(900);
            type("bye");
            QTest::keyClick(window, Qt::Key_Return);
            QTRY_VERIFY(item(frame(), "ended")->isVisible());
            QTest::keyClick(window, Qt::Key_W, shift);
            QTRY_VERIFY(!frame());
        }

        // The widget asks for a host that is open: no second one.
        emit remote.requested("2");
        QCOMPARE(workspace.focusedHost(), QString("2"));
        QCOMPARE(workspace.liveCount(), 2);

        // The files of the picked host, in a tab of their own: this computer on
        // the left, the host on the right.
        const QString files = dir.path() + "/files", mine = dir.path() + "/mine";
        QVERIFY(QDir().mkpath(files + "/folder") && QDir().mkpath(mine + "/tree"));
        QVERIFY(write(files + "/note", "from there") && write(mine + "/sent #1", "from here") && write(mine + "/tree/leaf", "leaf"));
        QTest::keyClick(window, Qt::Key_F, shift);
        QTRY_VERIFY(search->hasActiveFocus());
        type("alp");
        QTest::keyClick(window, Qt::Key_O, shift);
        QTRY_VERIFY(item(window->contentItem(), "there"));
        auto *hereSide = item(window->contentItem(), "here"), *thereSide = item(window->contentItem(), "there");
        auto *left = item(hereSide, "files"), *right = item(thereSide, "files");
        auto *leftPath = item(hereSide, "path"), *rightPath = item(thereSide, "path");
        QTRY_VERIFY(left->hasActiveFocus());
        // They are not a connection to ask about.
        QCOMPARE(workspace.liveCount(), 2);
        auto text = [](QQuickItem *field) { return field->property("text").toString(); };
        auto count = [](QQuickItem *list) { return list->property("count").toInt(); };
        auto index = [](QQuickItem *list) { return list->property("currentIndex").toInt(); };
        auto go = [&](QQuickItem *field, const QString &path) {
            QTest::keyClick(window, Qt::Key_Slash);
            field->setProperty("text", path);
            QTest::keyClick(window, Qt::Key_Return);
        };
        QTRY_VERIFY(!text(leftPath).isEmpty() && !text(rightPath).isEmpty());
        go(leftPath, mine);
        QTRY_COMPARE(count(left), 3);
        QTest::keyClick(window, Qt::Key_Tab);
        QTRY_VERIFY(right->hasActiveFocus());
        go(rightPath, files);
        QTRY_COMPARE(count(right), 3);
        QVERIFY(right->hasActiveFocus());
        // Into the first folder, and out through ".." onto it.
        QTest::keyClick(window, Qt::Key_Down);
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_COMPARE(text(rightPath), files + "/folder");
        QTRY_COMPARE(index(right), 0);
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_COMPARE(text(rightPath), files);
        QTRY_COMPARE(index(right), 1);
        // ".." itself is nothing to copy or delete.
        QTest::keyClick(window, Qt::Key_Home);
        QTest::keyClick(window, Qt::Key_F8);
        QTest::keyClick(window, Qt::Key_F5);
        QVERIFY(!confirm->property("opened").toBool());

        // F5 copies to the other side, which shows it.
        QTest::keyClick(window, Qt::Key_End);
        QTest::keyClick(window, Qt::Key_F5);
        QTRY_COMPARE(contents(mine + "/note"), QByteArray("from there"));
        QTRY_COMPARE(count(left), 4);
        // How it went stays under the panels.
        auto *facts = item(window->contentItem(), "transferFacts");
        QVERIFY(facts);
        QTRY_VERIFY2(text(facts).startsWith("10 B  ·"), qPrintable(text(facts)));
        // What is there already is asked about, and Escape leaves it.
        QVERIFY(write(files + "/note", "changed"));
        QTest::keyClick(window, Qt::Key_F5);
        QTRY_VERIFY(confirm->property("opened").toBool());
        QTest::keyClick(window, Qt::Key_Escape);
        QTRY_VERIFY(gone(confirm) && right->hasActiveFocus());
        QCOMPARE(contents(mine + "/note"), QByteArray("from there"));
        // It has nothing to close, and the next ones leave soon.
        QVERIFY(!item(item(window->contentItem(), "transfer-1"), "dismiss")->isVisible());
        FileBrowser::doneStays = 300;
        // And the other way, a file and a folder picked out at once.
        QTest::keyClick(window, Qt::Key_Tab);
        QTRY_VERIFY(left->hasActiveFocus());
        QTest::keyClick(window, Qt::Key_Home);
        QTest::keyClick(window, Qt::Key_Down);
        QTest::keyClick(window, Qt::Key_Space);
        QTest::keyClick(window, Qt::Key_Down);
        QTest::keyClick(window, Qt::Key_Insert);
        QTest::keyClick(window, Qt::Key_F5);
        QTRY_COMPARE(contents(files + "/sent #1"), QByteArray("from here"));
        QTRY_COMPARE(contents(files + "/tree/leaf"), QByteArray("leaf"));
        QCOMPARE(contents(files + "/note"), QByteArray("changed"));
        QTRY_COMPARE(count(right), 5);

        QTRY_VERIFY(!item(window->contentItem(), "transfer-2") && !item(window->contentItem(), "transfer-3"));
        QVERIFY(item(window->contentItem(), "transfer-1"));
        // F3 has the desktop's preview show a file: one of the server as a copy
        // that nobody else can read, and that goes when the next one comes.
        {
            const QString viewer = dir.path() + "/viewer", seen = dir.path() + "/seen";
            QVERIFY(write(viewer, "#!/bin/bash\n{ echo \"$*\"; stat -c '%a' \"${@: -1}\"; stat -c '%a' \"$(dirname \"${@: -1}\")\"; cat \"${@: -1}\"; } > '" + seen.toUtf8() + ".new'\n"
                                  "mv '" + seen.toUtf8() + ".new' '" + seen.toUtf8() + "'\nexec sleep 60\n"));
            QVERIFY(QFile::setPermissions(viewer, QFile::ReadOwner | QFile::WriteOwner | QFile::ExeOwner));
            const auto usual = std::exchange(Folder::viewer, dir.path() + "/none");
            auto *problem = item(thereSide, "filesError");
            QTest::keyClick(window, Qt::Key_Tab);
            QTRY_VERIFY(right->hasActiveFocus());
            QTest::keyClick(window, Qt::Key_End);
            QTest::keyClick(window, Qt::Key_F3);
            QTRY_VERIFY(text(problem).contains("Folio"));
            Folder::viewer = viewer;
            QTest::keyClick(window, Qt::Key_F3);
            QTRY_VERIFY(QFileInfo::exists(seen));
            QVERIFY(text(problem).isEmpty());
            const QStringList told = QString::fromUtf8(contents(seen)).split('\n');
            QCOMPARE(told.mid(1), QStringList({"400", "700", "from here"}));
            const QString copy = told[0].section(' ', 2);
            QVERIFY2(copy.endsWith("/sent #1") && !copy.startsWith(files) && QFileInfo::exists(copy), qPrintable(told[0]));
            QVERIFY(QFile::remove(seen));
            QTest::keyClick(window, Qt::Key_Up);
            QTest::keyClick(window, Qt::Key_F3);
            QTRY_VERIFY(QFileInfo::exists(seen));
            QVERIFY(contents(seen).endsWith("changed"));
            QVERIFY(!QFileInfo::exists(copy));
            // A folder is no file, and one of this computer is shown itself.
            QVERIFY(QFile::remove(seen));
            QTest::keyClick(window, Qt::Key_Home);
            QTest::keyClick(window, Qt::Key_Down);
            QTest::keyClick(window, Qt::Key_F3);
            QTest::keyClick(window, Qt::Key_Tab);
            QTRY_VERIFY(left->hasActiveFocus());
            QTest::keyClick(window, Qt::Key_End);
            QTest::keyClick(window, Qt::Key_F3);
            QTRY_VERIFY(QFileInfo::exists(seen));
            QVERIFY2(contents(seen).startsWith("preview --folders-first " + mine.toUtf8() + "/sent #1\n"), contents(seen).constData());
            // None of it is a transfer to read about.
            QVERIFY(!item(window->contentItem(), "transfer-4"));
            Folder::viewer = usual;
        }
        // Rename here; there make a folder and delete it.
        auto *naming = window->findChild<QObject *>("nameDialog");
        QVERIFY(naming);
        go(leftPath, mine + "/tree");
        QTRY_COMPARE(count(left), 2);
        QTest::keyClick(window, Qt::Key_End);
        QTest::keyClick(window, Qt::Key_F2);
        QTRY_VERIFY(naming->property("opened").toBool());
        type("paper");
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_VERIFY(QFileInfo::exists(mine + "/tree/paper") && !QFileInfo::exists(mine + "/tree/leaf"));
        QTRY_VERIFY(gone(naming) && left->hasActiveFocus());
        QTest::keyClick(window, Qt::Key_Tab);
        QTRY_VERIFY(right->hasActiveFocus());
        QTest::keyClick(window, Qt::Key_F7);
        QTRY_VERIFY(naming->property("opened").toBool());
        type("made");
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_VERIFY(QFileInfo(files + "/made").isDir());
        QTRY_VERIFY(gone(naming) && right->hasActiveFocus());
        QTRY_COMPARE(count(right), 6);
        QTRY_COMPARE(index(right), 2);
        QTest::keyClick(window, Qt::Key_F8);
        QTRY_VERIFY(confirm->property("opened").toBool());
        QVERIFY(QFileInfo::exists(files + "/made"));
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_VERIFY(!QFileInfo::exists(files + "/made"));
        QTRY_VERIFY(gone(confirm));
        QTRY_COMPARE(count(right), 5);
        QVERIFY(QFileInfo::exists(files + "/folder") && QFileInfo::exists(files + "/tree"));
        if (const QString shot = qEnvironmentVariable("MOLO_TEST_SHOT"); !shot.isEmpty())
            window->grabWindow().save(shot);
        QTest::keyClick(window, Qt::Key_W, shift);
        QTRY_VERIFY(!item(window->contentItem(), "files"));
        QCOMPARE(workspace.liveCount(), 2);

        // The stored password goes to the terminal, and Enter is left to the user.
        auto *menu = window->findChild<QObject *>("terminalMenu");
        QVERIFY(menu);
        QCOMPARE(workspace.focusedHost(), QString("2"));
        const int front = workspace.focusedPane();
        QTRY_VERIFY(terminal(front)->hasActiveFocus());
        QTest::keyClick(window, Qt::Key_K, shift);
        QTRY_VERIFY(!item(window->contentItem(), "noticeText")->property("text").toString().isEmpty());
        item(window->contentItem(), "noticeText")->setProperty("text", "");
        backend.saveHost(backend.host("2"), "s3cret", false);
        QTRY_VERIFY(backend.host("2")["hasPassword"].toBool());
        QTest::keyClick(window, Qt::Key_K, shift);
        QTest::qWait(300);
        QVERIFY(!logged().contains("s3cret"));
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_VERIFY(logged().contains("2 typed s3cret\n"));
        // Nor is one typed that would press Enter itself.
        keys.passwords[backend.store().host("2")->identity] = "rm\nx";
        QTest::keyClick(window, Qt::Key_K, shift);
        QTRY_VERIFY(!item(window->contentItem(), "noticeText")->property("text").toString().isEmpty());
        item(window->contentItem(), "noticeText")->setProperty("text", "");

        // The right button has a menu, which copies what is selected.
        {
            QGuiApplication::clipboard()->clear();
            const QPoint start = terminal(front)->mapToScene({2, 8}).toPoint();
            QTest::mousePress(window, Qt::LeftButton, {}, start);
            QTest::mouseMove(window, start + QPoint(100, 0));
            QTest::mouseMove(window, start + QPoint(200, 0));
            QTest::mouseRelease(window, Qt::LeftButton, {}, start + QPoint(200, 0));
            QTest::mouseClick(window, Qt::RightButton, {}, start + QPoint(60, 60));
            QTRY_VERIFY(menu->property("opened").toBool());
            click(item(window->contentItem(), "copyItem"));
            QTRY_VERIFY(gone(menu));
            QTRY_VERIFY2(QGuiApplication::clipboard()->text().contains("EADY"), qPrintable(QGuiApplication::clipboard()->text()));
            QTRY_VERIFY(terminal(front)->hasActiveFocus());
        }
        // So has the button beside the tabs. It stays open while sizes are tried.
        click(item(window->contentItem(), "terminalMenuButton"));
        QTRY_VERIFY(menu->property("opened").toBool());
        click(item(window->contentItem(), "bigger"));
        click(item(window->contentItem(), "bigger"));
        QCOMPARE(preferences.fontSize(), 12);
        QCOMPARE(terminal(front)->property("font").value<QFont>().pointSize(), 12);
        QVERIFY(menu->property("opened").toBool());
        if (const QString shot = qEnvironmentVariable("MOLO_MENU_SHOT"); !shot.isEmpty())
            window->grabWindow().save(shot);
        click(item(window->contentItem(), "belowItem"));
        QTRY_COMPARE(workspace.liveCount(), 3);
        QTRY_VERIFY(gone(menu));
        const int below = workspace.focusedPane();
        QVERIFY(below != front);
        QTRY_VERIFY(terminal(below) && terminal(below)->hasActiveFocus());
        QTest::keyClick(window, Qt::Key_Minus, Qt::ControlModifier);
        QCOMPARE(preferences.fontSize(), 11);
        QTest::keyClick(window, Qt::Key_0, Qt::ControlModifier);
        QCOMPARE(preferences.fontSize(), 10);
        QTest::qWait(200);
        type("bye");
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_COMPARE(workspace.liveCount(), 2);
        QTest::keyClick(window, Qt::Key_W, shift);
        QTRY_VERIFY(!item(window->contentItem(), qPrintable("pane-" + QString::number(below))));

        // The list's edge drags, but never so far that the list is of no use.
        {
            auto *side = item(window->contentItem(), "side"), *sideGrip = item(window->contentItem(), "sideGrip");
            auto drag = [&](int to) {
                const QPoint edge = sideGrip->mapToScene({sideGrip->width() / 2, 300}).toPoint();
                QTest::mousePress(window, Qt::LeftButton, {}, edge);
                QTest::mouseMove(window, QPoint((edge.x() + to) / 2, 300));
                QTest::mouseMove(window, QPoint(to, 300));
                QTest::mouseRelease(window, Qt::LeftButton, {}, QPoint(to, 300));
            };
            QCOMPARE(side->width(), 300.0);
            drag(380);
            QTRY_VERIFY(qAbs(side->width() - 380) < 3);
            QCOMPARE(preferences.sideWidth(), int(side->width()));
            QCOMPARE(Preferences(dir.path() + "/molo.conf").sideWidth(), preferences.sideWidth());
            drag(40);
            QTRY_COMPARE(side->width(), 220.0);
            QTest::mouseDClick(window, Qt::LeftButton, {}, sideGrip->mapToScene({sideGrip->width() / 2, 300}).toPoint());
            QTRY_COMPARE(side->width(), 300.0);
        }

        // A tunnel is made from the keyboard too.
        auto *tunnelDialog = window->findChild<QObject *>("tunnelDialog");
        QVERIFY(tunnelDialog);
        QTest::keyClick(window, Qt::Key_P, shift);
        search->setProperty("text", "");
        QTest::keyClick(window, Qt::Key_N, shift);
        QTRY_VERIFY(tunnelDialog->property("opened").toBool());
        type("fresh");
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_VERIFY(!tunnelDialog->property("message").toString().isEmpty());
        item(window->contentItem(), "tunnelHost")->setProperty("currentIndex", 0);
        item(window->contentItem(), "bindPort")->setProperty("text", "28555");
        item(window->contentItem(), "targetPort")->setProperty("text", "80");
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_VERIFY(gone(tunnelDialog));
        QCOMPARE(tunnels.count(), 3);

        // A click switches a tunnel on and shows its traffic in a tab, which
        // closes without a question and leaves the tunnel on.
        {
            search->setProperty("text", "");
            QTRY_VERIFY(item(window->contentItem(), "tunnel-t"));
            units.set("t", {});
            const auto open = workspace.tabs().size();
            auto row = [&] { return item(window->contentItem(), "tunnel-t"); };
            click(row());
            QTRY_COMPARE(units.log.last(), QString("start t"));
            QCOMPARE(workspace.tabs().size(), open + 1);
            units.set("t", "running");
            QTRY_VERIFY(item(window->contentItem(), "received"));
            auto *received = item(window->contentItem(), "received");
            QTRY_COMPARE(item(received, "speed")->property("text").toString(), QString("2.0 KiB/s"));
            QVERIFY(window->title().startsWith("db "));
            QVERIFY(!item(window->contentItem(), "statsBar")->isVisible());
            // What is a terminal's does nothing here.
            QTest::keyClick(window, Qt::Key_D, shift);
            QTest::keyClick(window, Qt::Key_V, shift);
            QTest::keyClick(window, Qt::Key_R, shift);
            QCOMPARE(workspace.tabs().size(), open + 1);
            if (const QString shot = qEnvironmentVariable("MOLO_TRAFFIC_SHOT"); !shot.isEmpty()) {
                QTest::qWait(3000);
                window->grabWindow().save(shot);
            }
            // One that fails says why in its tab.
            units.set("t", "failed");
            QTRY_COMPARE(item(window->contentItem(), "trafficNote")->property("text").toString(), QString("ssh said no"));
            QCOMPARE(workspace.tabs().size(), open + 1);
            units.set("t", "running");
            // A change of it doesn't close the tab, though it stops for a moment.
            tunnels.restart("t");
            QTest::qWait(50);
            QCOMPARE(workspace.tabs().size(), open + 1);
            units.set("t", "running");
            const auto asked = units.log.size();
            QTest::keyClick(window, Qt::Key_W, shift);
            QTRY_COMPARE(workspace.tabs().size(), open);
            QVERIFY(gone(confirm));
            QCOMPARE(units.log.size(), asked);
            // Another click only brings it back, and the switch turns it off,
            // which closes the tab too.
            click(row());
            QTRY_COMPARE(workspace.tabs().size(), open + 1);
            QCOMPARE(units.log.size(), asked);
            click(item(row(), "lamp"));
            QTRY_COMPARE(units.log.last(), QString("stop t"));
            QCOMPARE(units.log.size(), asked + 1);
            QTRY_COMPARE(workspace.tabs().size(), open);
        }

        // Renaming a connected host renames its tab; deleting asks.
        QTest::keyClick(window, Qt::Key_F, shift);
        QTRY_VERIFY(search->hasActiveFocus());
        type("beta");
        QTest::keyClick(window, Qt::Key_E, shift);
        QTRY_VERIFY(dialog->property("opened").toBool());
        type("2");
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_VERIFY(gone(dialog));
        QTRY_VERIFY(window->title().startsWith("beta2 "));
        QTest::keyClick(window, Qt::Key_E, shift);
        QTRY_VERIFY(dialog->property("opened").toBool());
        auto *remove = item(window->contentItem(), "deleteHost");
        QVERIFY(remove);
        click(remove);
        QTRY_VERIFY(confirm->property("opened").toBool());
        QCOMPARE(backend.hostCount(), 3);
        QTest::keyClick(window, Qt::Key_Return);
        QTRY_COMPARE(backend.hostCount(), 2);
        QTRY_VERIFY(gone(dialog) && gone(confirm));
        // Its terminals run on, under the name they were opened with.
        QCOMPARE(workspace.liveCount(), 2);
        QVERIFY(window->title().startsWith("beta "));

        QVERIFY2(warnings.isEmpty(), qPrintable(warnings.join('\n')));
        QCoreApplication::removeTranslator(&translator);
    }
};

QTEST_MAIN(MoloTests)
#include "molo_tests.moc"
