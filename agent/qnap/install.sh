#!/bin/sh
# install.sh - install or update the Homelab Control agent on this QNAP NAS (QTS, ARM64 models such as the TS-x33).
#
#   sudo sh install.sh [CODE_FILE]
#
# Run it from the folder the bundle was unpacked into. It
#   - copies the agent into .homelab-ctl on the default volume (e.g. /share/CE_CACHEDEV1_DATA/.homelab-ctl), which
#     survives restarts and firmware updates (QTS's own folders don't), readable by root only;
#   - sets the homelab code from CODE_FILE (its first line; the file is deleted after), or asks for it (the apps'
#     Settings show it) unless the agent already has one;
#   - adds "hlc-agent.sh start" to autorun.sh on the NAS's boot configuration partition, found the way QTS's own
#     init_nas.sh finds it, and turns on Control Panel > Hardware > General > "Run user defined processes during
#     startup";
#   - starts the agent.
# Running it again updates the agent and keeps its configuration (its ID, the code).
#
# Keep this file ASCII with LF line endings: it is read by QTS's BusyBox sh.

set -e

SRC=$(cd "$(dirname "$0")" && pwd)
MARK="# Homelab Control agent (install.sh)"

fail() {
    echo "$*" >&2
    exit 1
}

[ "$(id -u)" = 0 ] || fail "Run it as root: sudo sh install.sh"
[ "$(uname -m)" = aarch64 ] || fail "This build is for ARM64 NAS models (e.g. TS-x33); this one is $(uname -m)"
[ -x /sbin/getcfg ] || fail "This doesn't look like QTS"

VOLUME=$(/sbin/getcfg SHARE_DEF defVolMP -f /etc/config/def_share.info)
[ -d "$VOLUME" ] || fail "No default volume ($VOLUME)"
DEST="$VOLUME/.homelab-ctl"

# ---- the files ----------------------------------------------------------------
if [ -x "$DEST/hlc-agent.sh" ]; then "$DEST/hlc-agent.sh" stop || true; fi
mkdir -p "$DEST/lib"
chmod 700 "$DEST"
cp "$SRC/HomelabCtl.Agent" "$SRC/hlc-agent.sh" "$SRC/uninstall.sh" "$DEST/"
cp "$SRC"/lib/* "$DEST/lib/"
chmod 755 "$DEST/HomelabCtl.Agent" "$DEST/hlc-agent.sh" "$DEST/uninstall.sh" "$DEST/lib/ld-musl-aarch64.so.1"
echo "Installed the agent in $DEST"

# ---- the code ------------------------------------------------------------------
if [ -n "$1" ]; then
    "$DEST/hlc-agent.sh" cli --set-code-file "$1" || fail "$1 has no homelab code"
    rm -f "$1"
elif "$DEST/hlc-agent.sh" cli --show | grep -q "Homelab code   set"; then
    echo "The agent keeps its homelab code"
else
    printf "Homelab code (the apps' Settings > Homelab code): "
    read -r CODE
    "$DEST/hlc-agent.sh" cli --set-code "$CODE" || fail "Run it again with the code the apps show"
fi

# ---- started at boot -----------------------------------------------------------
config_partition() {
    if [ -n "$(/sbin/getcfg "" CONFIG_DEV_NODE -f /etc/platform.conf)" ]; then
        return 1 # kept on UBI or elsewhere: not this script's business
    fi
    BOOT=$(/sbin/hal_app --get_boot_pd port_id=0)
    if [ "$(cat /etc/default_config/BOOT.conf 2>/dev/null)" = TS-NASARM ]; then
        if [ -f /etc/IS_TAS ]; then echo "${BOOT}7"; else echo "${BOOT}5"; fi
    else
        echo "${BOOT}6"
    fi
}

if PARTITION=$(config_partition); then
    MOUNT=/tmp/hlc-config
    mkdir -p "$MOUNT"
    mount -t ext2 "$PARTITION" "$MOUNT"
    AUTORUN="$MOUNT/autorun.sh"
    if [ ! -f "$AUTORUN" ]; then echo "#!/bin/sh" > "$AUTORUN"; fi
    # Our line once, between our marks; the rest of autorun.sh stays as it was.
    sed -i "/^$MARK\$/,/^# end of $MARK\$/d" "$AUTORUN"
    {
        echo "$MARK"
        echo "\"$DEST/hlc-agent.sh\" start &"
        echo "# end of $MARK"
    } >> "$AUTORUN"
    chmod +x "$AUTORUN"
    umount "$MOUNT"
    rmdir "$MOUNT"
    /sbin/setcfg Misc Autorun TRUE
    echo "autorun.sh on $PARTITION starts the agent at boot"
else
    echo "This model keeps autorun.sh elsewhere: add this line to it to start the agent at boot:" >&2
    echo "  \"$DEST/hlc-agent.sh\" start &" >&2
fi

# ---- running -------------------------------------------------------------------
"$DEST/hlc-agent.sh" start
"$DEST/hlc-agent.sh" cli --show
