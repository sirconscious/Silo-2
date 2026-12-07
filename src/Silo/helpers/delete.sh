#!/usr/bin/env bash
# Every script shares the same header of variables, even ones it does not use.
# shellcheck disable=SC2034
#
# delete.sh - stop a container and remove its network, cgroup and files.
#
# Usage: delete.sh <id>
#
# Fine to call on a container that is already stopped or partly removed.

set -euo pipefail

if [[ $# -ne 1 ]]; then
    echo "usage: delete.sh <id>" >&2
    exit 2
fi

ID=$1
DATA=/var/lib/silo
IMAGE=$DATA/images/alpine
DIR=$DATA/containers/$ID
ROOTFS=$DIR/rootfs
CG=/sys/fs/cgroup/silo/$ID
HELPERS=$(dirname "$(readlink -f "$0")")

# The ID becomes part of the path given to rm -rf below, so it must be exactly
# 12 lowercase hex characters: never something like "../../etc".
if [[ ! $ID =~ ^[0-9a-f]{12}$ ]]; then
    echo "delete.sh: invalid id '$ID' (expected 12 lowercase hex characters)" >&2
    exit 2
fi

# 1. Stop it first (does nothing if already stopped).
bash "$HELPERS/stop.sh" "$ID"

# 2. Remove its network namespace and veth pair (does nothing if they don't
#    exist). After stop.sh, so no process keeps the namespace alive.
bash "$HELPERS/net-remove.sh" "$ID"

# 3. Remove the cgroup. A cgroup is removed with rmdir (its files are virtual).
#    The kernel can take a moment to release it after the last process exits,
#    so retry a few times.
if [[ -d $CG ]]; then
    for _ in $(seq 10); do
        rmdir "$CG" 2>/dev/null && break
        sleep 0.1
    done
    if [[ -d $CG ]]; then
        echo "delete.sh: could not remove cgroup $CG" >&2
        exit 1
    fi
fi

# 4. Safety check. The container's mounts live in its own mount namespace and
#    vanish with it. If one shows up on the host, something leaked, and
#    rm -rf could delete files *through* that mount (for example a host
#    directory bind-mounted inside). Stop and let a human look.
#    (No grep -q: with pipefail, grep -q quitting early could make findmnt fail
#    with SIGPIPE, and the check would wrongly pass.)
if mounts=$(findmnt -rn -o TARGET | grep -F "$DIR"); then
    echo "delete.sh: mounts still active under $DIR, not deleting:" >&2
    echo "$mounts" >&2
    exit 1
fi

# 5. Remove the files, but only inside Silo's containers directory.
if [[ $DIR != /var/lib/silo/containers/* ]]; then
    echo "delete.sh: refusing to delete '$DIR'" >&2
    exit 1
fi
rm -rf "$DIR"
