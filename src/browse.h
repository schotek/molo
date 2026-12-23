#pragma once

#include <QString>

#include "store.h"

// Opens what a tunnel leads to in the desktop's browser.
namespace Browse {

// The address on this computer.
QString url(const Tunnel &tunnel, bool secure);
// Asks the port itself, and goes by the number on the server's side when there
// is no answer in time. Blocks for a few seconds at most.
bool isSecure(const Tunnel &tunnel);
// `molo tunnel opened <id>`: ssh runs it once it is logged in. Tells systemd,
// and has the browser opened the first time, not when a dropped one is back.
int opened(const QString &tunnelId, const QString &program);
// `molo tunnel browse <id>`.
int browse(const QString &tunnelId);

} // namespace Browse
