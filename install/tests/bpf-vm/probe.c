/* Test probe for test-bpf-vm.sh: run() holds one file or process action per command. */
#define _GNU_SOURCE
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <sched.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mount.h>
#include <sys/syscall.h>
#include <sys/wait.h>
#include <unistd.h>

/* Mount dir on target with shifted ids, as containers do. */
static int idmap(const char *dir, const char *target)
{
    static const char ids[] = "0 100000 9\n9 200000 9\n18 300000 9\n27 400000 9\n36 500000 9\n";
    static const char *const maps[] = {"uid_map", "gid_map"};
    char path[64];
    int rc = 0;
    pid_t pid = (pid_t)syscall(SYS_clone, CLONE_NEWUSER | SIGCHLD, 0, 0, 0, 0);
    if (pid == 0)
        return pause();
    for (int i = 0; i < 2; i++)
    {
        snprintf(path, sizeof(path), "/proc/%d/%s", pid, maps[i]);
        int fd = open(path, O_WRONLY);
        rc |= write(fd, ids, sizeof(ids) - 1) < 0;
        close(fd);
    }
    snprintf(path, sizeof(path), "/proc/%d/ns/user", pid);
    struct mount_attr attr = {.attr_set = MOUNT_ATTR_IDMAP, .userns_fd = (unsigned)open(path, O_RDONLY)};
    int tree = open_tree(AT_FDCWD, dir, OPEN_TREE_CLONE);
    rc = rc || mount_setattr(tree, "", AT_EMPTY_PATH, &attr, sizeof(attr)) != 0 ||
         move_mount(tree, "", AT_FDCWD, target, MOVE_MOUNT_F_EMPTY_PATH) != 0;
    kill(pid, SIGKILL);
    return rc;
}

static int run(int argc, char **argv)
{
    if (argc >= 2 && strcmp(argv[0], "open") == 0)
    {
        int fd = open(argv[1], O_RDONLY | O_NONBLOCK);
        if (fd < 0)
        {
            fprintf(stderr, "open %s: %s\n", argv[1], strerror(errno));
            return 1;
        }
        close(fd);
        return 0;
    }
    if (argc >= 2 && strcmp(argv[0], "access") == 0)
        return access(argv[1], F_OK) != 0;
    if (argc >= 3 && strcmp(argv[0], "idmap") == 0)
        return idmap(argv[1], argv[2]);
    if (argc >= 3 && strcmp(argv[0], "list") == 0)
    {
        DIR *d = opendir(argv[1]);
        struct dirent *e;
        int found = 0;
        while (d && (e = readdir(d)))
            found |= strcmp(e->d_name, argv[2]) == 0;
        if (d)
            closedir(d);
        return found ? 0 : 1;
    }
    if (argc >= 2 && strcmp(argv[0], "spawn") == 0)
    {
        pid_t pid = fork();
        if (pid == 0)
        {
            char *env[] = {NULL};
            execve(argv[1], argv + 1, env);
            _exit(127);
        }
        int st = 0;
        waitpid(pid, &st, 0);
        return WIFEXITED(st) ? WEXITSTATUS(st) : 1;
    }
    if (argc >= 3 && strcmp(argv[0], "delay") == 0)
    {
        sleep((unsigned)atoi(argv[1]));
        return run(argc - 2, argv + 2);
    }
    fprintf(stderr, "usage: probe open|access|list|idmap|spawn|delay ...\n");
    return 2;
}

int main(int argc, char **argv)
{
    return run(argc - 1, argv + 1);
}
