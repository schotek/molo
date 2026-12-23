#include "terminalcolors.h"

#include <QColor>
#include <QFile>
#include <QLibrary>
#include <QQmlComponent>
#include <QQmlEngine>

#include "theme.h"

TerminalColors::TerminalColors(Theme *theme, QObject *parent) : QObject(parent), m_theme(theme) {}

void TerminalColors::attach(QQmlEngine *engine) {
    // Importing the module points COLORSCHEMES_DIR at its own schemes, so ours
    // can only take over once that has happened.
    QQmlComponent import(engine);
    import.setData("import QtQml\nimport QMLTermWidget\nQtObject {}", {});
    if (import.isError())
        qWarning("The terminal component is missing: %s", qPrintable(import.errorString()));
    qputenv("COLORSCHEMES_DIR", QFile::encodeName(m_directory.path()));

    for (const QString &path : engine->importPathList()) {
        const QString library = path + "/QMLTermWidget/libqmltermwidget.so";
        if (QFile::exists(library)) {
            m_library = library;
            break;
        }
    }

    write();
    connect(m_theme, &Theme::changed, this, &TerminalColors::write);
}

// The terminal lists the scheme files once, on first use, and falls back to
// its default for a name it hasn't seen. Its QML has no way to add one later,
// so a scheme written after that is handed to its manager directly. Should a
// new version drop these functions, open terminals keep their colors until
// Molo restarts.
void TerminalColors::announce(const QString &path) {
    if (m_library.isEmpty())
        return;
    QLibrary library(m_library);
    const auto instance = reinterpret_cast<void *(*)()>(library.resolve("_ZN7Konsole18ColorSchemeManager8instanceEv"));
    const auto load = reinterpret_cast<bool (*)(void *, const QString &)>(
        library.resolve("_ZN7Konsole18ColorSchemeManager21loadCustomColorSchemeERK7QString"));
    if (instance && load)
        load(instance(), path);
}

void TerminalColors::write() {
    const QVariantMap colors = m_theme->colors();
    const QColor background = m_theme->background();
    const QColor foreground = m_theme->foreground();
    // The same mapping as Omarchy's own terminals (default/themed/foot.ini.tpl).
    const struct { const char *section; const char *key; const char *otherwise; } entries[] = {
        {"Color0", "background", "background"},       {"Color0Intense", "muted", "muted"},
        {"Color1", "red", "red"},                     {"Color1Intense", "bright_red", "red"},
        {"Color2", "green", "green"},                 {"Color2Intense", "bright_green", "green"},
        {"Color3", "yellow", "yellow"},               {"Color3Intense", "bright_yellow", "yellow"},
        {"Color4", "blue", "blue"},                   {"Color4Intense", "bright_blue", "blue"},
        {"Color5", "magenta", "magenta"},             {"Color5Intense", "bright_magenta", "magenta"},
        {"Color6", "cyan", "cyan"},                   {"Color6Intense", "bright_cyan", "cyan"},
        {"Color7", "foreground", "foreground"},       {"Color7Intense", "bright_foreground", "foreground"},
        {"Background", "background", "background"},   {"BackgroundIntense", "background", "background"},
        {"Foreground", "foreground", "foreground"},   {"ForegroundIntense", "bright_foreground", "foreground"},
    };
    QByteArray text = "[General]\nDescription=Molo\nOpacity=1\n";
    for (const auto &entry : entries) {
        QColor color = colors.value(entry.key).value<QColor>();
        if (!color.isValid())
            color = colors.value(entry.otherwise).value<QColor>();
        if (!color.isValid())
            color = qstrcmp(entry.otherwise, "background") == 0 ? background : foreground;
        text += QStringLiteral("[%1]\nColor=%2,%3,%4\n").arg(entry.section).arg(color.red()).arg(color.green()).arg(color.blue()).toUtf8();
    }

    const QString name = QStringLiteral("molo-%1").arg(++m_number);
    QFile file(m_directory.filePath(name + ".colorscheme"));
    if (!file.open(QIODevice::WriteOnly) || file.write(text) != text.size())
        return;
    file.close();
    announce(file.fileName());
    m_scheme = name;
    emit changed();
}
