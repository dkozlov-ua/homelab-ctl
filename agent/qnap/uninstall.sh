#!/bin/sh
# uninstall.sh - remove the Homelab Control agent from this QNAP NAS: stops it, takes its line out of autorun.sh,
# and deletes its folder with its configuration and log.
#
#   sudo sh /share/CE_CACHEDEV1_DATA/.homelab-ctl/uninstall.sh
#
# Keep this file ASCII with LF line endings: it is read by QTS's BusyBox sh.

set -e

DIR=$(cd "$(dirname "$0")" && pwd)
MARK="# Homelab Control agent (install.sh)"

[ "$(id -u)" = 0 ] || { echo "Run it as root: sudo sh uninstall.sh" >&2; exit 1; }

"$DIR/hlc-agent.sh" stop || true

if [ -z "$(/sbin/getcfg "" CONFIG_DEV_NODE -f /etc/platform.conf)" ]; then
    BOOT=$(/sbin/hal_app --get_boot_pd port_id=0)
    if [ "$(cat /etc/default_config/BOOT.conf 2>/dev/null)" = TS-NASARM ]; then
        if [ -f /etc/IS_TAS ]; then PARTITION="${BOOT}7"; else PARTITION="${BOOT}5"; fi
    else
        PARTITION="${BOOT}6"
    fi
    MOUNT=/tmp/hlc-config
    mkdir -p "$MOUNT"
    mount -t ext2 "$PARTITION" "$MOUNT"
    if [ -f "$MOUNT/autorun.sh" ]; then sed -i "/^$MARK\$/,/^# end of $MARK\$/d" "$MOUNT/autorun.sh"; fi
    umount "$MOUNT"
    rmdir "$MOUNT"
fi

rm -rf /tmp/.hlc "$DIR"
echo "Removed the agent"
