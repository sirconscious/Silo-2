#!/usr/bin/env bash
# Every script shares the same header of variables, even ones it does not use.
# shellcheck disable=SC2034
#
# shell.sh - open an interactive shell inside a running container.
#
# Usage: shell.sh <id>
#
# Must be run connected to the terminal (Silo does not redirect anything), so
# the user types directly into the container's shell. Returns on "exit".

set -euo pipefail

if [[ $# -ne 1 ]]; then
    echo "usage: shell.sh <id>" >&2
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
    echo "shell.sh: invalid id '$ID' (expected 12 lowercase hex characters)" >&2
    exit 2
fi

# 1. Find the container's PID 1 among the processes of its cgroup. The NSpid
#    line of /proc/<pid>/status lists a process's PID in each PID namespace it
#    belongs to, from the host's to its own, e.g. "NSpid: 48213 1". The one
#    whose last number is 1 is PID 1 inside the container. (unshare is in the
#    cgroup too, but it stays in the host's PID namespace: "NSpid: 48210".)
#    This does not depend on which processes setsid, ip netns exec and
#    unshare create on the way.
child=""
if [[ -f $CG/cgroup.procs ]]; then
    while read -r pid; do
        # 2>/dev/null: a process can exit between the two reads.
        if [[ $(awk '/^NSpid:/ { print $NF }' "/proc/$pid/status" 2>/dev/null) == 1 ]]; then
            child=$pid
            break
        fi
    done < "$CG/cgroup.procs"
fi
if [[ -z $child ]]; then
    echo "shell.sh: container $ID is not running" >&2
    exit 1
fi

# 2. Join the container's cgroup. nsenter enters namespaces, but a cgroup is
#    not a namespace: without this line the shell would stay in the host's
#    cgroup and the memory/CPU/pids limits would not apply to anything typed
#    in it. exec keeps this PID, so the shell below inherits the cgroup.
echo $$ > "$CG/cgroup.procs"

# 3. Enter the container's namespaces and run a shell there.
#    --mount --uts --pid  same filesystem view, hostname and process list
#    --net                same network (eth0 with the container's IP)
#    --root --wd          use the container's root and working directory
#                         (its pivot_root'ed Alpine), not the host's
exec nsenter --target "$child" --mount --uts --pid --net --root --wd /bin/sh
