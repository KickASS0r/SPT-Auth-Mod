#!/usr/bin/env bash
# Sets up SPT AUTH for Linux: a systemd service that runs the SPT server, and the command "sptauth".
# Below /home/<name> the server runs as <name>, everywhere else as its own user "sptauth".
# Unpack the package into the SPT folder (the one that contains SPT_Runtime), then: sudo bash install-linux.sh
# Run it again after an update. Remove with: sudo bash install-linux.sh --uninstall
set -euo pipefail

ACCOUNT=sptauth
LIB=/usr/local/lib/sptauth
UNIT=/etc/systemd/system/sptauth.service
TOOL=/usr/local/bin/sptauth
CONFIG=/etc/sptauth/config.json
YES=0 OPEN=0 PORT='' UNINSTALL=0

usage() {
    cat <<'TEXT'
Usage: sudo bash install-linux.sh [options]
  --yes         no questions: install missing packages and .NET 10
  --open        allow connections from other computers
  --port N      port of the server (default: keep the current one)
  --uninstall   remove service and command; SPT, profiles and backups stay
TEXT
}
WORK='' RESUME=0
leave() { # also after an error: no leftovers, and a service that ran before runs again
    if [ -n "$WORK" ]; then rm -rf "$WORK"; fi
    if [ "$RESUME" = 1 ]; then systemctl start sptauth || true; fi
}
trap leave EXIT
fail() { echo "ERROR: $*" >&2; exit 1; }
ask() { # question; true for yes
    [ "$YES" = 1 ] && return 0
    local answer=''
    read -r -p "$1 [y/N] " answer || true
    [[ "$answer" =~ ^[YyJj] ]]
}

while [ $# -gt 0 ]; do
    case "$1" in
        --yes) YES=1 ;;
        --open) OPEN=1 ;;
        --port) shift; PORT="${1:-}"; [[ "$PORT" =~ ^[0-9]{4,5}$ ]] || fail "--port needs a number from 1024 to 65535" ;;
        --uninstall) UNINSTALL=1 ;;
        -h|--help) usage; exit 0 ;;
        *) usage; exit 1 ;;
    esac
    shift
done

[ "$(id -u)" = 0 ] || fail "Please run it as root: sudo bash install-linux.sh"
[ -d /run/systemd/system ] || fail "systemd is not running. On WSL: add [boot] systemd=true to /etc/wsl.conf, then run \"wsl --shutdown\" in Windows."

if [ "$UNINSTALL" = 1 ]; then
    systemctl disable --now sptauth 2>/dev/null || true
    rm -f "$UNIT" "$TOOL"
    rm -rf "$LIB"
    systemctl daemon-reload
    echo "Service and command removed. Still there: the SPT folder, /etc/sptauth, /var/lib/sptauth, /var/backups/sptauth and the user sptauth, if it was created."
    exit 0
fi

# ---------- checks, nothing is changed yet ----------

