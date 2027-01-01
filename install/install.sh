#!/usr/bin/env bash
set -euo pipefail

# ╔══════════════════════════════════════════════════════════════════════════════╗
# ║  G-HELPER LINUX - DEPLOYMENT SEQUENCE                                       ║
# ║  Installs the latest release (or the local build in dist/) system-wide      ║
# ║  100% idempotent — safe to re-run infinitely                                ║
# ║                                                                              ║
# ║  Install:    curl -sL https://raw.githubusercontent.com/utajum/g-helper-linux/master/install/install.sh | sudo bash
# ║  AppImage:   curl -sL ... | sudo bash -s -- --appimage                       ║
# ║  Uninstall:  curl -sL ... | sudo bash -s -- --uninstall                      ║
# ║  Local:      ./build.sh && sudo ./install/install-local.sh [same options]    ║
# ╚══════════════════════════════════════════════════════════════════════════════╝

# ── Mode selection ─────────────────────────────────────────────────────────────
MODE="install"
SOURCE="remote"
for arg in "$@"; do
    case "$arg" in
        --local)     SOURCE="local" ;;
        --uninstall) MODE="uninstall" ;;
        --appimage)  MODE="appimage" ;;
        --help|-h)
            echo "Usage: $0 [--appimage|--uninstall|--help]"
            echo ""
            echo "  (default)     Full install: binary + system files + permissions + desktop"
            echo "  --appimage    AppImage support: udev rules + sysfs permissions only (no binary)"
            echo "  --uninstall   Remove all installed files"
            exit 0
            ;;
    esac
done

# ── ANSI color matrix ──────────────────────────────────────────────────────────
if [[ -t 1 ]] || [[ "${FORCE_COLOR:-}" == "1" ]]; then
    RED=$'\033[0;91m'
    GREEN=$'\033[0;92m'
    YELLOW=$'\033[0;93m'
    BLUE=$'\033[0;94m'
    MAGENTA=$'\033[0;95m'
    CYAN=$'\033[0;96m'
    DIM=$'\033[2m'
    BOLD=$'\033[1m'
    RESET=$'\033[0m'
else
    RED="" GREEN="" YELLOW="" BLUE="" MAGENTA="" CYAN="" DIM="" BOLD="" RESET=""
fi

# ── Configuration ──────────────────────────────────────────────────────────────
REPO="utajum/g-helper-linux"
INSTALL_DIR="/opt/ghelper"
UDEV_DEST="/etc/udev/rules.d/90-ghelper.rules"
DESKTOP_DEST="/usr/share/applications/ghelper.desktop"
if [[ "$SOURCE" == "local" ]]; then
    SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
    PROJECT_DIR="$(dirname "$SCRIPT_DIR")"
    DIST_DIR="$PROJECT_DIR/dist"
fi

# ── Counters ───────────────────────────────────────────────────────────────────
INJECTED=0
SKIPPED=0
UPDATED=0
CHMOD_APPLIED=0
CHMOD_SKIPPED=0
REMOVED=0

# ── Status display functions ───────────────────────────────────────────────────
_inject()  { echo "  ${GREEN}[INJECT]${RESET}  $1"; ((INJECTED++)) || true; }
_update()  { echo "  ${CYAN}[UPDATE]${RESET}  $1"; ((UPDATED++)) || true; }
_skip()    { echo "  ${DIM}[SKIP]${RESET}    ${DIM}$1${RESET}"; ((SKIPPED++)) || true; }
_chmod()   { echo "  ${MAGENTA}[CHMOD]${RESET}  $1"; ((CHMOD_APPLIED++)) || true; }
_chok()    { echo "  ${DIM}[OK]${RESET}      ${DIM}$1${RESET}"; ((CHMOD_SKIPPED++)) || true; }
_fail()    { echo "  ${RED}[FAIL]${RESET}    $1"; }
_info()    { echo "  ${BLUE}[INFO]${RESET}    $1"; }
_warn()    { echo "  ${YELLOW}[WARN]${RESET}    $1"; }
_remove()  { echo "  ${RED}[REMOVE]${RESET}  $1"; ((REMOVED++)) || true; }
_gone()    { echo "  ${DIM}[GONE]${RESET}    ${DIM}$1 (not present)${RESET}"; }

