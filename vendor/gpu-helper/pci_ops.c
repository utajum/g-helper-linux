/* PCI bind/unbind/remove, amd_pmc bind/unbind, slot power, runtime PM, camera USB port off/on for gpu-helper. */
#include "gpu-helper.h"
#include <glob.h>
#include <sys/stat.h>

/* ---------- pci unbind / bind ---------- */

/* Shared with nvidia_ops.c (drm-notify-remove). */
int valid_bdf(const char *s)
{
    /* DDDD:BB:DD.F lowercase hex */
    if (strlen(s) != 12)
        return 0;
    const char fmt[] = "hhhh:hh:hh.h"; /* h=hex, others literal */
    for (int i = 0; i < 12; i++)
    {
        char c = s[i];
        if (fmt[i] == 'h')
        {
            if (!isxdigit((unsigned char)c))
                return 0;
        }
        else if (c != fmt[i])
            return 0;
    }
    return 1;
}

/* The GPU stays: undo drm-notify-remove, so the compositor uses its ports again. */
static void drm_notify_add(const char *bdf)
{
    char pattern[PATH_BUF_SIZE];
    glob_t g;
    snprintf(pattern, sizeof(pattern), "/sys/bus/pci/devices/%s/drm/card*/uevent", bdf);
    if (glob(pattern, 0, NULL, &g) != 0)
        return;
    for (size_t i = 0; i < g.gl_pathc; i++)
    {
        int fd = open(g.gl_pathv[i], O_WRONLY);
        if (fd < 0)
            continue;
        if (write(fd, "add", 3) < 0)
            glog(LOG_WARNING, "%s: write: %s", g.gl_pathv[i], strerror(errno));
        close(fd);
    }
    globfree(&g);
}

int do_pci(const char *action, int argc, char **argv)
{
    if (argc != 4)
    {
        fprintf(stderr, "usage: pci-%s <driver> <bdf>\n", action);
        return 1;
    }
    const char *driver = argv[2];
    const char *bdf = argv[3];
    if (strcmp(driver, "nvidia") != 0 && strcmp(driver, "snd_hda_intel") != 0 && strcmp(driver, "amdgpu") != 0)
    {
        fprintf(stderr, "pci-%s: driver not permitted\n", action);
        return 1;
    }
    if (!valid_bdf(bdf))
    {
        fprintf(stderr, "pci-%s: invalid bdf\n", action);
        return 1;
    }
    char path[PATH_BUF_SIZE];
    snprintf(path, sizeof(path), "/sys/bus/pci/drivers/%s/%s", driver, action);
    int fd = open(path, O_WRONLY);
    if (fd < 0)
    {
        glog(LOG_ERR, "pci-%s %s %s: open failed: %s", action, driver, bdf, strerror(errno));
        fprintf(stderr, "pci-%s: open %s: %s\n", action, path, strerror(errno));
        return 3;
    }
    /* The nvidia driver never returns from the unbind while a process has a /dev/nvidia* file open. */
    if (strcmp(action, "unbind") == 0 && strcmp(driver, "nvidia") == 0)
    {
        char comm[COMM_BUF_SIZE];
        int pid;
        for (int tries = 0; (pid = nvidia_user(comm, sizeof(comm))) != 0; tries++)
        {
            if (tries == 20)
            {
                close(fd);
                drm_notify_add(bdf);
                glog(LOG_ERR, "pci-unbind nvidia %s: refused, %s (pid %d) uses the GPU", bdf, comm, pid);
                fprintf(stderr, "pci-unbind: %s (pid %d) uses the GPU\n", comm, pid);
                return 4;
            }
            usleep(250000);
        }
    }
    ssize_t n = write(fd, bdf, strlen(bdf));
    int werr = errno;
    close(fd);
    if (n < 0)
    {
        glog(LOG_ERR, "pci-%s %s %s: write failed: %s", action, driver, bdf, strerror(werr));
        fprintf(stderr, "pci-%s: write %s: %s\n", action, path, strerror(werr));
        return 3;
    }
    glog(LOG_INFO, "pci-%s %s %s", action, driver, bdf);
    return 0;
}

