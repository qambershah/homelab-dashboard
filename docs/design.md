# Design notes

Why this dashboard exists, the choices behind it, and the incident that started it.

## Context

The network has two Pi-hole DNS servers, with the router handing both to every client:

- **Primary:** Pi-hole v6 in Docker on an always-on Ubuntu PC. The same PC runs Plex and the WireGuard VPN (wg-easy).
- **Secondary:** Pi-hole v5 on a Raspberry Pi with an ageing SD card.

When either one breaks, the first sign is "the internet is slow" or "a site won't load". The goal was to know before that, from a phone, without logging in to four admin pages.

## Requirements

1. One screen that shows whether each service is *actually working*, not just running.
2. A push to the phone when something breaks or recovers, without noise.
3. Least privilege: no root access or SSH keys inside the app, and the narrowest credential each service offers (a metrics token for wg-easy, an app password for Pi-hole, which has no read-only role).
4. Runs on the existing host with near-zero upkeep: no database, small memory use, restarts itself.
5. Reachable from the LAN and the VPN only.

## Why not an off-the-shelf tool?

| Option | Why not (here) |
|--------|----------------|
| Uptime Kuma | Great for "is this port/URL up?", but it doesn't read Pi-hole statistics, wg-easy client handshakes, or a host health report as first-class cards. It also brings its own database and login. |
| Prometheus + Grafana | The right answer at scale. For five services it means three more containers, storage and dashboards to maintain. |
| Pi-hole / wg-easy own UIs | Each shows its own piece and needs its admin login. None answers "is the whole network OK?" |

Building it was also a deliberate exercise in a small, well-tested .NET service: a background scheduler, immutable state, a live UI, a hardened container and CI.

## Key decisions

**Check the behaviour, not the process.** The DNS probe sends real queries and checks that a known ad domain is blocked. This comes straight from the incident below, where the service reported "active" while nothing answered on port 53.

**Probes are configured, not coded.** Each check is an `IProbe`; which instances run (DNS servers, Pi-holes) and their addresses come from JSON, so adding another Pi-hole needs no code. Each probe has its own timeout, and an exception turns into a red card instead of stopping the cycle.

**Immutable snapshots, no database.** Every cycle publishes a new `StatusSnapshot`. The Blazor page and the JSON API read it without locks. History for the sparklines is kept in memory; losing it on restart is acceptable.

**Root-only checks stay on the host.** SD card errors, firewall state and swap need root or SSH. A cron job on the host runs the existing check script and writes a text file, and the container only reads that file. The app holds no keys.

**Least-privilege credentials.** wg-easy is read through its metrics token, not the admin account. Pi-hole v6 uses an app password rather than the web login; Pi-hole has no read-only API role, so the app password is kept only in `deploy/.env` and the app only calls read endpoints. The session is reused because v6 limits concurrent API sessions.

**Liveness is not health.** `/healthz` only says whether the dashboard itself is running (it returns 503 until the first check cycle finishes). If it reported the network's health, the container would be marked unhealthy every time a Pi-hole went down, and anything that acts on health (an autoheal tool, an orchestrator) would restart the dashboard just when it is needed.

**Alerts on confirmed changes only.** A new state has to last two checks (about a minute) before a push goes out. A manual refresh doesn't count as an extra check. Starting the dashboard doesn't repeat known warnings, but it still reports anything that is down.

**Hardened container.** Chiseled .NET image, non-root, read-only filesystem, no Linux capabilities, `no-new-privileges`, capped logs. It uses host networking because the host firewall (ufw) blocks container subnets from host services; ufw then restricts the dashboard port to the LAN and VPN.

## Incident: secondary DNS crashed after a clock jump

**Impact.** For about an hour one evening, every device on the network had very slow or failing DNS. This happened while the primary DNS host was rebooted into another OS, so the Pi was the only resolver.

**Timeline.**
1. The primary host went offline, as planned. All DNS fell back to the Raspberry Pi.
2. The Pi's DNS process (pihole-FTL v5) segfaulted. Its log said it had been "running for 153804716 s", which is almost five years.
3. systemd still showed the service as `active` (it was managed by a legacy init script), but nothing was listening on port 53.
4. Fixed by restarting pihole-FTL once the clock was correct. DNS came back immediately.

**Root cause.** The Pi has no hardware clock. It uses `fake-hwclock`, which saves the time to the SD card. The failing card had left the saved time stuck in January 2022. At boot, the clock started in 2022 and NTP then jumped it almost five years ahead. FTL's per-time-slot statistics array couldn't handle the jump: the logs showed overflow warnings and then the crash.

**Why it was missed.** Every check at the time asked "is the service running?", and the answer was yes. No check asked "does it answer a DNS query?"

**Fixes.**
- Primary DNS moved to a Pi-hole v6 container on the always-on PC. The Pi became the secondary.
- A watchdog cron job queries the Pi's DNS every 10 minutes and restarts FTL if there is no answer. This is a stopgap until the Pi is rebuilt.
- The dashboard's DNS probes send real queries and check blocking (above).
- Planned: rebuild the Pi on a new SD card with current Pi-hole, and keep its settings in sync from the primary.

## Failover test

To check that the secondary really covers for the primary:

1. Stopped the primary Pi-hole container.
2. Queries to the primary were refused. The secondary answered and still blocked ad domains.
3. The PC, a phone and a laptop all kept browsing normally.
4. Started the primary again, and it answered straight away.

**Caveat.** Stopping the container makes the primary *refuse* queries, so clients move on at once. If the whole host is powered off, queries *time out* instead, and the first lookups after that are noticeably slower until clients prefer the secondary.

## What I'd do next

- `/metrics` for Prometheus, so history survives restarts if it is ever needed.
- An integration test that boots the app with `WebApplicationFactory` and fake services, and a CI step that starts the container and waits for its health check.
- Self-hosted ntfy, so alerts don't depend on a public server.