# ── Typing effect ──────────────────────────────────────────────────────────────
_typeout() {
    local text="$1" delay="${2:-0.02}"
    for ((i=0; i<${#text}; i++)); do
        printf "%s" "${text:$i:1}"
        sleep "$delay"
    done
    echo ""
}

# ── Progress bar ───────────────────────────────────────────────────────────────
_progress_bar() {
    local current=$1 total=$2 width=30 label="${3:-}"
    local pct=$((current * 100 / total))
    local filled=$((current * width / total))
    local empty=$((width - filled))
    local bar=""
    for ((i=0; i<filled; i++)); do bar+="█"; done
    for ((i=0; i<empty; i++)); do bar+="░"; done
    printf "\r  ${CYAN}[%s]${RESET} %3d%% %s " "$bar" "$pct" "$label"
}

# ── Hex step header ───────────────────────────────────────────────────────────
_step() {
    local hex=$1 title="$2"
    echo ""
    echo "${MAGENTA}  ┌──────────────────────────────────────────────────────┐${RESET}"
    echo "${MAGENTA}  │${RESET} ${BOLD}${CYAN}[0x$(printf '%02X' "$hex")]${RESET} ${BOLD}$title${RESET}"
    echo "${MAGENTA}  └──────────────────────────────────────────────────────┘${RESET}"
}

# ── Idempotent file install ────────────────────────────────────────────────────
# Compares source and dest. Skips if identical, updates if different, injects if new.
# Returns 0 if skipped (unchanged), 1 if changed/new.
_install_file() {
    local src="$1" dest="$2" mode="$3" label="$4"
    if [[ -f "$dest" ]]; then
        if { command -v cmp >/dev/null && cmp -s "$src" "$dest"; } \
            || [[ "$(sha256sum < "$src")" == "$(sha256sum < "$dest")" ]]; then
            _skip "$label → already deployed at $dest"
            return 0
        else
            install -m "$mode" "$src" "$dest"
            _update "$label → $dest"
            return 1
        fi
    else
        install -m "$mode" "$src" "$dest"
        _inject "$label → $dest"
        return 1
    fi
}

# ── Idempotent chmod ───────────────────────────────────────────────────────────
_ensure_chmod() {
    local file="$1"
    [[ -f "$file" ]] || return 0
    local current
    current=$(stat -c '%a' "$file" 2>/dev/null || echo "000")
    if [[ "$current" == "666" ]]; then
        _chok "$file"
    else
        chmod 0666 "$file" 2>/dev/null && _chmod "$file" || true
    fi
}

# ── Safe remove helper ─────────────────────────────────────────────────────────
_safe_remove() {
    local path="$1" label="$2"
    if [[ -e "$path" || -L "$path" ]]; then
        rm -rf "$path"
        _remove "$label → $path"
    else
        _gone "$label"
    fi
}

# ── File in the real user's home, owned by that user ───────────────────────────
_user_file() {
    local src="$1" dest="$2" label="$3"
    su -c "mkdir -p '$(dirname "$dest")'" "$REAL_USER"
    if [[ "$dest" == *.desktop ]]; then
        sed "s|^Exec=.*|Exec=$INSTALL_DIR/ghelper|" "$src" > "$dest"
    else
        cp "$src" "$dest"
    fi
    chmod 644 "$dest"
    chown "$REAL_USER:" "$dest"
    _inject "$label → $dest"
}

# Download with curl, or with wget where curl is not installed (Ubuntu Desktop).
_fetch() {
    if command -v curl >/dev/null 2>&1; then
        curl -fsSL "$1" -o "$2"
    else
        wget -qO "$2" "$1"
    fi
}

# ══════════════════════════════════════════════════════════════════════════════
#  BANNER
# ══════════════════════════════════════════════════════════════════════════════

clear 2>/dev/null || true
echo ""

if [[ "$MODE" == "uninstall" ]]; then
    echo "${RED}${BOLD}"
else
    echo "${RED}${BOLD}"
fi
cat << 'BANNER'
     ██████╗       ██╗  ██╗███████╗██╗     ██████╗ ███████╗██████╗
    ██╔════╝       ██║  ██║██╔════╝██║     ██╔══██╗██╔════╝██╔══██╗
    ██║  ███╗█████╗███████║█████╗  ██║     ██████╔╝█████╗  ██████╔╝
    ██║   ██║╚════╝██╔══██║██╔══╝  ██║     ██╔═══╝ ██╔══╝  ██╔══██╗
    ╚██████╔╝      ██║  ██║███████╗███████╗██║     ███████╗██║  ╚██╗
     ╚═════╝       ╚═╝  ╚═╝╚══════╝╚══════╝╚═╝     ╚══════╝╚═╝   ╚═╝
                             ██╗     ██╗███╗   ██╗██╗   ██╗██╗  ██╗ 
                             ██║     ██║████╗  ██║██║   ██║╚██╗██╔╝ 
                             ██║     ██║██╔██╗ ██║██║   ██║ ╚███╔╝  
                             ██║     ██║██║╚██╗██║██║   ██║ ██╔██╗  
                             ███████╗██║██║ ╚████║╚██████╔╝██╔╝ ██╗ 
                             ╚══════╝╚═╝╚═╝  ╚═══╝ ╚═════╝ ╚═╝  ╚═╝ 
BANNER
echo "${RESET}"
echo "${DIM}    ░▒▓█████████████████████████████████████████████████████▓▒░${RESET}"
echo ""

if [[ "$MODE" == "uninstall" ]]; then
    echo "${RED}${BOLD}    ╔══════════════════════════════════════════════════════╗${RESET}"
    echo "${RED}${BOLD}    ║${RESET}  ${BOLD}UNINSTALL SEQUENCE${RESET}                    ${DIM}rev 1.0${RESET}       ${RED}${BOLD}║${RESET}"
    echo "${RED}${BOLD}    ║${RESET}  ${DIM}PROTOCOL: TERMINATE → PURGE → CLEAN${RESET}                 ${RED}${BOLD}║${RESET}"
    echo "${RED}${BOLD}    ╚══════════════════════════════════════════════════════╝${RESET}"
elif [[ "$MODE" == "appimage" ]]; then
    echo "${YELLOW}${BOLD}    ╔══════════════════════════════════════════════════════╗${RESET}"
    echo "${YELLOW}${BOLD}    ║${RESET}  ${BOLD}APPIMAGE SUPPORT MODE${RESET}                 ${DIM}rev 1.0${RESET}       ${YELLOW}${BOLD}║${RESET}"
    echo "${YELLOW}${BOLD}    ║${RESET}  ${DIM}PROTOCOL: INJECT RULES → ARM PERMISSIONS${RESET}            ${YELLOW}${BOLD}║${RESET}"
    echo "${YELLOW}${BOLD}    ╚══════════════════════════════════════════════════════╝${RESET}"
elif [[ "$SOURCE" == "local" ]]; then
    echo "${MAGENTA}${BOLD}    ╔══════════════════════════════════════════════════════╗${RESET}"
    echo "${MAGENTA}${BOLD}    ║${RESET}  ${BOLD}LOCAL DEPLOYMENT SEQUENCE${RESET}              ${DIM}rev 1.0${RESET}       ${MAGENTA}${BOLD}║${RESET}"
    echo "${MAGENTA}${BOLD}    ║${RESET}  ${DIM}PROTOCOL: VERIFY → INJECT → ARM → ACTIVATE${RESET}          ${MAGENTA}${BOLD}║${RESET}"
    echo "${MAGENTA}${BOLD}    ╚══════════════════════════════════════════════════════╝${RESET}"
else
    echo "${CYAN}${BOLD}    ╔══════════════════════════════════════════════════════╗${RESET}"
    echo "${CYAN}${BOLD}    ║${RESET}  ${BOLD}REMOTE DEPLOYMENT SEQUENCE${RESET}            ${DIM}rev 1.0${RESET}       ${CYAN}${BOLD}║${RESET}"
    echo "${CYAN}${BOLD}    ║${RESET}  ${DIM}PROTOCOL: DOWNLOAD → VERIFY → INJECT → ARM${RESET}          ${CYAN}${BOLD}║${RESET}"
    echo "${CYAN}${BOLD}    ╚══════════════════════════════════════════════════════╝${RESET}"
fi
echo ""
sleep 0.3

# ── Root check ─────────────────────────────────────────────────────────────────
if [[ $EUID -ne 0 ]]; then
    echo ""
    echo "${RED}${BOLD}  ╔══[ ACCESS DENIED ]═══════════════════════════════════╗${RESET}"
    echo "${RED}${BOLD}  ║${RESET}  ${RED}INSUFFICIENT PRIVILEGES :: EUID=$EUID${RESET}"
    echo "${RED}${BOLD}  ║${RESET}  ${DIM}This payload requires root access.${RESET}"
    echo "${RED}${BOLD}  ║${RESET}  ${YELLOW}Re-run with:${RESET} sudo $0"
    echo "${RED}${BOLD}  ╚═════════════════════════════════════════════════════╝${RESET}"
    exit 1
fi

REAL_USER=${SUDO_USER:-$(logname 2>/dev/null || true)}

# ══════════════════════════════════════════════════════════════════════════════
#  NixOS BRANCH (declarative: fetch or stage source, edit configuration.nix,
#  nixos-rebuild). NixOS /etc is read-only store symlinks, so the imperative
#  flow below cannot run here.
# ══════════════════════════════════════════════════════════════════════════════

GH_NIX_ROOT="/etc/nixos/ghelper"
GH_NIX_WRAPPER="/etc/nixos/ghelper.nix"
GH_NIX_CONF="/etc/nixos/configuration.nix"

_gh_nix_inject() {
    if grep -q '/etc/nixos/ghelper.nix' "$GH_NIX_CONF"; then
        return 0
    fi
    grep -qE '^[[:space:]]*imports[[:space:]]*=' "$GH_NIX_CONF" || return 1
    sed -i '0,/imports[[:space:]]*=/s|imports[[:space:]]*=|imports =\n    [ /etc/nixos/ghelper.nix ] ++|' "$GH_NIX_CONF"
}

_gh_nix_guidance() {
    echo ""
    _warn "Could not auto-edit $GH_NIX_CONF (no recognizable 'imports = [ ... ]')."
    echo "  ${DIM}Add this to your NixOS configuration, then 'nixos-rebuild switch':${RESET}"
    echo "  ${CYAN}imports = [ $GH_NIX_WRAPPER ];${RESET}"
    echo "  ${DIM}(${GH_NIX_WRAPPER} and ${GH_NIX_ROOT}/ were staged for you.)${RESET}"
}

_gh_nix_write_wrapper() {
    cat > "$GH_NIX_WRAPPER" <<EOF
# Managed by g-helper install script. Safe to delete (also remove the
# matching '[ /etc/nixos/ghelper.nix ] ++' from configuration.nix).
{ ... }:
{
  imports = [ ${GH_NIX_ROOT}/nixos/module.nix ];
  services.ghelper.enable = true;
  users.groups.input.members = [ ${REAL_USER:+\"$REAL_USER\"} ];
}
EOF
}

_gh_nix_fetch() {
    local url="$1" dest="$2"
    curl -fsSL "$url" -o "$dest" || { _fail "fetch failed: $url"; return 1; }
}

_gh_nixos_rebuild() {
    _info "Validating configuration (nixos-rebuild dry-build)..."
    if ! nixos-rebuild dry-build 2>&1 | tail -3; then
        return 1
    fi
    _info "Applying (nixos-rebuild switch)..."
    nixos-rebuild switch 2>&1 | tail -5
}

if [[ -f /etc/NIXOS ]]; then
    _step 1 "NixOS DETECTED - DECLARATIVE DEPLOYMENT"

    if [[ "$MODE" == "uninstall" ]]; then
        # eBPF GPU block: detach the filter and drop its files before the rebuild removes the helper
        if [[ -x /run/current-system/sw/bin/gpu-helper ]]; then
            ebpf_rc=0
            /run/current-system/sw/bin/gpu-helper bpf-block uninstall >/dev/null 2>&1 || ebpf_rc=$?
            if [[ $ebpf_rc -eq 5 ]]; then
                _info "eBPF: kernel LSM setting reverted, reboot to finish"
            fi
        fi
        if [[ -f "$GH_NIX_CONF" ]]; then
            cp "$GH_NIX_CONF" "${GH_NIX_CONF}.bak-ghelper-$(date +%s)"
            sed -i 's|\[ /etc/nixos/ghelper.nix \] ++ ||; s|\[ /etc/nixos/ghelper.nix \] ++||' "$GH_NIX_CONF"
            _remove "configuration.nix import"
        fi
        _safe_remove "$GH_NIX_WRAPPER" "ghelper.nix wrapper"
        _safe_remove "$GH_NIX_ROOT"    "staged source"
        _info "Rebuilding without ghelper..."
        nixos-rebuild switch 2>&1 | tail -5
        echo ""
        _info "${GREEN}Uninstalled from NixOS.${RESET} ${DIM}User config preserved.${RESET}"
        exit 0
    fi

    rm -rf "$GH_NIX_ROOT"
    mkdir -p "$GH_NIX_ROOT"

    # package.nix builds from source, so stage the whole tree.
    if [[ "$SOURCE" == "local" ]]; then
        _info "Staging source under ${GH_NIX_ROOT}/"
        tar -C "$PROJECT_DIR" --exclude-vcs --exclude=./dist --exclude=./build --exclude=bin --exclude=obj \
            --exclude='*.AppImage' -cf - . | tar -C "$GH_NIX_ROOT" -xf -
    else
        _info "Fetching source into ${GH_NIX_ROOT}/"
        GH_NIX_TAG=$(curl -fsSLI -o /dev/null -w '%{url_effective}' "https://github.com/$REPO/releases/latest") || exit 1
        _gh_nix_fetch "https://github.com/$REPO/archive/refs/tags/${GH_NIX_TAG##*/}.tar.gz" "$GH_NIX_ROOT/src.tar.gz" || exit 1
        tar -xzf "$GH_NIX_ROOT/src.tar.gz" -C "$GH_NIX_ROOT" --strip-components=1
        rm -f "$GH_NIX_ROOT/src.tar.gz"
    fi

    _gh_nix_write_wrapper
    _inject "wrapper → $GH_NIX_WRAPPER"

    if [[ ! -f "$GH_NIX_CONF" ]]; then
        _gh_nix_guidance
        exit 0
    fi

    cp "$GH_NIX_CONF" "${GH_NIX_CONF}.bak-ghelper-$(date +%s)"
    if ! _gh_nix_inject; then
        _gh_nix_guidance
        exit 0
    fi
    _inject "import → $GH_NIX_CONF"

    if _gh_nixos_rebuild; then
        echo ""
        _info "${GREEN}G-Helper deployed on NixOS.${RESET} Launch with: ${BOLD}ghelper${RESET}"
        exit 0
    else
        nix_bak=$(ls -t "${GH_NIX_CONF}".bak-ghelper-* 2>/dev/null | head -1)
        [[ -n "$nix_bak" ]] && cp "$nix_bak" "$GH_NIX_CONF"
        _fail "nixos-rebuild failed - configuration.nix restored from backup"
        _gh_nix_guidance
        exit 1
    fi
fi

# ══════════════════════════════════════════════════════════════════════════════
#  UNINSTALL MODE
# ══════════════════════════════════════════════════════════════════════════════

if [[ "$MODE" == "uninstall" ]]; then
    echo "${GREEN}  ▸ ROOT ACCESS${RESET} ${DIM}........................${RESET} ${GREEN}CONFIRMED${RESET}"
    echo "${GREEN}  ▸ USER${RESET} ${DIM}..............................${RESET} ${CYAN}${REAL_USER:-unknown}${RESET}"
    echo ""

    echo "${RED}${BOLD}  ╔══[ CONFIRMATION REQUIRED ]════════════════════════════╗${RESET}"
    echo "${RED}${BOLD}  ║${RESET}  This will remove G-Helper Linux and all system files."
    echo "${RED}${BOLD}  ║${RESET}  If G-Helper added bpf to the kernel LSM list, it is removed too; reboot to finish."
    echo "${RED}${BOLD}  ║${RESET}  ${DIM}User config (~/.config/ghelper) will NOT be removed.${RESET}"
    echo "${RED}${BOLD}  ╚═════════════════════════════════════════════════════════╝${RESET}"
    echo ""
    printf "  ${BOLD}Type ${RED}YES${RESET}${BOLD} to confirm uninstall: ${RESET}"
    # A piped remote script owns stdin, so read the answer from the terminal.
    if [[ "$SOURCE" == "remote" ]]; then read -r confirm < /dev/tty; else read -r confirm; fi
    if [[ "$confirm" != "YES" ]]; then
        echo ""
        echo "  ${YELLOW}Aborted.${RESET}"
        exit 0
    fi
    echo ""

    # ── Stop running process ──
    _step 1 "TERMINATING RUNNING INSTANCES"
    if pgrep -x ghelper &>/dev/null; then
        pkill -x ghelper 2>/dev/null && _info "ghelper process terminated" || _warn "could not kill ghelper"
        sleep 0.5
    else
        _info "${DIM}no running ghelper process found${RESET}"
    fi

    # ── Remove files ──
    _step 2 "PURGING INSTALLED FILES"

    # Disable systemd boot service BEFORE removing its unit file
    if systemctl is-enabled ghelper-gpu-boot.service 2>/dev/null; then
        systemctl disable ghelper-gpu-boot.service 2>/dev/null
        _info "ghelper-gpu-boot.service disabled"
    fi

    # eBPF GPU block: detach the filter and undo the kernel LSM change while the helper exists
    for dir in /usr/local/lib/ghelper /etc/ghelper; do
        [[ -x $dir/gpu-helper ]] || continue
        ebpf_rc=0
        $dir/gpu-helper bpf-block uninstall >/dev/null 2>&1 || ebpf_rc=$?
        if [[ $ebpf_rc -eq 5 ]]; then
            _info "eBPF: kernel LSM setting reverted, reboot to finish"
        fi
        break
    done
    rm -rf /sys/fs/bpf/ghelper 2>/dev/null || true

    _safe_remove "$INSTALL_DIR"                          "install directory ($INSTALL_DIR)"
    _safe_remove "/usr/local/bin/ghelper"                 "symlink"
    _safe_remove "$UDEV_DEST"                             "udev rules"
    _safe_remove "/etc/modules-load.d/ghelper.conf"       "modules-load config"
    _safe_remove "/etc/modules-load.d/ghelper-lenovo.conf"    "modules-load config (legacy)"
    _safe_remove "/etc/systemd/system/ghelper-gpu-boot.service" "GPU boot systemd unit"
    _safe_remove "/usr/local/lib/ghelper"                 "ghelper lib directory"
    _safe_remove "/etc/sudoers.d/zz-ghelper-gpu"          "sudoers rule"
    _safe_remove "/etc/sudoers.d/ghelper-gpu"             "sudoers rule (legacy)"
    _safe_remove "/etc/modprobe.d/ghelper-gpu-block.conf"    "dGPU block (modprobe)"
    _safe_remove "/etc/udev/rules.d/50-ghelper-remove-dgpu.rules" "dGPU block (udev)"
    _safe_remove "/etc/atomic-update.conf.d/ghelper.conf" "SteamOS update keep list"
    _safe_remove "/etc/ghelper"                           "ghelper config dir"
    _safe_remove "$DESKTOP_DEST"                          "desktop entry (system)"

    # Restore the NVIDIA Vulkan ICD if ghelper left it hidden (Eco mode)
    if [[ -f /usr/share/vulkan/icd.d/nvidia_icd.json_inactive && ! -f /usr/share/vulkan/icd.d/nvidia_icd.json ]]; then
        mv -f /usr/share/vulkan/icd.d/nvidia_icd.json_inactive /usr/share/vulkan/icd.d/nvidia_icd.json \
            && _info "restored NVIDIA Vulkan ICD" || true
    fi

    # Older versions of this script wrote these to root's home when /usr was read-only
    _safe_remove ~root/.local/share/applications/ghelper.desktop "desktop entry (root home, legacy)"
    _safe_remove ~root/.local/share/icons/hicolor/256x256/apps/ghelper.png "icon (root home, legacy)"

    # User-local desktop entry
    if [[ -n "$REAL_USER" ]]; then
        _safe_remove "/home/$REAL_USER/.local/share/applications/ghelper.desktop" "desktop entry (user)"
        _safe_remove "/home/$REAL_USER/.config/autostart/ghelper.desktop"          "autostart entry"
        USER_HOME=$(getent passwd "$REAL_USER" | cut -d: -f6) || USER_HOME=""
        if [[ -n "$USER_HOME" ]]; then
            _safe_remove "$USER_HOME/.config/wireplumber/wireplumber.conf.d/51-ghelper-speaker-volume.conf" "speaker volume rule"
            _safe_remove "$USER_HOME/.config/wireplumber/main.lua.d/51-ghelper-speaker-volume.lua" "speaker volume rule (WirePlumber 0.4)"
        fi
    fi

    # Icons
    _safe_remove "/usr/share/icons/hicolor/256x256/apps/ghelper.png" "icon (system, png)"
    _safe_remove "/usr/share/icons/hicolor/64x64/apps/ghelper.png" "icon (system, png legacy)"
    _safe_remove "/usr/share/icons/hicolor/64x64/apps/ghelper.ico" "icon (system, ico legacy)"
    if [[ -n "$REAL_USER" ]]; then
        _safe_remove "/home/$REAL_USER/.local/share/icons/hicolor/256x256/apps/ghelper.png" "icon (user, png)"
        _safe_remove "/home/$REAL_USER/.local/share/icons/hicolor/64x64/apps/ghelper.png" "icon (user, png legacy)"
        _safe_remove "/home/$REAL_USER/.local/share/icons/hicolor/64x64/apps/ghelper.ico" "icon (user, ico legacy)"
    fi

    # ── Reload daemons ──
    _step 3 "RELOADING SYSTEM DAEMONS"
    systemctl daemon-reload 2>/dev/null && _info "systemd daemon-reload" || true
    udevadm control --reload-rules 2>/dev/null && _info "udev daemon reloaded" || true

    # ── Summary ──
    echo ""
    echo ""
    echo "${RED}${BOLD}  ╔════════════════════════════════════════════════════════════════╗${RESET}"
    echo "${RED}${BOLD}  ║                                                                ║${RESET}"
    echo "${RED}${BOLD}  ║  ▓▓▓ UNINSTALL COMPLETE ▓▓▓                                    ║${RESET}"
    echo "${RED}${BOLD}  ║                                                                ║${RESET}"
    echo "${RED}${BOLD}  ╠════════════════════════════════════════════════════════════════╣${RESET}"
    echo "${RED}${BOLD}  ║${RESET}  ${RED}REMOVED: $REMOVED files/directories${RESET}"
    echo "${RED}${BOLD}  ║${RESET}  ${DIM}User config preserved at ~/.config/ghelper/${RESET}"
    echo "${RED}${BOLD}  ║${RESET}  ${DIM}sysfs permissions will reset on next reboot${RESET}"
    echo "${RED}${BOLD}  ║                                                                ║${RESET}"
    echo "${RED}${BOLD}  ╚════════════════════════════════════════════════════════════════╝${RESET}"
    echo ""
    exit 0
fi

# ══════════════════════════════════════════════════════════════════════════════
#  INSTALL / APPIMAGE MODE — common setup
# ══════════════════════════════════════════════════════════════════════════════

echo "${GREEN}  ▸ ROOT ACCESS${RESET} ${DIM}........................${RESET} ${GREEN}CONFIRMED${RESET}"
echo "${GREEN}  ▸ USER${RESET} ${DIM}..............................${RESET} ${CYAN}${REAL_USER:-unknown}${RESET}"
if [[ "$MODE" == "install" ]]; then
    echo "${GREEN}  ▸ TARGET${RESET} ${DIM}............................${RESET} ${CYAN}$INSTALL_DIR/${RESET}"
fi

# The release binary and the AppImage need glibc 2.38 or newer.
if [[ "$SOURCE" == "remote" ]] && command -v getconf >/dev/null 2>&1; then
    libc=$(getconf GNU_LIBC_VERSION 2>/dev/null || true)   # "glibc 2.39", empty on musl
    IFS=. read -r libc_major libc_minor _ <<< "${libc#glibc }"
    if (( ${libc_major:-0} < 2 || (${libc_major:-0} == 2 && ${libc_minor:-0} < 38) )); then
        echo ""
        _fail "G-Helper needs glibc 2.38 or newer (Ubuntu 24.04+, Debian 13+, Fedora 39+, Arch)."
        _fail "This system has ${libc:-no glibc}."
        exit 1
    fi
fi

# ── Temp workspace ─────────────────────────────────────────────────────────────
# Root home, else /tmp, never $TMPDIR: /tmp can be noexec, and the system-file step runs the binary from here.
WORK_DIR=$(mktemp -d -p ~root 2>/dev/null || mktemp -d -p /tmp)
trap 'rm -rf "$WORK_DIR"' EXIT

# ══════════════════════════════════════════════════════════════════════════════
#  [0x01] PAYLOADS: the binary and the few files the app does not install
# ══════════════════════════════════════════════════════════════════════════════

if [[ "$MODE" == "install" ]]; then
    PAYLOADS=(ghelper ghelper.desktop ghelper.png)
else
    PAYLOADS=(90-ghelper.rules)
fi

if [[ "$SOURCE" == "local" ]]; then
    echo "${GREEN}  ▸ SOURCE${RESET} ${DIM}............................${RESET} ${CYAN}$DIST_DIR/${RESET}"
    _step 1 "SCANNING LOCAL BUILD ARTIFACTS"
    for file in "${PAYLOADS[@]}"; do
        if [[ "$file" == "ghelper" ]]; then src="$DIST_DIR/ghelper"; else src="$SCRIPT_DIR/$file"; fi
        if [[ ! -f "$src" ]]; then
            echo ""
            echo "${RED}${BOLD}  ╔══[ BUILD NOT FOUND ]═════════════════════════════════╗${RESET}"
            echo "${RED}${BOLD}  ║${RESET}  ${RED}Missing artifact:${RESET} $src"
            echo "${RED}${BOLD}  ║${RESET}  ${YELLOW}Run ./build.sh first${RESET}"
            echo "${RED}${BOLD}  ║${RESET}  ${DIM}...or use install.sh to download latest release${RESET}"
            echo "${RED}${BOLD}  ╚═════════════════════════════════════════════════════╝${RESET}"
            exit 1
        fi
        cp "$src" "$WORK_DIR/$file"
    done
    _info "Artifacts found: ${GREEN}${#PAYLOADS[@]} files${RESET}"
else
    echo "${GREEN}  ▸ SOURCE${RESET} ${DIM}............................${RESET} ${CYAN}github.com/$REPO${RESET}"
    _step 1 "DOWNLOADING PAYLOADS FROM REMOTE"
    dl_count=0
    for file in "${PAYLOADS[@]}"; do
        ((dl_count++)) || true
        _progress_bar "$dl_count" "${#PAYLOADS[@]}" "Fetching $file..."
        if [[ "$file" == "ghelper" ]]; then
            url="https://github.com/$REPO/releases/latest/download/$file"
        else
            url="https://raw.githubusercontent.com/$REPO/master/install/$file"
        fi
        if ! _fetch "$url" "$WORK_DIR/$file" 2>/dev/null; then
            echo ""
            _fail "Download failed: $file"
            _fail "Check connection → https://github.com/$REPO/releases"
            exit 1
        fi
    done
    echo ""
    _info "All payloads acquired ${GREEN}(${#PAYLOADS[@]} files)${RESET}"
fi

# ══════════════════════════════════════════════════════════════════════════════
#  [0x02] INJECT BINARIES (install mode only)
# ══════════════════════════════════════════════════════════════════════════════

if [[ "$MODE" == "install" ]]; then
    _step 2 "INJECTING BINARIES INTO TARGET"

    mkdir -p "$INSTALL_DIR"

    _install_file "$WORK_DIR/ghelper"             "$INSTALL_DIR/ghelper"             755 "ghelper binary" || true

    # Symlink (ln -sf is already idempotent but we report status)
    if [[ "$(readlink -f /usr/local/bin/ghelper 2>/dev/null)" == "$INSTALL_DIR/ghelper" ]]; then
        _skip "symlink → /usr/local/bin/ghelper already targets $INSTALL_DIR/ghelper"
    elif ! mkdir -p /usr/local/bin 2>/dev/null || [[ ! -w /usr/local/bin ]]; then
        _skip "symlink → /usr/local/bin is read-only, use $INSTALL_DIR/ghelper"
    else
        ln -sf "$INSTALL_DIR/ghelper" /usr/local/bin/ghelper
        _inject "symlink → /usr/local/bin/ghelper"
    fi

    # Fix ownership so the real user can run ghelper without root
    if [[ -n "$REAL_USER" ]]; then
        chown -R "$REAL_USER:" "$INSTALL_DIR"
        _info "ownership → ${BOLD}$REAL_USER${RESET} on $INSTALL_DIR/"
    fi
else
    _info "${DIM}AppImage mode — skipping binary installation${RESET}"
fi

# ══════════════════════════════════════════════════════════════════════════════
#  [0x03] SYSTEM FILES
#  Install mode: the app writes its own embedded copies (helpers, sudoers,
#  udev rules, kernel modules, GPU boot service, menu entry, icon), the same
#  files its startup check and Updates window repair.
# ══════════════════════════════════════════════════════════════════════════════

# ── Discrete-GPU detection ──
# Scan PCI for a discrete VGA/3D function: NVIDIA (0x10de), or AMD (0x1002) that
# is NOT boot_vga (so the APU/iGPU is excluded). In Eco the dGPU is off the
# bus, so the ASUS dgpu_disable / gpu_mux_mode switch and the backend file also
# count, as in the app.
# The GPU boot service is only useful on machines that actually have a dGPU
has_discrete_gpu() {
    local d vendor cls bootvga a
    for d in /sys/bus/pci/devices/*/; do
        [[ -r "$d/class" && -r "$d/vendor" ]] || continue
        cls=$(cat "$d/class" 2>/dev/null)
        [[ "$cls" == 0x0300* || "$cls" == 0x0302* ]] || continue
        vendor=$(cat "$d/vendor" 2>/dev/null)
        [[ "$vendor" == "0x10de" ]] && return 0
        if [[ "$vendor" == "0x1002" ]]; then
            bootvga=$(cat "$d/boot_vga" 2>/dev/null || echo 0)
            [[ "$bootvga" == "1" ]] || return 0
        fi
    done
    for a in dgpu_disable gpu_mux_mode; do
        [[ -e /sys/bus/platform/devices/asus-nb-wmi/$a \
            || -e /sys/devices/platform/asus-nb-wmi/$a \
            || -e /sys/class/firmware-attributes/asus-armoury/attributes/$a/current_value ]] && return 0
    done
    [[ -e /etc/ghelper/backend ]] && return 0
    return 1
}

if [[ "$MODE" == "install" ]]; then
    _step 3 "DEPLOYING SYSTEM FILES"

    IDS="gpu_helper"
    # ryzenadj (AMD SMU tuning) is only useful on AMD Ryzen APUs.
    if grep -q "AuthenticAMD" /proc/cpuinfo && grep -qiE "Ryzen|Custom APU" /proc/cpuinfo; then
        IDS+=",ryzenadj"
    else
        _skip "ryzenadj → no AMD Ryzen CPU detected, skipping"
    fi
    if has_discrete_gpu; then
        IDS+=",gpu_block_helper,gpu_boot_script,gpu_boot_service"
    else
        _skip "GPU boot service → no discrete GPU detected, skipping"
    fi
    # sudoers last: it names the helpers above.
    IDS+=",udev_rules,kernel_modules,desktop,icon,sudoers"

    # HOME is the temp dir, so this root run never writes the user's config.
    # Root runs the root-only temp copy: the user can replace files in $INSTALL_DIR.
    chmod 755 "$WORK_DIR/ghelper"
    apply_rc=0
    HOME="$WORK_DIR" "$WORK_DIR/ghelper" --apply-system-files "$IDS" --desktop-exec "$INSTALL_DIR/ghelper" \
        > "$WORK_DIR/apply.out" 2> "$WORK_DIR/apply.err" || apply_rc=$?
    while read -r line; do
        case "$line" in unchanged*) _skip "$line" ;; *) _inject "$line" ;; esac
    done < "$WORK_DIR/apply.out"
    if [[ $apply_rc -ne 0 ]]; then
        # stderr lines that start with "[" are the app log, not errors.
        while read -r line; do [[ "$line" == \[* ]] || _warn "$line"; done < "$WORK_DIR/apply.err"
        _warn "some system files failed (exit $apply_rc); G-Helper offers to fix them at startup"
    fi
else
    _step 3 "DEPLOYING UDEV RULESET"

    # Always write + reload + trigger udev rules unconditionally.
    # The rules list may grow between releases, and the daemon may not have
    # loaded them even if the file on disk looks the same.
    install -m 644 "$WORK_DIR/90-ghelper.rules" "$UDEV_DEST"
    _inject "udev rules → $UDEV_DEST"

    udevadm control --reload-rules
    _info "udev daemon reloaded"

    if modprobe uinput 2>/dev/null; then
        _info "kernel module loaded → uinput"
    else
        _warn "could not load kernel module → uinput (NumberPad virtual keyboard may be unavailable)"
    fi

    if modprobe i2c-dev 2>/dev/null; then
        _info "kernel module loaded → i2c-dev"
    else
        _warn "could not load kernel module → i2c-dev (NumberPad LED control may be unavailable)"
    fi

    udevadm trigger
    _info "udev trigger fired - re-applying all RUN commands"
fi

# Keyboard remapper needs the input group to grab the integrated keyboard.
if [[ -n "${SUDO_USER:-}" ]] && ! id -nG "$SUDO_USER" | tr ' ' '\n' | grep -qx input; then
    # Fedora Atomic keeps the group in /usr/lib/group; usermod only edits /etc/group.
    grep -q '^input:' /etc/group || grep '^input:' /usr/lib/group >> /etc/group 2>/dev/null || true
    usermod -aG input "$SUDO_USER" \
        && _inject "added $SUDO_USER to 'input' group (keyboard remapper)" \
        || _warn "could not add $SUDO_USER to input group"
fi

# ══════════════════════════════════════════════════════════════════════════════
#  [0x04] ESTABLISH SYSFS ACCESS LAYER
#  `udevadm trigger` sends "change" events to devices only, so the module
#  rules and the cpu "add" rules run at the next boot. Arm their files now.
# ══════════════════════════════════════════════════════════════════════════════

_step 4 "ESTABLISHING SYSFS ACCESS LAYER"

echo "  ${DIM}(permissions reset on reboot — always re-applied)${RESET}"

for f in \
    /sys/devices/platform/asus-nb-wmi/{throttle_thermal_policy,fan_boost_mode,panel_od,ppt_pl1_spl,ppt_pl2_sppt,ppt_fppt,nv_dynamic_boost,nv_temp_target} \
    /sys/bus/platform/devices/asus-nb-wmi/{dgpu_disable,gpu_mux_mode,mini_led_mode} \
    /sys/module/pcie_aspm/parameters/policy \
    /sys/firmware/acpi/platform_profile \
    /sys/devices/system/cpu/intel_pstate/no_turbo \
    /sys/devices/system/cpu/cpufreq/boost \
    /sys/class/leds/asus::kbd_backlight/{brightness,multi_intensity,kbd_rgb_mode,kbd_rgb_state} \
    /sys/class/firmware-attributes/asus-armoury/attributes/*/current_value \
    /sys/class/power_supply/BAT*/charge_control_end_threshold \
    /sys/class/backlight/*/brightness \
    /sys/devices/system/cpu/cpu*/online; do
    _ensure_chmod "$f"
done

# ── Fan curves (hwmon) ──
for hwmon in /sys/class/hwmon/hwmon*; do
    case "$(cat "$hwmon/name" 2>/dev/null)" in
        asus_nb_wmi|asus_custom_fan_curve)
            for f in "$hwmon"/pwm*_auto_point* "$hwmon"/pwm*_enable; do _ensure_chmod "$f"; done ;;
    esac
done

echo ""
_info "sysfs summary: ${GREEN}${CHMOD_APPLIED} armed${RESET} / ${DIM}${CHMOD_SKIPPED} already 0666${RESET}"

# ══════════════════════════════════════════════════════════════════════════════
#  [0x05] USER FILES (install mode only): autostart, plus the menu entry and
#  icon on immutable systems where /usr is read-only
# ══════════════════════════════════════════════════════════════════════════════

if [[ "$MODE" == "install" ]]; then
    _step 5 "AUTOSTART IMPLANT"

    if [[ -n "$REAL_USER" ]]; then
        USER_HOME=$(getent passwd "$REAL_USER" | cut -d: -f6)
        _user_file "$WORK_DIR/ghelper.desktop" "$USER_HOME/.config/autostart/ghelper.desktop" "autostart for user ${BOLD}$REAL_USER${RESET}"
        # Same immutable-OS check as the app (it skips the system copies there).
        if [[ ! -f /etc/NIXOS ]] && { [[ -f /run/ostree-booted ]] || grep -qE '^ID="?steamos"?$' /etc/os-release 2>/dev/null || [[ ! -w /usr ]]; }; then
            DESKTOP_DEST="$USER_HOME/.local/share/applications/ghelper.desktop"
            _user_file "$WORK_DIR/ghelper.desktop" "$DESKTOP_DEST" "desktop entry"
            _user_file "$WORK_DIR/ghelper.png" "$USER_HOME/.local/share/icons/hicolor/256x256/apps/ghelper.png" "icon"
        fi
    else
        _warn "Could not determine real user — skipping autostart"
    fi
fi

# ══════════════════════════════════════════════════════════════════════════════
#  DEPLOYMENT COMPLETE
# ══════════════════════════════════════════════════════════════════════════════

echo ""
echo ""

if [[ "$MODE" == "appimage" ]]; then
    echo "${YELLOW}${BOLD}  ╔════════════════════════════════════════════════════════════════╗${RESET}"
    echo "${YELLOW}${BOLD}  ║                                                                ║${RESET}"
    echo "${YELLOW}${BOLD}  ║  ▓▓▓ APPIMAGE SUPPORT DEPLOYED ▓▓▓                             ║${RESET}"
    echo "${YELLOW}${BOLD}  ║                                                                ║${RESET}"
    echo "${YELLOW}${BOLD}  ╠════════════════════════════════════════════════════════════════╣${RESET}"
    echo "${YELLOW}${BOLD}  ║                                                                ║${RESET}"
    echo "${YELLOW}${BOLD}  ║${RESET}  ${CYAN}0xF0${RESET}  udev      → $UDEV_DEST"
    echo "${YELLOW}${BOLD}  ║                                                                ║${RESET}"
    echo "${YELLOW}${BOLD}  ╠════════════════════════════════════════════════════════════════╣${RESET}"
    echo "${YELLOW}${BOLD}  ║                                                                ║${RESET}"
    echo "${YELLOW}${BOLD}  ║${RESET}  ${GREEN}INJECTED: $INJECTED${RESET}   ${CYAN}UPDATED: $UPDATED${RESET}   ${DIM}SKIPPED: $SKIPPED${RESET}"
    echo "${YELLOW}${BOLD}  ║${RESET}  ${MAGENTA}CHMOD: $CHMOD_APPLIED armed${RESET}   ${DIM}$CHMOD_SKIPPED already set${RESET}"
    echo "${YELLOW}${BOLD}  ║                                                                ║${RESET}"
    echo "${YELLOW}${BOLD}  ╚════════════════════════════════════════════════════════════════╝${RESET}"
    echo ""
    _typeout "${YELLOW}${BOLD}  > HARDWARE ACCESS LAYER READY :: Launch your AppImage now${RESET}" 0.03
else
    echo "${GREEN}${BOLD}  ╔════════════════════════════════════════════════════════════════╗${RESET}"
    echo "${GREEN}${BOLD}  ║                                                                ║${RESET}"
    echo "${GREEN}${BOLD}  ║  ▓▓▓ DEPLOYMENT SEQUENCE COMPLETE ▓▓▓                          ║${RESET}"
    echo "${GREEN}${BOLD}  ║                                                                ║${RESET}"
    echo "${GREEN}${BOLD}  ╠════════════════════════════════════════════════════════════════╣${RESET}"
    echo "${GREEN}${BOLD}  ║                                                                ║${RESET}"
    echo "${GREEN}${BOLD}  ║${RESET}  ${CYAN}0xF0${RESET}  Binary    → $INSTALL_DIR/ghelper"
    echo "${GREEN}${BOLD}  ║${RESET}  ${CYAN}0xF1${RESET}  Symlink   → /usr/local/bin/ghelper"
    echo "${GREEN}${BOLD}  ║${RESET}  ${CYAN}0xF2${RESET}  udev      → $UDEV_DEST"
    echo "${GREEN}${BOLD}  ║${RESET}  ${CYAN}0xF3${RESET}  Desktop   → $DESKTOP_DEST"
    echo "${GREEN}${BOLD}  ║${RESET}  ${CYAN}0xF4${RESET}  Autostart → ~/.config/autostart/ghelper.desktop"
    echo "${GREEN}${BOLD}  ║                                                                ║${RESET}"
    echo "${GREEN}${BOLD}  ╠════════════════════════════════════════════════════════════════╣${RESET}"
    echo "${GREEN}${BOLD}  ║                                                                ║${RESET}"
    echo "${GREEN}${BOLD}  ║${RESET}  ${GREEN}INJECTED: $INJECTED${RESET}   ${CYAN}UPDATED: $UPDATED${RESET}   ${DIM}SKIPPED: $SKIPPED${RESET}"
    echo "${GREEN}${BOLD}  ║${RESET}  ${MAGENTA}CHMOD: $CHMOD_APPLIED armed${RESET}   ${DIM}$CHMOD_SKIPPED already set${RESET}"
    echo "${GREEN}${BOLD}  ║                                                                ║${RESET}"
    echo "${GREEN}${BOLD}  ╚════════════════════════════════════════════════════════════════╝${RESET}"
    echo ""
    _typeout "${GREEN}${BOLD}  > NEURAL LINK ESTABLISHED :: LAUNCH WITH: ghelper${RESET}" 0.03
fi

if [[ "$SOURCE" == "remote" ]]; then
    echo ""
    echo "  ${DIM}To uninstall:${RESET}"
    echo "  ${DIM}curl -sL https://raw.githubusercontent.com/utajum/g-helper-linux/master/install/install.sh | sudo bash -s -- --uninstall${RESET}"
fi

echo ""
