#!/usr/bin/env bash
#
# launch.sh - the "outside" half of starting a container.
#
# Usage: launch.sh <cgroup-path> <rootfs> <hostname> <command> [args...]
#
# Joins the container's cgroup, then creates the new namespaces and runs
# init.sh inside them. Makes no decisions: Silo (C#) chooses every argument.
#
# Why a script instead of C#? The .NET runtime is always multithreaded, and
# creating namespaces (unshare/clone) or forking from a multithreaded process
# is unsafe, or refused by the kernel for some namespace types. This script
# runs in a fresh single-threaded process, so the problem does not exist here.

set -euo pipefail

if [[ $# -lt 4 ]]; then
    echo "usage: launch.sh <cgroup-path> <rootfs> <hostname> <command> [args...]" >&2
    exit 2
fi

cgroup_path="$1"
shift # the remaining arguments (<rootfs> <hostname> <command...>) go to init.sh untouched

if [[ ! -f "$cgroup_path/cgroup.procs" ]]; then
    echo "launch.sh: '$cgroup_path' is not a cgroup directory" >&2
    exit 1
fi

# 1. Join the cgroup FIRST. Writing our PID ($$) to cgroup.procs moves this
#    process into the cgroup. It must happen before unshare: with --fork the
#    child is created immediately, and moving a parent into a cgroup later does
#    not move children that already exist. From this line on, every process we
#    create (unshare, init.sh, the container command) inherits the cgroup and
#    its limits.
echo $$ > "$cgroup_path/cgroup.procs"

# Absolute directory of this script, so init.sh is found no matter what the
# current working directory is.
script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

# 2. Create the namespaces and run init.sh inside them.
#    --mount   own mount table (pivot_root and mounts don't affect the host)
#    --uts     own hostname
#    --pid     own PID numbering. Only *children* of unshare enter the new PID
#              namespace, which is why --fork is required: the forked child
#              becomes PID 1 inside it.
#    --propagation private
#              mount events don't propagate back to the host (on systemd hosts
#              "/" is a shared mount by default), and pivot_root refuses to work
#              on shared mounts.
#    exec replaces this bash process with unshare, so the PID Silo started is
#    the one that waits for the container and returns its exit code.
exec unshare --mount --pid --uts --fork --propagation private \
    bash "$script_dir/init.sh" "$@"
