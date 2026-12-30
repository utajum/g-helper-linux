#!/bin/bash
# G-Helper GPU block helper.
# Manages GPU block artifacts (modprobe + udev) for Eco mode transitions.
# Called by ghelper via sudo (NOPASSWD via /etc/sudoers.d/zz-ghelper-gpu).
#
# Usage:
#   sudo gpu-block-helper.sh write <mode> [backend]
#   sudo gpu-block-helper.sh persist <mode>
#   sudo gpu-block-helper.sh unpersist
#   sudo gpu-block-helper.sh set-backend <backend>
#   sudo gpu-block-helper.sh live-standard
#   sudo gpu-block-helper.sh clear-recovery
#   sudo gpu-block-helper.sh clean
#   sudo gpu-block-helper.sh uninstall
#
# Backends:
#   asus-wmi (default) - boot script writes dgpu_disable=1 via firmware.
#                        Block files are temporary (removed after apply).
#   ebpf               - eBPF LSM filter hides the dGPU; boot re-attaches it.
#   pci                - modprobe block + udev rule are the persistent Eco
#                        state. Boot script never touches firmware sysfs.
set -euo pipefail

PATH=/usr/sbin:/usr/bin:/sbin:/bin
export PATH

MODPROBE_DEST="/etc/modprobe.d/ghelper-gpu-block.conf"
UDEV_DEST="/etc/udev/rules.d/50-ghelper-remove-dgpu.rules"
PCI_DEVICES="/sys/bus/pci/devices"
TRIGGER_DIR="/etc/ghelper"
TRIGGER_DEST="$TRIGGER_DIR/pending-gpu-mode"
PERSISTENT_DEST="$TRIGGER_DIR/persistent-gpu-mode"
BACKEND_DEST="$TRIGGER_DIR/backend"

# The bus entry is a symlink. The kernel follows it before resolving "..",
# so this reads the PCIe switch port even while the MUX routes eDP to the dGPU.
behind_amd_switch() {
    [[ -r "$1/../vendor" && $(< "$1/../vendor") == 0x1002 ]]
}

# True when the internal panel (eDP) is connected to PCI device $1.
drives_panel() {
    local status
    for status in "$1"/drm/card*/card*-eDP-*/status; do
        if [[ -r "$status" && $(< "$status") == connected ]]; then
            return 0
        fi
    done
    return 1
}

# Older Radeon dGPUs (e.g. RX 560X on TUF FX505DY) sit directly on a CPU root
# port without an AMD PCIe switch. Fall back to the non-boot / non-panel check
# only when at least two displays are present, none is NVIDIA, and no Radeon
# is behind its own switch.
amd_fallback_dgpu() {
    local boot_vga
    boot_vga=$(cat "$1/boot_vga" 2>/dev/null || echo "0")
    [[ "$boot_vga" != "1" ]] && ! drives_panel "$1"
}

amd_dgpu_fallback_allowed() {
    [[ -d "$PCI_DEVICES" ]] || return 1
    local dev class vendor displays=0
    for dev in "$PCI_DEVICES"/*; do
        [[ -r "$dev/class" ]] || continue
        read -r class 2>/dev/null < "$dev/class" || continue
        [[ "$class" == 0x03* ]] || continue
        displays=$((displays + 1))
        [[ -r "$dev/vendor" ]] || continue
        read -r vendor 2>/dev/null < "$dev/vendor" || continue
        [[ "$vendor" != 0x10de ]] || return 1
        if [[ "$vendor" == 0x1002 ]] && behind_amd_switch "$dev"; then
            return 1
        fi
    done
    (( displays >= 2 ))
}

previous_amd_slot() {
    local line
    if [[ -f "$MODPROBE_DEST" ]] && line=$(grep -m1 '^# ghelper-amd-slot=' "$MODPROBE_DEST" 2>/dev/null); then
        echo "${line#*=}"
    fi
}

detect_amd_dgpu() {
    AMD_SLOT=""
    IGPU_VENDOR=""
    local fallback=0
    if amd_dgpu_fallback_allowed; then
        fallback=1
    fi
    local dev class vendor slot="" igpu_slot="" displays=0
    for dev in "$PCI_DEVICES"/*; do
        [[ -r "$dev/class" ]] || continue
        read -r class 2>/dev/null < "$dev/class" || continue
        [[ "$class" == 0x03* ]] || continue
        displays=$((displays + 1))
        [[ -r "$dev/vendor" ]] || continue
        read -r vendor 2>/dev/null < "$dev/vendor" || continue
        if [[ "$vendor" != 0x1002 && "$vendor" != 0x8086 ]]; then
            continue
        fi
        slot="${dev##*/}"
        slot="${slot%.*}"
        if [[ "$vendor" == 0x1002 ]] && { behind_amd_switch "$dev" || { (( fallback )) && amd_fallback_dgpu "$dev"; }; }; then
            case "$class" in
                0x030000|0x030200|0x038000) AMD_SLOT="$slot" ;;
            esac
        else
            IGPU_VENDOR="$vendor"
            igpu_slot="$slot"
        fi
    done
    # Reuse a saved slot only when the iGPU is the sole remaining display.
    if [[ "$displays" == 1 && -n "$IGPU_VENDOR" ]]; then
        AMD_SLOT=$(previous_amd_slot)
    elif [[ "$displays" != 2 || -z "$IGPU_VENDOR" ]]; then
        AMD_SLOT=""
    fi
    if [[ ! "$AMD_SLOT" =~ ^0000:[0-9a-f]{2}:[01][0-9a-f]$ || "$AMD_SLOT" == "$igpu_slot" ]]; then
        AMD_SLOT=""
    fi
}