int do_pci_remove(int argc, char **argv)
{
    if (argc != 3)
    {
        fprintf(stderr, "usage: pci-remove <bdf>\n");
        return 1;
    }
    const char *bdf = argv[2];
    if (!valid_bdf(bdf))
    {
        fprintf(stderr, "pci-remove: invalid bdf\n");
        return 1;
    }
    char path[PATH_BUF_SIZE];
    snprintf(path, sizeof(path), "/sys/bus/pci/devices/%s/remove", bdf);
    int fd = open(path, O_WRONLY);
    if (fd < 0)
    {
        glog(LOG_ERR, "pci-remove %s: open failed: %s", bdf, strerror(errno));
        fprintf(stderr, "pci-remove: open %s: %s\n", path, strerror(errno));
        return 3;
    }
    ssize_t n = write(fd, "1", 1);
    int werr = errno;
    close(fd);
    if (n < 0)
    {
        glog(LOG_ERR, "pci-remove %s: write failed: %s", bdf, strerror(werr));
        fprintf(stderr, "pci-remove: write %s: %s\n", path, strerror(werr));
        return 3;
    }
    glog(LOG_INFO, "pci-remove %s", bdf);
    return 0;
}

/* ---------- amd_pmc unbind / bind ---------- */

/* The test build (-DGH_PMC_TEST=dir) keeps /sys under dir. */
#ifdef GH_PMC_TEST
#define PMC_ROOT GH_PMC_TEST
#else
#define PMC_ROOT ""
#endif
#define PMC_DRIVER PMC_ROOT "/sys/bus/platform/drivers/amd_pmc"
#define PMC_DEVICES PMC_ROOT "/sys/bus/platform/devices"

/* Device name with an amd_pmc ACPI id, e.g. AMDI0005:00. */
static int is_pmc_device(const char *name)
{
    static const char *const ids[] = {"AMDI0005", "AMDI0006", "AMDI0007", "AMDI0008", "AMDI0009",
                                      "AMDI000A", "AMDI000B", "AMDI000C", "AMD0004", "AMD0005"};
    for (size_t i = 0; i < sizeof(ids) / sizeof(ids[0]); i++)
    {
        size_t n = strlen(ids[i]);
        if (strncmp(name, ids[i], n) == 0 && name[n] == ':' && strlen(name + n) <= 4)
            return 1;
    }
    return 0;
}

int do_amd_pmc(int argc, char **argv)
{
    if (argc != 3 || (strcmp(argv[2], "unbind") != 0 && strcmp(argv[2], "bind") != 0))
    {
        fprintf(stderr, "usage: amd-pmc <unbind|bind>\n");
        return 1;
    }
    int unbind = strcmp(argv[2], "unbind") == 0;
    /* unbind: devices bound to amd_pmc. bind: amd_pmc devices without a driver. */
    DIR *d = opendir(unbind ? PMC_DRIVER : PMC_DEVICES);
    if (!d)
        return 0;
    char names[8][NAME_MAX + 1];
    int count = 0;
    struct dirent *e;
    while ((e = readdir(d)) != NULL && count < 8)
    {
        if (!is_pmc_device(e->d_name))
            continue;
        char link[PATH_BUF_SIZE];
        snprintf(link, sizeof(link), "%s/%s/driver", PMC_DEVICES, e->d_name);
        if (!unbind && access(link, F_OK) == 0)
            continue;
        snprintf(names[count++], sizeof(names[0]), "%s", e->d_name);
    }
    closedir(d);

    int rc = 0;
    char path[PATH_BUF_SIZE];
    snprintf(path, sizeof(path), "%s/%s", PMC_DRIVER, argv[2]);
    for (int i = 0; i < count; i++)
    {
        int fd = open(path, O_WRONLY);
        ssize_t n = fd < 0 ? -1 : write(fd, names[i], strlen(names[i]));
        int werr = errno;
        if (fd >= 0)
            close(fd);
        if (n < 0)
        {
            glog(LOG_ERR, "amd-pmc %s %s: %s", argv[2], names[i], strerror(werr));
            fprintf(stderr, "amd-pmc: %s %s: %s\n", argv[2], names[i], strerror(werr));
            rc = 3;
            continue;
        }
        glog(LOG_INFO, "amd-pmc %s %s", argv[2], names[i]);
    }
    return rc;
}

