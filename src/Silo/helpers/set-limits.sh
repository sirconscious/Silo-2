#!/usr/bin/env bash
# Every script shares the same header of variables, even ones it does not use.
# shellcheck disable=SC2034
#
# set-limits.sh - change the limits of a running container.
#
# Usage: set-limits.sh <id> <memory> <cpu> <pids>
#
# Cgroup limits are plain files: writing a new value applies it immediately,
# so a running container can be changed without restarting it.

set -euo pipefail

if [[ $# -ne 4 ]]; then
    echo "usage: set-limits.sh <id> <memory> <cpu> <pids>" >&2
    exit 2
fi

ID=$1
DATA=/var/lib/silo
IMAGE=$DATA/images/alpine
DIR=$DATA/containers/$ID
ROOTFS=$DIR/rootfs
CG=/sys/fs/cgroup/silo/$ID
HELPERS=$(dirname "$(readlink -f "$0")")

MEMORY=$2
CPU=$3
PIDS=$4

# The ID becomes part of a path, so it must be exactly 12 lowercase hex characters.
if [[ ! $ID =~ ^[0-9a-f]{12}$ ]]; then
    echo "set-limits.sh: invalid id '$ID' (expected 12 lowercase hex characters)" >&2
    exit 2
fi

# CPU goes into $(( )), which evaluates text as an expression: digits only.
if [[ ! $CPU =~ ^[0-9]+$ ]]; then
    echo "set-limits.sh: invalid cpu '$CPU' (expected a number)" >&2
    exit 2
fi

# 1. The cgroup only exists while the container exists.
if [[ ! -d $CG ]]; then
    echo "set-limits.sh: container $ID has no cgroup (not started?)" >&2
    exit 1
fi

# 2. Write the new limits. The kernel checks each value: an invalid one makes
#    the write fail, and set -e stops the script with an error.
echo "$MEMORY" > "$CG/memory.max"
echo "$((CPU * 1000)) 100000" > "$CG/cpu.max"  # 50% = 50000 us out of every 100000 us
echo "$PIDS" > "$CG/pids.max"
