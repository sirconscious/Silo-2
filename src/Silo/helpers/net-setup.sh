#!/usr/bin/env bash
#
# net-setup.sh - set up the host side of Silo's network, shared by every container.
#
# Usage: net-setup.sh
#
# Creates the bridge silo0 (10.0.0.1/24), turns on IP forwarding, and adds
# the NAT and forwarding rules. Safe to run many times: each step only
# changes what is missing.
#
#   container A (10.0.0.2) --veth--+
#                                   +-- silo0 (10.0.0.1) --NAT--> host's internet interface
#   container B (10.0.0.3) --veth--+

set -euo pipefail

if [[ $# -ne 0 ]]; then
    echo "usage: net-setup.sh" >&2
    exit 2
fi

BRIDGE=silo0
SUBNET=10.0.0.0/24

# 0. The NAT and forwarding rules need iptables. On Fedora it is the
#    nftables-backed version (iptables-nft), which works the same way.
if ! command -v iptables >/dev/null; then
    echo "net-setup.sh: iptables not found (on Fedora: sudo dnf install iptables-nft)" >&2
    exit 1
fi

# 1. The bridge: a virtual switch. Every container's veth is plugged into it,
#    and its address 10.0.0.1 is the containers' router (default gateway).
if ! ip link show "$BRIDGE" &>/dev/null; then
    ip link add "$BRIDGE" type bridge
fi
# "replace" instead of "add": adding an address that is already there fails.
ip addr replace 10.0.0.1/24 dev "$BRIDGE"
ip link set "$BRIDGE" up

# 2. Let the host forward packets between interfaces (silo0 <-> internet).
#    Linux turns this off by default.
sysctl -qw net.ipv4.ip_forward=1

# 3. Firewall rules. "iptables -C" checks if a rule exists (exit code 0 if it
#    does), so each rule is only appended when it is missing: running this
#    script twice never creates duplicates.
#    Usage: add_rule <table> <chain> <rule...>
add_rule() {
    local table=$1 chain=$2
    shift 2
    if ! iptables -t "$table" -C "$chain" "$@" 2>/dev/null; then
        iptables -t "$table" -A "$chain" "$@"
    fi
}

# NAT (masquerade): packets from containers leaving through any interface
# other than silo0 get the host's address as their source, so the answers
# come back to the host, which hands them back to the right container.
add_rule nat POSTROUTING -s "$SUBNET" ! -o "$BRIDGE" -j MASQUERADE

# Accept forwarded traffic coming from and going to the containers.
add_rule filter FORWARD -i "$BRIDGE" -j ACCEPT
add_rule filter FORWARD -o "$BRIDGE" -j ACCEPT

# 4. firewalld (Fedora's default firewall) has its own rules, separate from
#    the ones above, and by default it drops traffic forwarded from an
#    interface it does not know. Putting silo0 in the "trusted" zone lets the
#    containers' traffic through. Runtime only (no --permanent): it is undone
#    on reboot or firewalld reload, and this script adds it back next time.
if systemctl is-active --quiet firewalld; then
    if ! firewall-cmd --quiet --zone=trusted --query-interface="$BRIDGE"; then
        firewall-cmd --quiet --zone=trusted --add-interface="$BRIDGE"
    fi
fi
