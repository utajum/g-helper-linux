/*
 * gpu-helper - single root entry point for g-helper's privileged GPU operations.
 *
 * Installed at /usr/local/lib/ghelper/gpu-helper (root:root 755) and invoked through ONE
 * bare-path sudoers NOPASSWD entry. Every subcommand validates its arguments
 * against a hardcoded whitelist, it just funnels them through one
 * validated dispatcher. No shell is ever invoked; passthrough subcommands
 * execv the real tool directly so exit codes and stderr propagate verbatim.
 *
 * Subcommands:
 *
 *   list [skip_pid]
 *       Enumerate dGPU holders. Output (one TSV line per holder):
 *         <pid>\t<fdCount>\t<uid>\t<comm>\t<libsMapped>\t<serviceUnit>
 *       A /dev/nvidia* mapping with no open fd still pins the driver and is
 *       reported as fdCount=1. serviceUnit is the systemd unit owning the
 *       process (from /proc/<pid>/cgroup) or "-" when not part of a service.
 *
 *   kill <signal> <pid> [pid...]
 *       Service-aware kill. signal is -15 or -9. For each holder pid that
 *       belongs to a systemd unit, stop that unit first (system service via
 *       systemctl stop, user service via runuser ... systemctl --user stop) so
 *       it cannot respawn, then send the signal to the pid regardless.
 *
 *   daemon <stop|start|reset-failed|try-restart> <nvidia-powerd|nvidia-persistenced>
 *       systemctl <verb> <unit> for the two NVIDIA daemons only.
 *
 *   rmmod <module>
 *       rmmod a whitelisted NVIDIA module. stderr/exit pass through so the
 *       caller can parse "not currently loaded" / "Permission denied" etc.
 *
 *   pci-unbind <driver> <bdf> | pci-bind <driver> <bdf>
 *       Write <bdf> to /sys/bus/pci/drivers/<driver>/{unbind,bind}.
 *       driver is restricted to nvidia | snd_hda_intel | amdgpu; bdf is validated.
 *       pci-unbind nvidia waits 5 s for processes with a /dev/nvidia* file open,
 *       then refuses with exit code 4: the driver would never return.
 *
 *   pci-remove <bdf>
 *       Write 1 to /sys/bus/pci/devices/<bdf>/remove to drop the device node
 *       from the bus (AMD dGPU Eco release: unbind then remove each function).
 *       bdf is validated.
 *
 *   amd-pmc <unbind|bind>
 *       Unbind the AMD PMC device (ACPI ids AMDI0005..AMDI000C, AMD0004/5) from
 *       amd_pmc, or bind each unbound one back. Without amd_pmc, s2idle skips
 *       the deep S0i3 hand-off; the 2021 Flow X13 freezes on resume with an
 *       active XG Mobile otherwise.
 *
 *   slot-power <slot> <0|1>
 *       Write <0|1> to /sys/bus/pci/slots/<slot>/power to power a PCIe hotplug
 *       slot off/on. Used to re-power the dGPU's slot on Eco->Standard (a bus
 *       rescan alone cannot wake a slot left at power=0). slot is validated as a
 *       bare slot name; value must be 0 or 1.
 *
 *   pci-power <bdf> <auto|on>
 *       Write <auto|on> to /sys/bus/pci/devices/<bdf>/power/control to set the
 *       device's runtime power management (auto = allow autosuspend). Applied to
 *       the dGPU after Standard re-enable. bdf validated; value auto|on only.
 *
 *   camera <off|on>
 *       Turn off the USB port of each camera (video class interface) by
 *       writing 1 to the port's "disable" file: the camera disconnects as if
 *       unplugged, and the port loses power where the hub supports port power
 *       switching. Works while an app uses the camera. Ports with a user connector
 *       (connect_type hotplug) are skipped. "off" lists the ports in
 *       /run/ghelper/camera-off; "on" writes 0 to them and removes the file.
 *
 *   vulkan-icd <hide|show>
 *       Rename the NVIDIA Vulkan ICD manifest aside (hide, on Eco) or back
 *       (show, on Standard) so Vulkan falls back cleanly to the iGPU while the
 *       dGPU is disabled. Hardcoded path; no-ops if the file is already in the
 *       target state.
 *
 *   smi <flag> [value]
 *       nvidia-smi with a whitelisted write flag (-pl | -lgc | -rgc | -lmc | -rmc).
 *
 *   modprobe nvidia-wmi-ec-backlight | modprobe amdgpu | modprobe nvidia
 *       Load the whitelisted modules only.
 *
 *   nvml-temp
 *       Read GPU temperature, utilization, clocks, VRAM, and P-state via NVML
 *       in a single fast round-trip (~2-5 ms). Output: space-separated
 *       key=value pairs (temp=N util=N clock=N mem-clock=N vram-used=N
 *       vram-total=N pstate=N). Keys are omitted when NVML returns
 *       NOT_SUPPORTED (e.g. Pascal has no power sensor). Designed for the
 *       tray poll path as a lightweight alternative to nvidia-smi (~200 ms).
 *
 *   nvml-clocks <core_mhz> <mem_mhz>
 *       Apply NVIDIA graphics + memory clock offsets at P0 via NVML (root-only).
 *       Prefers the modern per-pstate nvmlDeviceSetClockOffsets API (driver
 *       555+); falls back to the legacy global VF-curve setters on older
 *       drivers. libnvidia-ml.so.1 is dlopen'd so no -dev headers are needed.
 *
 *   nvml-info
 *       Read NVML driver version + current/min/max GPC & Mem clock offsets and
 *       print them as key=value lines (driver=, core-offset=, mem-offset=,
 *       core-range=min,max, mem-range=min,max, lock-gpu=, lock-mem=,
 *       power-mgmt= capability flags). Lets ghelper read the values
 *       without ever opening /dev/nvidia* in its own process (a persistent NVML
 *       handle there would block the live Eco PCI unbind).
 *
 *   nvml-procs
 *       List pids with a live GPU context straight from the driver
 *       (nvmlDeviceGetGraphicsRunningProcesses + ComputeRunningProcesses, all
 *       devices). One "<pid>\t<graphics|compute>" line each. Cross-check
 *       source for the /proc scan; also surfaces MPS clients.
 *
 *   wmi-dsts <devid> | wmi-devs <devid> <ctrl_param> | wmi-probe
 *       Raw asus-nb-wmi debugfs DSTS/DEVS access (root-only debugfs). devid is
 *       restricted to the known GPU / eGPU ACPI device IDs; ctrl_param is the
 *       data value. wmi-probe DSTS-reads all whitelisted IDs, one line each.
 *
 *   ec-fanctl
 *       Manual fan loop over the ASUS EC HealthyTable (the MyASUS fan test
 *       path), on ports 0x25C/0x25D or HID 0B05:4543. Stdin: "probe",
 *       "set <d0> [<d1> [<d2>]]" (duty 0-255 per fan), "quit". One reply
 *       line per command. Quit, EOF, a signal or 5 s without a command
 *       hands the fans back to the BIOS.
 *
 *   lenovo-flip-to-start <0|1>
 *       Write the Lenovo "Flip to Start" FBSWIF UEFI variable (power on when
 *       the lid opens). Hardcoded variable path; clears the efivarfs
 *       immutable flag first. Payload: 4-byte attrs (0x7) + enabled byte.
 *
 *   bpf-caps
 *       Report what the eBPF GPU block needs, one key=value line each:
 *       lsm_active (bpf in the active LSM list), kernel_config (CONFIG_BPF_LSM),
 *       bpffs, libbpf, filter (built into this helper), btf, lockdown, attached.
 *
 *   bpf-block <on|off|status|refresh|allow-comm|deny-comm|list-comms|allow-pid|refused|uninstall> [arg]
 *       eBPF LSM filter that hides the dGPU from applications so it stays in
 *       D3cold. "on" loads and attaches the filter, pins it into bpffs so it
 *       outlives this process, and records the device's files. "off" clears the
 *       gate and removes the pins, which detaches. "refresh" re-resolves the
 *       files after device nodes were recreated. bdf is validated.
 *       "allow-comm"/"deny-comm" edit the user list: a process name or a
 *       KEY=VALUE environment entry. "allow-pid <pid> [force]" allows one
 *       running process and what it starts. "refused" lists denied names.
 *       "uninstall" removes all the backend added: filter, allowed apps,
 *       ebpf boot markers, and the kernel LSM change (as lsm-disable).
 *
 *   lsm-enable
 *       Add bpf to the kernel LSM list via the system's bootloader, so the
 *       filter can attach after a reboot. Handles rpm-ostree, grubby, GRUB and
 *       systemd-boot. Exit 5 = applied, reboot needed; exit 6 = manual steps.
 *
 *   lsm-disable
 *       Undo lsm-enable: remove the lsm= token it added and put back the one it
 *       replaced. Exit 0 = nothing to undo, 5 = reverted, reboot needed,
 *       6 = the token was changed since and is left alone.
 *
 *   msr-uv <mv>
 *       Intel CPU undervolt via the OC mailbox (MSR 0x150), applied to the core
 *       (plane 0) and cache (plane 2) voltage planes. mv is restricted to
 *       [-150, 0] (undervolt only). Prints the decoded readback ("core=<mv>
 *       cache=<mv>") so the caller can verify the offset took effect (a
 *       firmware-locked mailbox reads back 0). Non-persistent; resets on reboot.
 *
 *   msr-uv lock
 *       Print "oc_lock=<0|1> uvp=<0|1>": Overclocking Lock (MSR 0x194 bit 20) and
 *       Undervolt Protection (MSR 0x195 bit 1). Either one makes the firmware
 *       refuse an undervolt. Read-only; a bit that cannot be read prints 0.
 *
 *
 * Sudoers (installed by install.sh, bare path = any subcommand/args):
 *   (root) NOPASSWD: /usr/local/lib/ghelper/gpu-helper
 *
 * Exit codes: 0 success; 1 usage / not-permitted; 2 invalid signal;
 *             3 sysfs write error; 4 feature unavailable on this system;
 *             5 applied, reboot required; 6 manual steps required;
 *             127 exec failure.
 */

