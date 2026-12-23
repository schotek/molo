#pragma once

#include <QObject>
#include <QTemporaryDir>

class QQmlEngine;
class Theme;

// The terminal takes its colors from a scheme file it finds by name. This
// writes one from the Omarchy theme, under a new name after each switch,
// because the terminal never reads the same name twice.
class TerminalColors : public QObject {
    Q_OBJECT
    Q_PROPERTY(QString scheme READ scheme NOTIFY changed)

public:
    explicit TerminalColors(Theme *theme, QObject *parent = nullptr);

    // Loads the terminal's QML module, so call it before loading the window.
    void attach(QQmlEngine *engine);

    QString scheme() const { return m_scheme; }

signals:
    void changed();

private:
    void write();
    void announce(const QString &path);

    Theme *m_theme;
    QTemporaryDir m_directory;
    QString m_scheme;
    QString m_library;
    int m_number = 0;
};
