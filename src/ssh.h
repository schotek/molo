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

// The same for a tunnel, which logs in on its own.
// It calls program back once it is on.
QStringList tunnelArguments(const Tunnel &tunnel, const Host &host, const QString &dataDirectory, const QString &program);

// For sockets, logs and markers. Only this user can enter it: whoever reaches
// a shared connection's socket is logged in.
QString runtimeDirectory();
bool makeRuntimeDirectory();
// Removes what connections that are over have left there. They can't do it
// themselves: Molo has become ssh by then.
void clearMarkers(const QString &directory);
// What a tunnel leaves there: its log, "tried" once it has started, and "up"
// once it has worked.
QString tunnelFile(const QString &tunnel, const QString &kind);
// The end of its log.
QString lastWords(const QString &tunnel);
// Whether ssh failed in a way that trying again only makes worse: servers lock
// out those who keep bringing a wrong password.
bool isFinal(const QString &lastWords);
inline constexpr int giveUpCode = 78;

// Whether ssh is asking for the account's password, rather than for a one-time
// code, a key's passphrase, or whether to trust a new server.
bool asksForPassword(const QString &prompt);
// Whether what is typed should show: yes/no questions, not secrets.
bool echoes(const QString &prompt);

// `molo connect <id>`: becomes ssh, with Molo itself as its askpass. Returns
// only when that fails.
// With progress, it also says how far it is, as titles of the terminal:
// "molo:" and a phase of SshTalk's, "molo:says" before anything to read, or
// "molo:changed" at the end when the server has another key than before.
int connect(const QString &hostId, const QString &program, bool progress = false);
// `molo tunnel run <id>`: the same, for a tunnel.
int runTunnel(const QString &tunnelId, const QString &program);
// `molo sftp <id>`: speaks SFTP on stdin and stdout, over the connection the
// host's terminals share. It asks nothing, having nobody to ask.
// With progress, stderr also has what ssh -v says, for SshTalk.
int runSftp(const QString &hostId, const QString &program, bool progress = false);

// Runs one command there, for `molo mcp`. It asks nothing either.
int runCommand(const QString &hostId, const QString &command, const QString &program);

// `molo stats <id>`: prints how busy the server is, over a connection that is
// open already. Without one it ends with 255, and never logs in.
int runStats(const QString &hostId, const QString &command, const QString &program);

// ssh runs Molo with the question as its argument and reads the answer from
// stdout. The keyring answers the first password question; anything else, or a
// password the server refused, is asked in the terminal.
bool isAskpass();
int askpass(const QString &prompt);

} // namespace Ssh
