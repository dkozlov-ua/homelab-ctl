#!/bin/sh
# hlc-agent.sh - the Homelab Control agent on a QNAP NAS (QTS, ARM64), as root.
#
#   hlc-agent.sh start | stop | restart | status
#   hlc-agent.sh cli ARGS...        the agent's command line, e.g. cli --show, cli --set-code CODE
#
# autorun.sh runs "hlc-agent.sh start" at boot (install.sh adds it). The agent is built for musl, with Alpine's
# musl loader, C++ runtime and OpenSSL in lib/: QTS's own C library is too old for .NET 10. The agent asks for its
# loader at /tmp/.hlc/ld (tools/set-interpreter.cs), which this script links to lib/ at each start, in a folder
# only root can write to.
#
# Keep this file ASCII with LF line endings: it is read by QTS's BusyBox sh.

DIR=$(cd "$(dirname "$0")" && pwd)
AGENT="$DIR/HomelabCtl.Agent"
PIDFILE=/var/run/homelab-ctl-agent.pid
LOADER_DIR=/tmp/.hlc

loader() {
    # A folder of root's own: nobody else can swap the loader the agent (root) runs.
    if [ ! -L "$LOADER_DIR" ] && [ -d "$LOADER_DIR" ] && [ "$(stat -c %u "$LOADER_DIR")" = 0 ] \
        && [ "$(readlink "$LOADER_DIR/ld")" = "$DIR/lib/ld-musl-aarch64.so.1" ]; then
        return 0
    fi
    rm -rf "$LOADER_DIR"
    mkdir -m 755 "$LOADER_DIR" || return 1
    if [ -L "$LOADER_DIR" ] || [ "$(stat -c %u "$LOADER_DIR")" != 0 ]; then
        echo "Someone else made $LOADER_DIR first: not starting" >&2
        return 1
    fi
    ln -s "$DIR/lib/ld-musl-aarch64.so.1" "$LOADER_DIR/ld"
}

running() {
    [ -f "$PIDFILE" ] && kill -0 "$(cat "$PIDFILE")" 2>/dev/null
}

case "$1" in
    start)
        if running; then
            echo "The agent is running (pid $(cat "$PIDFILE"))"
            exit 0
        fi
        [ "$(id -u)" = 0 ] || { echo "Run it as root (sudo)" >&2; exit 1; }
        loader || exit 1
        LD_LIBRARY_PATH="$DIR/lib" "$AGENT" --config "$DIR/agent.json" </dev/null >/dev/null 2>&1 &
        echo $! > "$PIDFILE"
        sleep 2
        if running; then
            echo "The agent started (pid $(cat "$PIDFILE")); its log: $DIR/agent.log"
        else
            echo "The agent stopped at once; its log says why: $DIR/agent.log" >&2
            exit 1
        fi
        ;;
    stop)
        if running; then
            # SIGTERM: it tells the apps it is going, then exits.
            kill "$(cat "$PIDFILE")"
            for i in 1 2 3 4 5 6 7 8 9 10; do
                running || break
                sleep 1
            done
            if running; then kill -9 "$(cat "$PIDFILE")"; fi
        fi
        rm -f "$PIDFILE"
        echo "The agent is stopped"
        ;;
    restart)
        "$0" stop
        "$0" start
        ;;
    status)
        if running; then
            echo "The agent is running (pid $(cat "$PIDFILE"))"
        else
            echo "The agent isn't running"
            exit 3
        fi
        ;;
    cli)
        shift
        loader || exit 1
        LD_LIBRARY_PATH="$DIR/lib" exec "$AGENT" --config "$DIR/agent.json" "$@"
        ;;
    *)
        echo "Usage: $0 start | stop | restart | status | cli ARGS..." >&2
        exit 2
        ;;
esac