#include "gpu-helper.h"

#ifndef GH_HELPER_PATH
#define GH_HELPER_PATH "/usr/sbin:/usr/bin:/sbin:/bin"
#endif

/* ---------- shared utilities ---------- */

/* Log to both syslog (journal, tag "gpu-helper") and stderr (captured by the
 * caller). Keeps a single audit trail of every privileged action the helper
 * performs, visible via `journalctl -t gpu-helper`. */
void glog(int prio, const char *fmt, ...)
{
    va_list ap;
    va_start(ap, fmt);
    vsyslog(prio, fmt, ap);
    va_end(ap);
}

/* Validate done by caller; replace this process with the tool. */
int exec_tool(const char *tool, char *const argv[])
{
    execvp(tool, argv);
    fprintf(stderr, "gpu-helper: exec %s failed: %s\n", tool, strerror(errno));
    return 127;
}

/* fork/exec argv, wait, ignore result (used for service stops in kill). */
void run_cmd(char *const argv[])
{
    pid_t child = fork();
    if (child < 0)
        return;
    if (child == 0)
    {
        int devnull = open("/dev/null", O_WRONLY);
        if (devnull >= 0)
        {
            dup2(devnull, 1);
            dup2(devnull, 2);
        }
        execvp(argv[0], argv);
        _exit(127);
    }
    int status;
    waitpid(child, &status, 0);
}

