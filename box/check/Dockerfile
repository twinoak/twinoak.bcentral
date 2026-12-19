# The toolchain box/check.sh runs in: the same Debian the box runs (trixie since P4-19), with every
# program that validates a configuration (hostapd, dnsmasq, nft, caddy, chrony, systemd-analyze,
# shellcheck, python3, and since P5-05 network-manager for `nmcli --offline`, which reads a keyfile
# without a daemon), plus Docker and the compose plugin — since P5-34 the box's own packages and
# versions, daemon included (below) — and since P5-11 cosign — the version the release workflow signs with and the box
# verifies with — and dosfstools and mtools, with which box/pi-gen/postrun.sh lays out a disk, and since P5-12 age — the backups' encryption — with mount and losetup for the FAT image the backup test mounts, and since P5-13 the display's
# picture packages (python3-pil, python3-qrcode, fonts-dejavu-core: the screens' golden files are
# drawn with exactly these) and zbar-tools, whose zbarimg reads the wifi's QR code back (here
# only, never on a box). Pinned by digest (docs/security.md); the tag each digest was taken from is beside
# it. Built and run by `box/check.sh` when the tools are not on the PATH (a Windows or macOS
# workstation, the CI runner), so every check runs on the same versions everywhere.

# debian:trixie-slim (the image index digest, 2026-11-23)
FROM debian:trixie-slim@sha256:8aa5a7bf5a1955bddbe7d74fcdd0b91ab30e74362a8b73af672b0481b35b44a0

ENV DEBIAN_FRONTEND=noninteractive
RUN apt-get update -q \
 && apt-get install -y -q --no-install-recommends \
      bash shellcheck hostapd dnsmasq nftables caddy chrony systemd python3 openssl \
      iproute2 jq ca-certificates findutils grep sed coreutils apt xz-utils fdisk e2fsprogs \
      network-manager dosfstools mtools age mount util-linux \
      python3-pil python3-qrcode fonts-dejavu-core zbar-tools \
 && rm -rf /var/lib/apt/lists/*

# The box's own Docker (P5-34): docker-ce, docker-ce-cli and docker-compose-plugin at the versions
# box/provision.sh pins (box/check.sh compares the three lines below with it), containerd.io as
# the repository has it (the box does not pin it either), from Docker's repository with the key's
# fingerprint checked as provision.sh checks it. `box/check.sh --box-docker` starts this dockerd
# with box/docker/daemon.json, loads the hub archive and brings the box's compose project up; the
# static checks' `docker compose config` is the box's compose too. With them: iptables (the
# box's), udev and kmod for `udevadm test` and mac80211_hwsim, and curl for the hub's answers.
ARG DOCKER_CE_VERSION=5:29.10.1-1~debian.13~trixie
ARG DOCKER_COMPOSE_PLUGIN_VERSION=5.8.1-1~debian.13~trixie
ARG DOCKER_KEY_FINGERPRINT=9DC858229FC7DD38854AE2D88D81803C0EBFCD88
RUN apt-get update -q \
 && apt-get install -y -q --no-install-recommends curl gnupg \
 && install -d -m 755 /etc/apt/keyrings \
 && curl -fsSL https://download.docker.com/linux/debian/gpg -o /etc/apt/keyrings/docker.asc \
 && gpg --show-keys --with-colons /etc/apt/keyrings/docker.asc | grep -q "^fpr:*${DOCKER_KEY_FINGERPRINT}:" \
 && echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/debian trixie stable" \
      > /etc/apt/sources.list.d/docker.list \
 && apt-get update -q \
 && apt-get install -y -q --no-install-recommends \
      "docker-ce=${DOCKER_CE_VERSION}" "docker-ce-cli=${DOCKER_CE_VERSION}" containerd.io \
      "docker-compose-plugin=${DOCKER_COMPOSE_PLUGIN_VERSION}" iptables udev kmod \
 && rm -rf /var/lib/apt/lists/*

# ghcr.io/sigstore/cosign/cosign:v3.1.5 (the digest deploy/README.md and box/build.md verify with)
COPY --from=ghcr.io/sigstore/cosign/cosign:v3.1.5@sha256:191099139868a6cd02abae63f2919e0915dcaa7bcc22bda6fbd11fd0dd5599e7 /ko-app/cosign /usr/local/bin/cosign

WORKDIR /repo
ENTRYPOINT ["/bin/bash"]
