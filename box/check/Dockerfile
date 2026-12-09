# The toolchain box/check.sh runs in: the same Debian the box runs (trixie since P4-19), with every
# program that validates a configuration (hostapd, dnsmasq, nft, caddy, chrony, systemd-analyze,
# shellcheck, python3, and since P5-05 network-manager for `nmcli --offline`, which reads a keyfile
# without a daemon), plus the Docker CLI and the compose plugin for `docker compose config` (no
# daemon needed), and since P5-11 cosign — the version the release workflow signs with and the box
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

# docker:28-cli
COPY --from=docker:28-cli@sha256:625d9431a9f54c5a2bc90f24f0e1c3d55b1349fd857dd85035f98c2c9acbdd4d /usr/local/bin/docker /usr/local/bin/docker
# docker/compose-bin:v2.40.3
COPY --from=docker/compose-bin:v2.40.3@sha256:e39da8206cc48c6e2c99ce371935eef9d7eff7db600a993fd357de8b75621edf /docker-compose /usr/local/lib/docker/cli-plugins/docker-compose

# ghcr.io/sigstore/cosign/cosign:v3.1.5 (the digest deploy/README.md and box/build.md verify with)
COPY --from=ghcr.io/sigstore/cosign/cosign:v3.1.5@sha256:191099139868a6cd02abae63f2919e0915dcaa7bcc22bda6fbd11fd0dd5599e7 /ko-app/cosign /usr/local/bin/cosign

WORKDIR /repo
ENTRYPOINT ["/bin/bash"]