/* ---------- dispatch ---------- */

#include <sys/file.h>
#include <sys/stat.h>

/* This debugfs ABI takes native u32 values, not strings. A zero acquires
 * a blocker, a one releases it. Never release another client's reference. */
static int gfx_number(const char *path, unsigned expected)
{
    unsigned value;
    FILE *f = fopen(path, "r");
    if (!f) return 0;
    int ok = fscanf(f, "%x", &value) == 1 && value == expected;
    fclose(f);
    return ok;
}

static void gfx_field(int dir, const char *file, const char *key)
{
    uint32_t val;
    int fd = openat(dir, file, O_RDONLY | O_NOFOLLOW);
    if (fd >= 0 && read(fd, &val, sizeof(val)) == sizeof(val))
        printf(" %s=%u", key, val);
    else
        printf(" %s=%s", key, errno == EINVAL || errno == EOPNOTSUPP || errno == ENOENT ?
               "unsupported" : "unavailable");
    if (fd >= 0) close(fd);
}

static int gfxoff(int argc, char **argv)
{
    if (argc != 3) return 64;
    int block = !strcmp(argv[2], "disable"), release = !strcmp(argv[2], "allow");
    if (!block && !release && strcmp(argv[2], "status")) return 64;

    char path[160];
    int card;
    for (card = 0; card < 64; ++card) {
        snprintf(path, sizeof(path), "/sys/class/drm/card%d/device/vendor", card);
        if (!gfx_number(path, 0x1002)) continue;
        snprintf(path, sizeof(path), "/sys/class/drm/card%d/device/device", card);
        if (gfx_number(path, 0x1586)) break;
    }
    if (card == 64) return 3;
    snprintf(path, sizeof(path), "/sys/kernel/debug/dri/%d", card);
    int dir = open(path, O_RDONLY | O_DIRECTORY);
    if (dir < 0) { perror("debugfs"); return 3; }
    int lock = open("/run/ghelper-z13-gfxoff", O_RDWR | O_CREAT | O_NOFOLLOW, 0600);
    if (lock < 0 || flock(lock, LOCK_EX)) { perror("GFXOFF lock"); return 1; }
    int fd = openat(dir, "amdgpu_gfxoff", O_RDONLY | O_NOFOLLOW);
    struct stat st;
    uint32_t state;
    if (fd < 0 || fstat(fd, &st) || read(fd, &state, 4) != 4 || state > 1) {
        perror("GFXOFF read"); return 3;
    }
    close(fd);
    uint64_t token = st.st_ino, owner = 0;
    ssize_t count = pread(lock, &owner, sizeof(owner), 0);
    if (count != 0 && count != sizeof(owner)) return 1;
    int held = owner == token && token != 0;
    const char *action = "unchanged";
    if ((block && !held) || (release && held)) {
        if (release && state) {
            /* The driver has already lost the reference (e.g. reset). */
            action = "cleared-stale";
        } else {
            uint32_t value = release;
            fd = openat(dir, "amdgpu_gfxoff", O_WRONLY | O_NOFOLLOW);
            if (fd < 0 || fstat(fd, &st) || st.st_ino != token || write(fd, &value, 4) != 4) {
                perror("GFXOFF write"); return 1;
            }
            close(fd);
            action = block ? "acquired" : "released";
        }
        owner = block ? token : 0;
        if (pwrite(lock, &owner, sizeof(owner), 0) != sizeof(owner)) {
            perror("GFXOFF ownership unknown"); return 1;
        }
        held = block;
        usleep(250000);
        fd = openat(dir, "amdgpu_gfxoff", O_RDONLY | O_NOFOLLOW);
        if (fd < 0 || read(fd, &state, 4) != 4 || state > 1) {
            perror("GFXOFF readback"); return 1;
        }
        close(fd);
    }
    printf("action=%s blocker=%d driver_allow=%u", action, held, state);
    gfx_field(dir, "amdgpu_gfxoff_status", "hw_state");
    gfx_field(dir, "amdgpu_gfxoff_count", "entries");
    gfx_field(dir, "amdgpu_gfxoff_residency", "residency_x100");
    puts("");
    return (block && state) || (release && !state) ? 2 : 0;
}


