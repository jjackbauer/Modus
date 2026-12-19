/* Linux diagnostic only. Inside the disposable profile, perturb one save. */
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <signal.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <sys/syscall.h>
#include <unistd.h>

static int used;
static int mode(const char *name) {
    const char *key = getenv("STORAGE_BOUNDARY");
    return !used && key && strcmp(key,name)==0;
}
static void observed(void) {
    used=1;
    syscall(SYS_write,2,"BOUNDARY\n",9);
}
ssize_t write(int fd,const void *data,size_t count) {
    struct stat file;
    if (fd>2 && count>1 && !fstat(fd,&file) && S_ISREG(file.st_mode) &&
        (mode("partialWrite") || mode("writeDeath"))) {
        ssize_t n=syscall(SYS_write,fd,data,count/2);
        if (n>0) {
            int crash=mode("writeDeath");
            observed();
            if(crash) kill(getpid(),SIGKILL);
            errno=ENOSPC;
            return -1;
        }
    }
    return syscall(SYS_write,fd,data,count);
}
int rename(const char *from, const char *to) {
    if (!strncmp(to,"/profile/daymark/tasks.",23)) {
        if(mode("missingTemporary")) {
            if(!unlink(from)) observed();
        } else if(mode("replaceFailure")) {
            observed();
            errno=EACCES;
            return -1;
        } else if(mode("beforeReplace")) {
            observed();
            kill(getpid(),SIGKILL);
        } else if(mode("afterReplace")) {
            int result=syscall(SYS_renameat,AT_FDCWD,from,AT_FDCWD,to);
            if(!result) { observed(); kill(getpid(),SIGKILL); }
            return result;
        }
    }
    return syscall(SYS_renameat,AT_FDCWD,from,AT_FDCWD,to);
}
