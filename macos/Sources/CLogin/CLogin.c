#include "CLogin.h"
#include <libproc.h>
#include <readpassphrase.h>
#include <stdio.h>
#include <string.h>
#include <unistd.h>

static pid_t parentOf(pid_t pid, const char *executable) {
    char path[PROC_PIDPATHINFO_MAXSIZE];
    struct proc_bsdinfo info;
    if (proc_pidpath(pid, path, sizeof(path)) <= 0 || strcmp(path, executable) != 0 ||
        proc_pidinfo(pid, PROC_PIDTBSDINFO, 0, &info, sizeof(info)) != sizeof(info))
        return -1;
    return info.pbi_ppid;
}

// Never serve a direct invocation, an SSH proxy jump or an unrelated SSH client.
bool molo_ssh_parent(pid_t application) {
    pid_t parent = parentOf(getppid(), "/usr/bin/ssh");
    if (parent > 1 && parent != application)
        parent = parentOf(parent, "/usr/bin/sftp");
    char self[PROC_PIDPATHINFO_MAXSIZE], app[PROC_PIDPATHINFO_MAXSIZE];
    return application > 1 && parent == application &&
           proc_pidpath(getpid(), self, sizeof(self)) > 0 &&
           proc_pidpath(application, app, sizeof(app)) > 0 && strcmp(self, app) == 0;
}

int molo_prompt(const char *prompt, bool echo) {
    char input[4096];
    int flags = RPP_REQUIRE_TTY | (echo ? RPP_ECHO_ON : RPP_ECHO_OFF);
    if (!readpassphrase(prompt, input, sizeof(input), flags))
        return 1;
    int status = puts(input);
    memset_s(input, sizeof(input), 0, sizeof(input));
    return status < 0;
}