/* Restrict the privileged operation to a single amd-pstate-epp governor. */
static int z13_governor(const char *policy)
{
    if (strncmp(policy, "policy", 6) || !policy[6] || strlen(policy)>11 ||
        strspn(policy+6, "0123456789") != strlen(policy+6)) return 64;
    char path[128], buf[64];
    snprintf(path, sizeof(path), "/sys/devices/system/cpu/cpufreq/%s", policy);
    int dir = open(path, O_RDONLY | O_DIRECTORY | O_NOFOLLOW);
    if (dir < 0) return 1;
    int fd = openat(dir, "scaling_driver", O_RDONLY | O_NOFOLLOW);
    if (fd < 0) return 1;
    ssize_t n = read(fd, buf, sizeof(buf)-1);
    close(fd);
    if (n <= 0) return 1;
    buf[n] = 0;
    if (strcmp(buf, "amd-pstate-epp\n") != 0) return 3;
    fd = openat(dir, "scaling_governor", O_WRONLY | O_NOFOLLOW);
    if (fd < 0) { perror("governor"); return 1; }
    int ok = write(fd, "powersave\n", 10) == 10;
    if (!ok) perror("powersave");
    close(fd);
    close(dir);
    return ok ? 0 : 1;
}

int main(int argc, char **argv)
{
    /* Stable PATH for execvp regardless of caller environment. */
    setenv("PATH", GH_HELPER_PATH, 1);
    openlog("gpu-helper", LOG_PID, LOG_DAEMON);

    if (argc >= 2)
    {
        if (strcmp(argv[1], "gfxoff") == 0)
            return gfxoff(argc, argv);
        if (argc == 3 && strcmp(argv[1], "z13-governor") == 0)
            return z13_governor(argv[2]);
        if (strcmp(argv[1], "list") == 0)
            return do_list(argc >= 3 ? atoi(argv[2]) : 0);
        if (strcmp(argv[1], "kill") == 0)
            return do_kill(argc, argv);
        if (strcmp(argv[1], "daemon") == 0)
            return do_daemon(argc, argv);
        if (strcmp(argv[1], "rmmod") == 0)
            return do_rmmod(argc, argv);
        if (strcmp(argv[1], "pci-unbind") == 0)
            return do_pci("unbind", argc, argv);
        if (strcmp(argv[1], "pci-bind") == 0)
            return do_pci("bind", argc, argv);
        if (strcmp(argv[1], "pci-remove") == 0)
            return do_pci_remove(argc, argv);
        if (strcmp(argv[1], "amd-pmc") == 0)
            return do_amd_pmc(argc, argv);
        if (strcmp(argv[1], "slot-power") == 0)
            return do_slot_power(argc, argv);
        if (strcmp(argv[1], "pci-power") == 0)
            return do_pci_power(argc, argv);
        if (strcmp(argv[1], "camera") == 0)
            return do_camera(argc, argv);
        if (strcmp(argv[1], "vulkan-icd") == 0)
            return do_vulkan_icd(argc, argv);
        if (strcmp(argv[1], "egl-vendor") == 0)
            return do_egl_vendor(argc, argv);
        if (strcmp(argv[1], "drm-notify-remove") == 0)
            return do_drm_notify_remove(argc, argv);
        if (strcmp(argv[1], "nvidia-refcnt-holders") == 0)
            return do_nvidia_refcnt_holders();
        if (strcmp(argv[1], "smi") == 0)
            return do_smi(argc, argv);
        if (strcmp(argv[1], "modprobe") == 0)
            return do_modprobe(argc, argv);
        if (strcmp(argv[1], "nvml-clocks") == 0)
            return do_nvml(argc, argv);
        if (strcmp(argv[1], "nvml-temp") == 0)
            return do_nvml_temp();
        if (strcmp(argv[1], "nvml-info") == 0)
            return do_nvml_info();
        if (strcmp(argv[1], "nvml-procs") == 0)
            return do_nvml_procs();
        if (strcmp(argv[1], "wmi-dsts") == 0)
            return do_wmi_dsts(argc, argv);
        if (strcmp(argv[1], "wmi-devs") == 0)
            return do_wmi_devs(argc, argv);
        if (strcmp(argv[1], "wmi-probe") == 0)
            return do_wmi_probe();
        if (strcmp(argv[1], "ec-fanctl") == 0)
            return do_ec_fanctl();
        if (strcmp(argv[1], "msr-uv") == 0)
            return do_msr_uv(argc, argv);
        if (strcmp(argv[1], "lenovo-flip-to-start") == 0)
            return do_lenovo_flip_to_start(argc, argv);
        if (strcmp(argv[1], "bpf-caps") == 0)
            return do_bpf_caps();
        if (strcmp(argv[1], "bpf-block") == 0)
            return do_bpf_block(argc, argv);
        if (strcmp(argv[1], "lsm-enable") == 0)
            return do_lsm_enable(argc, argv);
        if (strcmp(argv[1], "lsm-disable") == 0)
            return do_lsm_disable(argc, argv);
    }

    /* Backward-compatible default: bare numeric arg is the legacy skip_pid. */
    return do_list(argc >= 2 ? atoi(argv[1]) : 0);
}
