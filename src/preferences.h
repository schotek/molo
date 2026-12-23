#pragma once

#include <QObject>
#include <QSettings>
#include <QStringList>

// How the user likes the window. Kept at once, in ~/.config/molo/molo.conf.
class Preferences : public QObject {
    Q_OBJECT
    // Of the list beside the terminals, in pixels.
    Q_PROPERTY(int sideWidth READ sideWidth WRITE setSideWidth NOTIFY changed)
    // Of the text in terminals, in points.
    Q_PROPERTY(int fontSize READ fontSize WRITE setFontSize NOTIFY changed)
    // Whether the list says which hosts answer. Off until asked for, because
    // it connects to all of them.
    Q_PROPERTY(bool showAvailability READ showAvailability WRITE setShowAvailability NOTIFY changed)
    // Folders of the list whose hosts are out of sight.
    Q_PROPERTY(QStringList closedFolders READ closedFolders NOTIFY closedFoldersChanged)
    // The same in the list of tunnels: hosts put away hide no running tunnel.
    Q_PROPERTY(QStringList closedTunnelFolders READ closedTunnelFolders NOTIFY closedFoldersChanged)
    Q_PROPERTY(int usualSideWidth MEMBER usualSideWidth CONSTANT)
    Q_PROPERTY(int leastSideWidth MEMBER leastSideWidth CONSTANT)
    Q_PROPERTY(int usualFontSize MEMBER usualFontSize CONSTANT)

public:
    // Tests pass a file of their own.
    explicit Preferences(const QString &file = {}, QObject *parent = nullptr);

    int sideWidth() const { return m_sideWidth; }
    void setSideWidth(int width);
    int fontSize() const { return m_fontSize; }
    void setFontSize(int size);
    bool showAvailability() const { return m_showAvailability; }
    void setShowAvailability(bool show);

    QStringList closedFolders() const { return m_closedFolders; }
    QStringList closedTunnelFolders() const { return m_closedTunnelFolders; }
    Q_INVOKABLE void closeFolder(const QString &folder, bool closed);
    Q_INVOKABLE void closeTunnelFolder(const QString &folder, bool closed);

    const int usualSideWidth = 300;
    const int leastSideWidth = 220;
    const int usualFontSize = 10;

signals:
    void changed();
    // Its own, as the list is laid out again on it.
    void closedFoldersChanged();

private:
    QSettings m_file;
    int m_sideWidth;
    int m_fontSize;
    bool m_showAvailability;
    void close(QStringList *folders, const char *key, const QString &folder, bool closed);

    QStringList m_closedFolders;
    QStringList m_closedTunnelFolders;
};
