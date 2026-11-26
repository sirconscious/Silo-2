#!/usr/bin/env bash
#
# init.sh - the "inside" half of starting a container.
#
# Usage: init.sh <rootfs> <hostname> <command> [args...]
#
# Runs inside the new mount, PID and UTS namespaces created by launch.sh, as
# PID 1 of the new PID namespace. Switches the root filesystem to <rootfs>,
# then replaces itself with the container command.

set -euo pipefail

if [[ $# -lt 3 ]]; then
    echo "usage: init.sh <rootfs> <hostname> <command> [args...]" >&2
    exit 2
fi

rootfs="$1"
container_hostname="$2"
shift 2 # "$@" is now the container command and its arguments

if [[ ! -d "$rootfs" ]]; then
    echo "init.sh: rootfs '$rootfs' is not a directory" >&2
    exit 1
fi

# 1. Explicit PATH. After pivot_root every binary comes from the image, so we
#    must not depend on whatever PATH the host (or sudo) handed us.
export PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin

# 2. Hostname. We are in our own UTS namespace, so this does not change the
#    host's hostname.
hostname "$container_hostname"

# 3. pivot_root requires the new root to be a mount point. A plain directory
#    becomes one by bind-mounting it onto itself.
mount --bind "$rootfs" "$rootfs"

# 4. Minimal /dev. The Alpine minirootfs ships an empty /dev, but many programs
#    need a few standard devices. We bind-mount only these from the host
#    instead of mounting devtmpfs, which would expose every host device (disks
#    included) to the container. This comes after step 3 so these mounts sit
#    on top of the bind mount and move with it during pivot_root.
for dev in null zero random urandom tty full; do
    touch "$rootfs/dev/$dev"            # a bind mount needs an existing target file
    mount --bind "/dev/$dev" "$rootfs/dev/$dev"
done

# 5. Swap the root filesystem: <rootfs> becomes "/", and the old root (the
#    host's filesystem) is moved to /.old_root.
cd "$rootfs"
mkdir -p .old_root
pivot_root . .old_root
cd /

# Forget every cached command path. Bash remembers where it found each command
# (its "hash table"): we ran `mount` above, so bash still points at the host's
# path for it. After pivot_root that path may not exist in the image (Alpine
# keeps mount in /bin), and bash would fail instead of searching PATH again.
# hash -r empties the cache, so each command is looked up in the new root.
hash -r

# 6. A fresh /proc. Because we mount it from inside the new PID namespace, it
#    only shows the container's processes (so `ps` lists just the container).
mount -t proc proc /proc

# 7. Detach the old root. -l (lazy) detaches it now even though it is still
#    "busy" (this script was read from it). Then nothing in the container
#    leads back to the host's filesystem.
umount -l /.old_root
rmdir /.old_root

# 8. Become the container command. exec keeps our PID, so the command is PID 1.
exec "$@"
