#!/usr/bin/env bash
# Every script shares the same header of variables, even ones it does not use.
# shellcheck disable=SC2034
#
# stop.sh - kill every process of a container.
#
# Usage: stop.sh <id>
#
# Fine to call on a container that is already stopped (does nothing).

set -euo pipefail

if [[ $# -ne 1 ]]; then
    echo "usage: stop.sh <id>" >&2
    exit 2
fi

ID=$1
DATA=/var/lib/silo
IMAGE=$DATA/images/alpine
DIR=$DATA/containers/$ID
ROOTFS=$DIR/rootfs
CG=/sys/fs/cgroup/silo/$ID
HELPERS=$(dirname "$(readlink -f "$0")")

# The ID becomes part of paths, so it must be exactly 12 lowercase hex characters.
if [[ ! $ID =~ ^[0-9a-f]{12}$ ]]; then
    echo "stop.sh: invalid id '$ID' (expected 12 lowercase hex characters)" >&2
    exit 2
fi

# 1. Nothing to do if there is no cgroup or no process in it. (cgroup files
#    always report a size of 0, so we read the content instead of using -s.)
if [[ ! -d $CG || -z $(cat "$CG/cgroup.procs") ]]; then
    rm -f "$DIR/pid"
    exit 0
fi

# 2. SIGKILL every process in the cgroup at once. A polite SIGTERM doesn't
#    work: the container's PID 1 ignores every signal it has no handler for
#    (the kernel protects a PID namespace's init), and tail has none.
echo 1 > "$CG/cgroup.kill"

# 3. Killing is asynchronous: wait until the cgroup is empty (up to 5 s).
for _ in $(seq 50); do
    if [[ -z $(cat "$CG/cgroup.procs") ]]; then
        # 4. The saved PID is gone now; remove it so nothing uses it by mistake.
        rm -f "$DIR/pid"
        exit 0
    fi
    sleep 0.1
done

echo "stop.sh: processes of container $ID still running after 5 seconds" >&2
exit 1