/* ---------- pcie slot power (hotplug) ---------- */

/* Bare slot name: non-empty, only [0-9A-Za-z-], no path separators or dots. */
static int valid_slot(const char *s)
{
    if (s[0] == '\0' || strlen(s) > 32)
        return 0;
    for (const char *p = s; *p; p++)
    {
        char c = *p;
        if (!(isalnum((unsigned char)c) || c == '-'))
            return 0;
    }
    return 1;
}

int do_slot_power(int argc, char **argv)
{
    if (argc != 4)
    {
        fprintf(stderr, "usage: slot-power <slot> <0|1>\n");
        return 1;
    }
    const char *slot = argv[2];
    const char *val = argv[3];
    if (!valid_slot(slot))
    {
        glog(LOG_WARNING, "slot-power: invalid slot: %s", slot);
        fprintf(stderr, "slot-power: invalid slot\n");
        return 1;
    }
    if (strcmp(val, "0") != 0 && strcmp(val, "1") != 0)
    {
        fprintf(stderr, "slot-power: value must be 0 or 1\n");
        return 1;
    }
    char path[PATH_BUF_SIZE];
    snprintf(path, sizeof(path), "/sys/bus/pci/slots/%s/power", slot);
    int fd = open(path, O_WRONLY);
    if (fd < 0)
    {
        glog(LOG_ERR, "slot-power %s %s: open failed: %s", slot, val, strerror(errno));
        fprintf(stderr, "slot-power: open %s: %s\n", path, strerror(errno));
        return 3;
    }
    ssize_t n = write(fd, val, strlen(val));
    int werr = errno;
    close(fd);
    if (n < 0)
    {
        glog(LOG_ERR, "slot-power %s %s: write failed: %s", slot, val, strerror(werr));
        fprintf(stderr, "slot-power: write %s: %s\n", path, strerror(werr));
        return 3;
    }
    glog(LOG_INFO, "slot-power %s %s", slot, val);
    return 0;
}

/* ---------- pci runtime power management (power/control) ---------- */

int do_pci_power(int argc, char **argv)
{
    if (argc != 4)
    {
        fprintf(stderr, "usage: pci-power <bdf> <auto|on>\n");
        return 1;
    }
    const char *bdf = argv[2];
    const char *val = argv[3];
    if (!valid_bdf(bdf))
    {
        fprintf(stderr, "pci-power: invalid bdf\n");
        return 1;
    }
    if (strcmp(val, "auto") != 0 && strcmp(val, "on") != 0)
    {
        fprintf(stderr, "pci-power: value must be auto or on\n");
        return 1;
    }
    char path[PATH_BUF_SIZE];
    snprintf(path, sizeof(path), "/sys/bus/pci/devices/%s/power/control", bdf);
    int fd = open(path, O_WRONLY);
    if (fd < 0)
    {
        glog(LOG_ERR, "pci-power %s %s: open failed: %s", bdf, val, strerror(errno));
        fprintf(stderr, "pci-power: open %s: %s\n", path, strerror(errno));
        return 3;
    }
    ssize_t n = write(fd, val, strlen(val));
    int werr = errno;
    close(fd);
    if (n < 0)
    {
        glog(LOG_ERR, "pci-power %s %s: write failed: %s", bdf, val, strerror(werr));
        fprintf(stderr, "pci-power: write %s: %s\n", path, strerror(werr));
        return 3;
    }
    glog(LOG_INFO, "pci-power %s %s", bdf, val);
    return 0;
}

/* ---------- camera usb port off/on ---------- */

/* The test build (-DGH_CAM_TEST=dir) keeps /sys and /run under dir. */
#ifdef GH_CAM_TEST
#define CAM_ROOT GH_CAM_TEST
#else
#define CAM_ROOT ""
#endif
#define USB_DEVICES CAM_ROOT "/sys/bus/usb/devices"
#define CAM_PORT_PREFIX CAM_ROOT "/sys/devices/"
#define CAM_STATE_DIR CAM_ROOT "/run/ghelper"
#define CAM_STATE CAM_STATE_DIR "/camera-off"
#define CAM_PORTS_MAX 8

