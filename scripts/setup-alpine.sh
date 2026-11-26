#!/usr/bin/env bash
#
# setup-alpine.sh - developer convenience, NOT used by the Silo engine.
#
# Downloads the Alpine Linux minirootfs and installs it as the "alpine" image
# in /var/lib/silo/images/alpine. Run as root. Safe to run more than once: it
# does nothing if the image already exists.
#
# Usage: sudo bash scripts/setup-alpine.sh

set -euo pipefail

ALPINE_BRANCH="v3.20"
ALPINE_VERSION="3.20.3"
IMAGE_DIR="/var/lib/silo/images/alpine"

if [[ $# -ne 0 ]]; then
    echo "usage: setup-alpine.sh" >&2
    exit 2
fi

if [[ $EUID -ne 0 ]]; then
    echo "setup-alpine.sh: must run as root (files in the image must be owned by root)" >&2
    exit 1
fi

if [[ -d "$IMAGE_DIR" ]]; then
    echo "Image already installed at $IMAGE_DIR, nothing to do."
    exit 0
fi

# Alpine publishes one minirootfs per CPU architecture.
arch="$(uname -m)"
case "$arch" in
    x86_64|aarch64) ;;
    *) echo "setup-alpine.sh: unsupported architecture '$arch'" >&2; exit 1 ;;
esac

tarball="alpine-minirootfs-${ALPINE_VERSION}-${arch}.tar.gz"
url="https://dl-cdn.alpinelinux.org/alpine/${ALPINE_BRANCH}/releases/${arch}/${tarball}"

# Temporary download directory and extraction staging directory. Both are
# always removed on exit, even on failure (after a successful run the staging
# directory has already been renamed, so there is nothing left to remove).
work_dir="$(mktemp -d)"
staging_dir="$IMAGE_DIR.tmp.$$"
trap 'rm -rf "$work_dir" "$staging_dir"' EXIT

echo "Downloading $url"
curl -fsSL -o "$work_dir/$tarball" "$url"
curl -fsSL -o "$work_dir/$tarball.sha256" "$url.sha256"

# Verify the download against Alpine's published checksum.
(cd "$work_dir" && sha256sum -c "$tarball.sha256")

# Extract into a staging directory first, then rename it into place. The rename
# is atomic, so an interrupted run never leaves a half-extracted image behind
# (which the "already installed" check above would wrongly accept).
mkdir -p "$staging_dir"
tar -xzf "$work_dir/$tarball" -C "$staging_dir" --numeric-owner
mv "$staging_dir" "$IMAGE_DIR"

echo "Alpine $ALPINE_VERSION installed at $IMAGE_DIR"