[ "$(uname -m)" = x86_64 ] || fail "Only x86_64 is supported, this is $(uname -m)."
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)"
RUNTIME="$ROOT/SPT_Runtime"
[ -f "$RUNTIME/SPT.Server.Linux.dll" ] || fail "$RUNTIME/SPT.Server.Linux.dll not found. Unpack the package into the SPT folder and run the script there."
[ -f "$RUNTIME/SPT_Data/configs/http.json" ] || fail "$RUNTIME/SPT_Data is not complete."
[ -f "$ROOT/sptauth-linux/SPT.Auth.Linux" ] || fail "$ROOT/sptauth-linux is missing, please unpack the whole package."
[[ "$ROOT" =~ ^[A-Za-z0-9._/-]+$ ]] || fail "Please use a path with only letters, digits, dot, dash and underscore: $ROOT"
case "$ROOT/" in
    /root/*|/tmp/*|/mnt/?/*) fail "Please move the SPT folder to a place the server can read, e.g. /opt/spt or /home/<name>/spt" ;;
    /home/*/*/)
        # the home folder is closed for other users, so the server runs as the user it belongs to
        home="/home/$(printf '%s' "${ROOT#/home/}" | cut -d/ -f1)"
        ACCOUNT="$(stat -c %U "$home")"
        case "$ACCOUNT" in root|UNKNOWN) fail "$home belongs to $ACCOUNT, it must belong to a normal user." ;; esac ;;
    /home/*) fail "$ROOT is not a folder of its own, e.g. use $ROOT/spt" ;;
    /|/bin/*|/boot/*|/dev/*|/etc/*|/lib*|/proc/*|/run/*|/sbin/*|/sys/*|/usr/*|/opt/|/srv/|/var/) fail "$ROOT is not a folder of its own, e.g. use /opt/spt" ;;
esac

# ---------- .NET 10 and ICU ----------

has_icu() { ldconfig -p 2>/dev/null | grep -q 'libicuuc\.so'; }
install_packages() {
    if command -v apt-get >/dev/null; then
        apt-get update -q
        apt-get install -y -q curl ca-certificates "$(apt-cache search --names-only '^libicu[0-9]+$' | cut -d' ' -f1 | sort -V | tail -n1)"
    elif command -v dnf >/dev/null; then dnf install -y curl ca-certificates libicu
    elif command -v zypper >/dev/null; then zypper --non-interactive install curl ca-certificates libicu-devel
    elif command -v pacman >/dev/null; then pacman -S --needed --noconfirm curl ca-certificates icu
    else fail "Unknown package manager. Please install curl, ca-certificates and ICU (libicu) yourself."
    fi
}
if ! has_icu || ! command -v curl >/dev/null; then
    ask "Install the packages curl, ca-certificates and libicu?" || fail "They are needed."
    install_packages
    has_icu || fail "ICU (libicu) is still missing."
fi

DOTNET=''
has_runtime() { [ -x "$1/dotnet" ] && "$1/dotnet" --list-runtimes 2>/dev/null | grep -q '^Microsoft\.AspNetCore\.App 10\.'; }
if command -v dotnet >/dev/null; then
    found="$(dirname "$(readlink -f "$(command -v dotnet)")")"
    # a .NET below /home cannot be read by the service user
    case "$found" in /home/*|/root/*) ;; *) if has_runtime "$found"; then DOTNET="$found"; fi ;; esac
fi
if [ -z "$DOTNET" ] && has_runtime "$LIB/dotnet"; then DOTNET="$LIB/dotnet"; fi
if [ -z "$DOTNET" ]; then
    ask "The server needs the ASP.NET Core Runtime 10. Download it from Microsoft into $LIB/dotnet?" || fail ".NET 10 is needed."
    WORK="$(mktemp -d)"
    curl -fsSL --proto '=https' https://dot.net/v1/dotnet-install.sh -o "$WORK/dotnet-install.sh"
    bash "$WORK/dotnet-install.sh" --channel 10.0 --runtime aspnetcore --install-dir "$LIB/dotnet" --no-path
    has_runtime "$LIB/dotnet" || fail "The .NET runtime does not start."
    DOTNET="$LIB/dotnet"
fi
echo ".NET: $DOTNET"
echo "The server runs as user $ACCOUNT from $ROOT"
if [ "$ACCOUNT" != sptauth ]; then
    echo
    echo "WARNING: below /home the server shares the rights of the user $ACCOUNT. A hole in a server mod then reaches"
    echo "everything of this user, also this script that you start as root. Safer: put the SPT folder into /opt/spt."
    echo
fi

# the service stops first: nothing it runs may change files while root works with them
UPDATE=0
if [ -f "$UNIT" ]; then
    UPDATE=1
    if systemctl is-active --quiet sptauth; then RESUME=1; fi
    systemctl stop sptauth
fi
if pgrep -f 'SPT\.Server\.Linux' >/dev/null; then fail "An SPT server is still running, please stop it first."; fi

# Outside /home the service has its own user. Files of the installer that this user can change do not run as root.
if [ "$ACCOUNT" = sptauth ] && id sptauth >/dev/null 2>&1; then
    for path in "$ROOT" "$ROOT/install-linux.sh" "$ROOT/sptauth-linux" "$ROOT/sptauth-linux/SPT.Auth.Linux" "$ROOT/sptauth-linux/sptauth.service"; do
        if [ -L "$path" ] || runuser -u sptauth -- test -w "$path"; then
            fail "$path can be changed by the user sptauth. Make it belong to root (sudo chown root:root $path), delete $ROOT/sptauth-linux and unpack the package again."
        fi
    done
fi

# the package must fit the server (4.1 or 5.0)
chmod 0755 "$ROOT/sptauth-linux/SPT.Auth.Linux"
DOTNET_ROOT="$DOTNET" "$ROOT/sptauth-linux/SPT.Auth.Linux" check "$RUNTIME"

# ---------- install ----------

if ! id "$ACCOUNT" >/dev/null 2>&1; then # only ever the user sptauth
    useradd --system --user-group --no-create-home --home-dir /var/lib/sptauth --shell "$(command -v nologin || echo /bin/false)" "$ACCOUNT"
fi

GROUP="$(id -gn "$ACCOUNT")"

# owned by root: "sudo sptauth" must never run a file the server could change
install -d -m 0755 "$LIB" /etc/sptauth
install -m 0755 "$ROOT/sptauth-linux/SPT.Auth.Linux" "$LIB/SPT.Auth.Linux"
cat > "$TOOL" <<TEXT
#!/bin/sh
export DOTNET_ROOT="$DOTNET"
exec "$LIB/SPT.Auth.Linux" "\$@"
TEXT
chmod 0755 "$TOOL"

if [ ! -f "$CONFIG" ]; then
    printf '{\n  "Runtime": "%s",\n  "User": "%s"\n}\n' "$RUNTIME" "$ACCOUNT" > "$CONFIG"
    chmod 0644 "$CONFIG"
elif ! grep -qF "\"Runtime\": \"$RUNTIME\"" "$CONFIG"; then
    fail "$CONFIG belongs to another SPT folder. Change \"Runtime\" there to $RUNTIME, then run the script again."
fi

install -m 0644 "$ROOT/sptauth-linux/sptauth.service" "$UNIT"
sed -i "s|@DOTNET@|$DOTNET|; s|@USER@|$ACCOUNT|; s|@GROUP@|$GROUP|; s|@FOLDER@|$ROOT|" "$UNIT"
install -d -m 0700 -o "$ACCOUNT" -g "$GROUP" /var/backups/sptauth
# not the installer files: root runs them again after an update
chown -R root:root "$ROOT/sptauth-linux" "$ROOT/install-linux.sh"
chown -R "$ACCOUNT:$GROUP" "$RUNTIME"
if [ -d "$ROOT/BepInEx" ]; then chown -R "$ACCOUNT:$GROUP" "$ROOT/BepInEx"; fi
# as the service user: root would follow a link to any file of the system
[ ! -L "$RUNTIME/SPT.Server.Linux" ] || fail "$RUNTIME/SPT.Server.Linux is a link, please delete it and unpack SPT again."
runuser -u "$ACCOUNT" -- chmod 0755 "$RUNTIME/SPT.Server.Linux"
runuser -u "$ACCOUNT" -- test -r "$RUNTIME/SPT.Server.Linux.dll" || fail "The user $ACCOUNT cannot read $RUNTIME, check the rights of the folders above it."

if [ "$OPEN" = 0 ] && [ "$UPDATE" = 0 ] && [ "$YES" = 0 ] && ask "Allow other computers to connect?"; then OPEN=1; fi
if [ "$OPEN" = 1 ]; then "$TOOL" network open ${PORT:+"$PORT"}
elif [ -n "$PORT" ]; then "$TOOL" network local "$PORT"
fi

systemctl daemon-reload
systemctl enable sptauth
RESUME=0
systemctl restart sptauth
cat <<'TEXT'

SPT AUTH is installed, the server is starting now and with every boot.
  sudo sptauth status        state of the server
  sudo sptauth console       live output and commands
  sudo sptauth help          everything else
TEXT