udev_rules() {
    cat << 'GHELPER_EOF' || return 1
# ghelper: remove dGPU PCI devices so no driver can bind
# Only VGA devices expose boot_vga. A missing attribute also fails a != match.
ACTION=="add", SUBSYSTEM=="pci", ATTR{vendor}=="0x10de", ATTR{class}=="0x030000", ATTR{boot_vga}!="1", ATTR{power/control}="auto", ATTR{remove}="1"
ACTION=="add", SUBSYSTEM=="pci", ATTR{vendor}=="0x10de", ATTR{class}=="0x030200", ATTR{power/control}="auto", ATTR{remove}="1"
ACTION=="add", SUBSYSTEM=="pci", ATTR{vendor}=="0x10de", ATTR{class}=="0x040300", ATTR{power/control}="auto", ATTR{remove}="1"
ACTION=="add", SUBSYSTEM=="pci", ATTR{vendor}=="0x10de", ATTR{class}=="0x0c0330", ATTR{power/control}="auto", ATTR{remove}="1"
ACTION=="add", SUBSYSTEM=="pci", ATTR{vendor}=="0x10de", ATTR{class}=="0x0c8000", ATTR{power/control}="auto", ATTR{remove}="1"
GHELPER_EOF
    if [[ -n "$AMD_SLOT" ]]; then
        cat << GHELPER_EOF
ACTION=="add", SUBSYSTEM=="pci", KERNEL=="$AMD_SLOT.*", ATTR{vendor}=="0x1002", ATTR{class}=="0x030000", ATTR{boot_vga}!="1", ATTR{power/control}="auto", ATTR{remove}="1"
ACTION=="add", SUBSYSTEM=="pci", KERNEL=="$AMD_SLOT.*", ATTR{vendor}=="0x1002", ATTR{class}=="0x030200", ATTR{power/control}="auto", ATTR{remove}="1"
ACTION=="add", SUBSYSTEM=="pci", KERNEL=="$AMD_SLOT.*", ATTR{vendor}=="0x1002", ATTR{class}=="0x038000", ATTR{power/control}="auto", ATTR{remove}="1"
ACTION=="add", SUBSYSTEM=="pci", KERNEL=="$AMD_SLOT.*", ATTR{vendor}=="0x1002", ATTR{class}=="0x040300", ATTR{power/control}="auto", ATTR{remove}="1"
GHELPER_EOF
    fi
}

install_udev() {
    local rule
    rule=$(mktemp "$UDEV_DEST.XXXXXX") || return 1
    if udev_rules > "$rule" && chmod 644 "$rule" && mv -fT "$rule" "$UDEV_DEST"; then
        return 0
    fi
    rm -f "$rule"
    return 1
}

remove_udev() {
    rm -f "$UDEV_DEST" || echo "Warning: cannot remove optional udev rule $UDEV_DEST" >&2
}

case "${1:-}" in
    write)
        MODE="${2:-eco}"
        BACKEND="${3:-asus-wmi}"
        case "$MODE" in
            eco|standard|optimized|ultimate) ;;
            *)
                echo "Error: invalid mode '$MODE' (expected: eco|standard|optimized|ultimate)" >&2
                exit 1
                ;;
        esac
        case "$BACKEND" in
            asus-wmi|pci|ebpf) ;;
            *)
                echo "Error: invalid backend '$BACKEND' (expected: asus-wmi|pci|ebpf)" >&2
                exit 1
                ;;
        esac

        mkdir -p "$TRIGGER_DIR"
        # Backend marker, read by ghelper-gpu-boot.sh on every boot.
        # Persistent user preference, survives the clean subcommand.
        echo "$BACKEND" > "$BACKEND_DEST"
        chmod 644 "$BACKEND_DEST"

        trigger=$(mktemp "$TRIGGER_DEST.XXXXXX")
        block=""
        previous=""
        trap 'rm -f "$trigger" "$block" "$previous"' EXIT
        echo "$MODE" > "$trigger"
        chmod 644 "$trigger"

        # ebpf needs the dGPU on the bus: no block files, stale ones are dropped.
        if [[ "$MODE" == "eco" && "$BACKEND" != "ebpf" ]]; then
            # Modprobe block: strongest form, prevents loading by any means.
            detect_amd_dgpu
            block=$(mktemp "$MODPROBE_DEST.XXXXXX")
            cat > "$block" << 'GHELPER_EOF'