static int cam_read(const char *path, char *buf, size_t len)
{
    FILE *f = fopen(path, "r");
    if (!f)
        return 0;
    int ok = fgets(buf, (int)len, f) != NULL;
    fclose(f);
    if (ok)
        buf[strcspn(buf, "\n")] = '\0';
    return ok;
}

static int cam_write(const char *port, const char *val)
{
    char path[PATH_BUF_SIZE];
    snprintf(path, sizeof(path), "%s/disable", port);
    int fd = open(path, O_WRONLY);
    ssize_t n = fd < 0 ? -1 : write(fd, val, strlen(val));
    int werr = errno;
    if (fd >= 0)
        close(fd);
    if (n < 0)
    {
        glog(LOG_ERR, "camera: write %s: %s", path, strerror(werr));
        fprintf(stderr, "camera: write %s: %s\n", path, strerror(werr));
        return 3;
    }
    glog(LOG_INFO, "camera: %s disable=%s", port, val);
    return 0;
}

/* Ports of devices with a video class interface (0e). Ports with a user connector are skipped. */
static int camera_ports(char ports[][PATH_MAX])
{
    int n = 0;
    DIR *d = opendir(USB_DEVICES);
    if (!d)
        return 0;
    struct dirent *e;
    while ((e = readdir(d)) != NULL && n < CAM_PORTS_MAX)
    {
        char path[PATH_MAX + 16], val[16], port[PATH_MAX];
        const char *colon = strchr(e->d_name, ':');
        if (!colon)
            continue;
        snprintf(path, sizeof(path), USB_DEVICES "/%s/bInterfaceClass", e->d_name);
        if (!cam_read(path, val, sizeof(val)) || strcmp(val, "0e") != 0)
            continue;
        snprintf(path, sizeof(path), USB_DEVICES "/%.*s/port", (int)(colon - e->d_name), e->d_name);
        if (!realpath(path, port))
            continue;
        snprintf(path, sizeof(path), "%s/connect_type", port);
        if (cam_read(path, val, sizeof(val)) && strcmp(val, "hotplug") == 0)
            continue;
        int seen = 0;
        for (int i = 0; i < n; i++)
            seen |= strcmp(ports[i], port) == 0;
        if (!seen)
            memcpy(ports[n++], port, sizeof(port));
    }
    closedir(d);
    return n;
}

static int camera_off(void)
{
    char ports[CAM_PORTS_MAX][PATH_MAX];
    int n = camera_ports(ports);
    if (n == 0)
    {
        if (access(CAM_STATE, F_OK) == 0)
            return 0;
        fprintf(stderr, "camera: no USB camera found\n");
        return 4;
    }
    mkdir(CAM_STATE_DIR, 0755);
    FILE *state = fopen(CAM_STATE, "a");
    if (!state)
    {
        fprintf(stderr, "camera: open %s: %s\n", CAM_STATE, strerror(errno));
        return 3;
    }
    int rc = 0;
    for (int i = 0; i < n; i++)
    {
        if (cam_write(ports[i], "1") != 0)
            rc = 3;
        else
            fprintf(state, "%s\n", ports[i]);
    }
    fclose(state);
    return rc;
}

static int camera_on(void)
{
    FILE *state = fopen(CAM_STATE, "r");
    if (!state)
        return 0;
    char port[PATH_MAX];
    int rc = 0;
    while (fgets(port, sizeof(port), state))
    {
        port[strcspn(port, "\n")] = '\0';
        if (strncmp(port, CAM_PORT_PREFIX, strlen(CAM_PORT_PREFIX)) != 0 || strstr(port, "..") || access(port, F_OK) != 0)
            continue;
        if (cam_write(port, "0") != 0)
            rc = 3;
    }
    fclose(state);
    if (rc == 0)
        unlink(CAM_STATE);
    return rc;
}

int do_camera(int argc, char **argv)
{
    if (argc != 3 || (strcmp(argv[2], "off") != 0 && strcmp(argv[2], "on") != 0))
    {
        fprintf(stderr, "usage: camera <off|on>\n");
        return 1;
    }
    return strcmp(argv[2], "off") == 0 ? camera_off() : camera_on();
}
