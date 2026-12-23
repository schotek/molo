#include "preferences.h"

#include <QStandardPaths>
#include <algorithm>

namespace {
int sane(int value, int least, int most) { return std::clamp(value, least, most); }
} // namespace

Preferences::Preferences(const QString &file, QObject *parent)
    : QObject(parent),
      m_file(file.isEmpty() ? QStandardPaths::writableLocation(QStandardPaths::GenericConfigLocation) + "/molo/molo.conf" : file,
             QSettings::IniFormat),
      // The file may have been edited by hand.
      m_sideWidth(sane(m_file.value("sideWidth", usualSideWidth).toInt(), leastSideWidth, 2000)),
      m_fontSize(sane(m_file.value("fontSize", usualFontSize).toInt(), 6, 32)),
      m_showAvailability(m_file.value("showAvailability", false).toBool()) {}

void Preferences::setShowAvailability(bool show) {
    if (show == m_showAvailability)
        return;
    m_showAvailability = show;
    m_file.setValue("showAvailability", show);
    emit changed();
}

void Preferences::setSideWidth(int width) {
    width = sane(width, leastSideWidth, 2000);
    if (width == m_sideWidth)
        return;
    m_sideWidth = width;
    m_file.setValue("sideWidth", width);
    emit changed();
}

void Preferences::setFontSize(int size) {
    size = sane(size, 6, 32);
    if (size == m_fontSize)
        return;
    m_fontSize = size;
    m_file.setValue("fontSize", size);
    emit changed();
}