# ghelper: block dGPU driver modules for Eco mode
# NVIDIA modules
install nvidia /bin/false
install nvidia_drm /bin/false
install nvidia_modeset /bin/false
install nvidia_uvm /bin/false
install nvidia_wmi_ec_backlight /bin/false
# Open-source NVIDIA driver
install nouveau /bin/false
GHELPER_EOF
            echo "# ghelper-amd-slot=$AMD_SLOT" >> "$block"
            if [[ -n "$AMD_SLOT" && "$IGPU_VENDOR" == 0x8086 ]]; then
                echo 'install amdgpu /bin/false' >> "$block"
            fi
            chmod 644 "$block"
            if [[ -e "$MODPROBE_DEST" || -L "$MODPROBE_DEST" ]]; then
                ln -T "$MODPROBE_DEST" "$block.previous"
                previous="$block.previous"
            fi
            mv -fT "$block" "$MODPROBE_DEST"
            if ! mv -fT "$trigger" "$TRIGGER_DEST"; then
                if [[ -n "$previous" ]]; then
                    previous=""
                    mv -fT "$block.previous" "$MODPROBE_DEST"
                else
                    rm -f "$MODPROBE_DEST"
                fi
                exit 1
            fi

            if ! install_udev; then
                echo "Warning: cannot install optional udev rule $UDEV_DEST" >&2
            fi
        else
            mv -fT "$trigger" "$TRIGGER_DEST"
            rm -f "$MODPROBE_DEST"
            remove_udev
        fi
        ;;
    persist)
        # Write persistent Eco marker. Unlike the one-shot trigger, this
        # survives cleanup so Eco is re-applied on every boot.
        # optimized is ebpf-only: the boot script picks the leg by AC state.
        MODE="${2:-eco}"
        case "$MODE" in
            eco) ;;
            optimized)
                if [[ "$(cat "$BACKEND_DEST" 2>/dev/null)" != "ebpf" ]]; then
                    echo "Error: persist 'optimized' needs the ebpf backend" >&2
                    exit 1
                fi
                ;;
            *)
                echo "Error: persist only supports 'eco' or 'optimized' (got '$MODE')" >&2
                exit 1
                ;;
        esac
        mkdir -p "$TRIGGER_DIR"
        echo "$MODE" > "$PERSISTENT_DEST"
        chmod 644 "$PERSISTENT_DEST"
        ;;
    unpersist)
        # Remove persistent Eco marker.
        rm -f "$PERSISTENT_DEST"
        ;;
    clean)
        # Remove ephemeral artifacts. Backend marker and persistent marker
        # are preserved (removed only by unpersist or uninstall).
        remove_udev
        rm -f "$MODPROBE_DEST" "$TRIGGER_DEST"
        ;;
    uninstall)
        # Full reset: remove everything including backend and persistent markers.
        remove_udev
        rm -f "$MODPROBE_DEST" "$TRIGGER_DEST" "$PERSISTENT_DEST" "$BACKEND_DEST" \
              "$TRIGGER_DIR/gpu-allowed-comms"
        ;;
    set-backend)
        # Update the backend marker. Called from the UI when the user toggles
        # PCI mode so the boot service sees it on the next boot.
        BACKEND="${2:-asus-wmi}"
        case "$BACKEND" in
            asus-wmi|pci|ebpf) ;;
            *)
                echo "Error: invalid backend '$BACKEND' (expected: asus-wmi|pci|ebpf)" >&2
                exit 1
                ;;
        esac
        mkdir -p "$TRIGGER_DIR"
        echo "$BACKEND" > "$BACKEND_DEST"
        chmod 644 "$BACKEND_DEST"
        ;;
    clear-recovery)
        # Drop the boot recovery marker; the app cannot unlink in root-owned /etc/ghelper.
        rm -f "$TRIGGER_DIR/last-recovery"
        ;;
    live-standard)
        # Live recovery from PCI Eco to Standard. Drops block files, reloads
        # udev, rescans PCI bus, and kicks modprobe so the dGPU driver binds.
        # No reboot required.
        remove_udev
        rm -f "$MODPROBE_DEST" "$TRIGGER_DEST" "$PERSISTENT_DEST"
        udevadm control --reload-rules 2>/dev/null || true
        echo 1 > /sys/bus/pci/rescan 2>/dev/null || true
        modprobe nvidia 2>/dev/null || true
        modprobe amdgpu 2>/dev/null || true
        ;;
    *)
        echo "Usage: $0 {write <mode> [backend]|persist <mode>|unpersist|set-backend <backend>|live-standard|clear-recovery|clean|uninstall}" >&2
        exit 1
        ;;
esac
