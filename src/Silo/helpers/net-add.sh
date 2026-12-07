#!/usr/bin/env bash
# Every script shares the same header of variables, even ones it does not use.
# shellcheck disable=SC2034
#
# net-add.sh - give one container its own network namespace, cable and IP.
#
# Usage: net-add.sh <id> <ip>
#
# Creates the network namespace silo-<id> and a veth pair (a virtual cable
# with two ends): one end goes inside the namespace as eth0 with <ip>, the
# other end is plugged into the bridge silo0. net-setup.sh must run first.
#
# The container is started later *inside* this namespace (start.sh uses
# "ip netns exec"), so everything here is ready before it runs.

set -euo pipefail

if [[ $# -ne 2 ]]; then
    echo "usage: net-add.sh <id> <ip>" >&2
    exit 2
fi

ID=$1
DATA=/var/lib/silo
IMAGE=$DATA/images/alpine
DIR=$DATA/containers/$ID
ROOTFS=$DIR/rootfs
CG=/sys/fs/cgroup/silo/$ID
HELPERS=$(dirname "$(readlink -f "$0")")

IP=$2
NETNS=silo-$ID
# Interface names are limited to 15 characters, so only the first 8
# characters of the ID are used.
HOST_VETH=veth${ID:0:8}
TEMP_VETH=c${ID:0:8}

# The ID becomes part of names and paths, so it must be exactly 12 lowercase hex characters.
if [[ ! $ID =~ ^[0-9a-f]{12}$ ]]; then
    echo "net-add.sh: invalid id '$ID' (expected 12 lowercase hex characters)" >&2
    exit 2
fi

# The IP must be 10.0.0.2 to 10.0.0.254: .0 is the network itself, .1 is the
# bridge, .255 is broadcast. No leading zeros, so "10.0.0.05" is refused.
if [[ ! $IP =~ ^10\.0\.0\.([1-9][0-9]{0,2})$ ]] \
    || (( BASH_REMATCH[1] < 2 || BASH_REMATCH[1] > 254 )); then
    echo "net-add.sh: invalid ip '$IP' (expected 10.0.0.2 to 10.0.0.254)" >&2
    exit 2
fi

# 1. The bridge must exist (created by net-setup.sh).
if ! ip link show silo0 &>/dev/null; then
    echo "net-add.sh: bridge silo0 not found (run net-setup.sh first)" >&2
    exit 1
fi

# 2. Refuse to reuse an existing namespace or veth, so the cleanup below can
#    never remove something we didn't create. (Two IDs starting with the same
#    8 characters would also end up here instead of sharing a veth.)
if [[ -e /run/netns/$NETNS ]] || ip link show "$HOST_VETH" &>/dev/null; then
    echo "net-add.sh: network of container $ID already exists" >&2
    exit 1
fi

# 7. (Set up first so it covers every step below.) On any failing command,
#    undo whatever was created so far.
cleanup() {
    trap - ERR  # don't run cleanup again if something in here fails
    bash "$HELPERS/net-remove.sh" "$ID" || true
}
trap cleanup ERR

# 3. The network namespace: an empty network stack with only a "lo"
#    interface (down). "ip netns add" gives it a name by keeping it in
#    /run/netns/silo-<id>, so it exists even with no process inside.
ip netns add "$NETNS"

# 4. The veth pair. Both ends start on the host; the container end gets a
#    temporary name because "eth0" may already exist on the host.
ip link add "$HOST_VETH" type veth peer name "$TEMP_VETH"

# 5. The container end: move it into the namespace, then configure it there
#    ("ip -n <netns>" runs the command inside the namespace).
ip link set "$TEMP_VETH" netns "$NETNS"
ip -n "$NETNS" link set "$TEMP_VETH" name eth0
ip -n "$NETNS" addr add "$IP/24" dev eth0
ip -n "$NETNS" link set eth0 up
ip -n "$NETNS" link set lo up   # 127.0.0.1, many programs expect it
# Everything not in 10.0.0.0/24 goes to the bridge, which routes it out.
ip -n "$NETNS" route add default via 10.0.0.1

# 6. The host end: plug it into the bridge and bring it up.
ip link set "$HOST_VETH" master silo0
ip link set "$HOST_VETH" up
