#pragma once

#include <QString>
#include <QStringList>

#include "store.h"

namespace Ssh {

// Arguments for the system ssh. Server keys Molo learns go into its own
// known_hosts; the user's file is read too, but never written.
//
// Terminals of one host share a connection, so only the first one logs in.
// ssh keeps it in the background, in controlDirectory, for a minute after the
// last one closes; which terminal opened it doesn't matter.
QStringList arguments(const Host &host, const QString &dataDirectory, const QString &controlDirectory);

// Whether ssh is asking for the account's password, rather than for a one-time
// code, a key's passphrase, or whether to trust a new server.
bool asksForPassword(const QString &prompt);
// Whether what is typed should show: yes/no questions, not secrets.
bool echoes(const QString &prompt);

// `molo connect <id>`: becomes ssh, with Molo itself as its askpass. Returns
// only when that fails.
int connect(const QString &hostId, const QString &program);

// ssh runs Molo with the question as its argument and reads the answer from
// stdout. The keyring answers the first password question; anything else, or a
// password the server refused, is asked in the terminal.
bool isAskpass();
int askpass(const QString &prompt);

} // namespace Ssh
