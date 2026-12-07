#!/usr/bin/env bash
# Every script shares the same header of variables, even ones it does not use.
# shellcheck disable=SC2034
#
# net-remove.sh - remove a container's network namespace and veth pair.
#
# Usage: net-remove.sh <id>
#
# Fine to call when nothing exists (does nothing). The container should be
# stopped first: a namespace only really disappears once no process is in it.

set -euo pipefail

if [[ $# -ne 1 ]]; then
    echo "usage: net-remove.sh <id>" >&2
    exit 2
fi

ID=$1
DATA=/var/lib/silo
IMAGE=$DATA/images/alpine
DIR=$DATA/containers/$ID
ROOTFS=$DIR/rootfs
CG=/sys/fs/cgroup/silo/$ID
HELPERS=$(dirname "$(readlink -f "$0")")

NETNS=silo-$ID
HOST_VETH=veth${ID:0:8}

# The ID becomes part of names and paths, so it must be exactly 12 lowercase hex characters.
if [[ ! $ID =~ ^[0-9a-f]{12}$ ]]; then
    echo "net-remove.sh: invalid id '$ID' (expected 12 lowercase hex characters)" >&2
    exit 2
fi

# 1. Delete the namespace. Its eth0 is destroyed with it, and deleting one end
#    of a veth pair deletes the other end too, so the host veth goes as well.
if [[ -e /run/netns/$NETNS ]]; then
    ip netns delete "$NETNS"
fi

# 2. The kernel destroys the namespace in the background, so the host veth
#    can stay visible for a moment. Wait up to 1 second for it to go.
for _ in $(seq 10); do
    ip link show "$HOST_VETH" &>/dev/null || break
    sleep 0.1
done

# 3. If it is still there (for example a half-finished net-add.sh left it
#    on the host), delete it ourselves.
if ip link show "$HOST_VETH" &>/dev/null; then
    ip link delete "$HOST_VETH"
fi
