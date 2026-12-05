# Captive-portal probes

Phones and tablets probe a fixed host when they join a wifi; when the probe fails they declare
"no internet" and, left alone, drop the network for one that has some. In a drill the only wifi
in the room is the box's, and it has no internet by design. So **while the uplink is down** the
box answers exactly these probes itself, with the body each OS expects, and the devices stay on
the staff wifi without a sign-in sheet. **With the uplink up** the names are forwarded untouched
and the real answers decide (`docs/decisions.md`, 2026-12-05).

Mechanism: `box-uplink` (the NetworkManager dispatcher) copies `hosts` into
`/run/bcentral/hosts.d/captive` when the default route goes away and removes it when one appears,
then reloads dnsmasq (which also empties its cache); Caddy serves the sites in
`box/caddy/captive.caddy` on port 80 in both modes. Nothing else is ever answered locally (the
box's own name is the one other entry in that directory, written by the agent).

## The exact list

| Host | OS | Request | Expected answer |
| --- | --- | --- | --- |
| `captive.apple.com` | iOS, iPadOS, macOS | `GET /hotspot-detect.html` | 200, body `<HTML><HEAD><TITLE>Success</TITLE></HEAD><BODY>Success</BODY></HTML>` |
| `connectivitycheck.gstatic.com` | Android, ChromeOS | `GET /generate_204` | 204, empty body |
| `www.msftconnecttest.com` | Windows 10/11 (NCSI) | `GET /connecttest.txt` | 200, body `Microsoft Connect Test` |
| `nmcheck.gnome.org` | GNOME / NetworkManager | `GET /check_network_status.txt` | 200, body `NetworkManager is online` |
| `detectportal.firefox.com` | Firefox | `GET /success.txt` (and `/canonical.html`) | 200, body `success` |

Everything is plain HTTP: no OS probes over TLS for this purpose, so no certificate is involved.
The answers are served for any path on these hosts, so the OSes' path variants all succeed.

Not on the list, on purpose: `www.msftncsi.com` (Windows 7–8), `clients3.google.com`
(older Android), Samsung's and Huawei's own hosts, and the IPv6 variants (the box has IPv6 off).
Add a host only with the body its OS expects, here and in `hosts` and `captive.caddy`.
