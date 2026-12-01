# Homelab Dashboard

A small status page for a home network: two Pi-hole DNS servers, a WireGuard VPN (wg-easy), Plex, and the host's own health checks, on one screen that updates itself.

Built with ASP.NET Core and Blazor (interactive server rendering) on .NET 10, packaged as a hardened container.

## What it shows

| Card | Source | Credentials |
|------|--------|-------------|
| DNS: each resolver | Real DNS queries: does it answer, how fast, does it block a known ad domain | none |
| Pi-hole statistics | v6 REST API (`/api/auth` then `/api/stats/summary`), v5 `api.php?summaryRaw` | Pi-hole app password (optional) |
| VPN | wg-easy `/metrics/json`: clients, last handshake, traffic | wg-easy metrics token (optional) |
| Plex | `/identity`: up, version, claimed | none |
| Host checks | Latest output of `homelab-check.sh`, written to a file by cron | none (reads a file) |

Optional **phone alerts** through [ntfy](https://ntfy.sh): a push when a card turns red or yellow and again when it recovers.

There's also `GET /api/status` (the whole snapshot as JSON), `GET /metrics` (Prometheus text format: state and probe duration per service) and `GET /healthz` (the app itself).

## Design

```mermaid
flowchart LR
  subgraph Host["Ubuntu host"]
    cron["cron: homelab-report.sh"] -->|writes| file[("state/homelab-check.txt")]
    subgraph App["homelab-dashboard container (read-only, non-root)"]
      sched["ProbeScheduler (BackgroundService)"] --> probes["IProbe x N"]
      probes --> store["StatusStore (immutable snapshots + history)"]
      store --> ui["Blazor page (push updates)"]
      store --> api["/api/status, /healthz"]
      store --> alerts["AlertNotifier"]
    end
    file -.read-only mount.-> probes
  end
  probes -->|DNS| ph1["Pi-hole v6 (Docker)"]
  probes -->|DNS + HTTP| ph2["Pi-hole v5 (Raspberry Pi)"]
  probes -->|HTTP| wg["wg-easy"]
  probes -->|HTTP| plex["Plex"]
  alerts -->|HTTPS| ntfy["ntfy -> phone"]
```

The reasoning, the alternatives considered (Uptime Kuma, Prometheus + Grafana), the DNS incident that led to this project and a failover test are in [docs/design.md](docs/design.md).

Decisions worth knowing:

- **One probe per service, configured, not coded.** Adding a third Pi-hole is a JSON change. Each probe has its own timeout, and an exception becomes a red card instead of stopping the loop, so one broken service can't hide the others.
- **Immutable snapshots.** The scheduler publishes a new `StatusSnapshot` each cycle; Blazor circuits and the API read it without locks and never see half an update. History (for sparklines and the "% OK recently" figure) is kept in memory only, so there's no database to run.
- **Least privilege.** The VPN card uses wg-easy's read-only metrics token, not the admin login. Host checks that need SSH keys or root (Pi SD card errors, ufw, swap) stay in the existing shell script on the host; the container only reads its output file. The container runs non-root on a chiseled image with a read-only filesystem, no capabilities and `no-new-privileges`.
- **Pi-hole sessions are reused.** v6 limits concurrent API sessions, so the probe keeps its session id until shortly before it expires and logs in again only on a 401.
- **Liveness ≠ health.** `/healthz` reports whether the dashboard runs, not whether the homelab is healthy, so a Pi-hole outage never marks the dashboard itself unhealthy.
- **Alerts on confirmed changes only.** A new state must last 2 checks (1 minute) before a push goes out, so a slow DNS answer or a container restart doesn't wake anyone up. Starting the dashboard is silent for green and yellow cards (no repeat of known warnings after every redeploy), but still reports anything red. Changes from one cycle go out as one notification. Snapshots are queued off the scheduler's thread, so a slow ntfy server never delays probing. Limit: if the whole internet link or both DNS servers are down, the push can't leave either; it's retried twice, then logged.
- **Host networking.** ufw blocks container subnets from services on the host (Plex), so the container shares the host network and ufw limits port 8090 to the LAN and VPN.

## Run locally

```sh
dotnet test
cd src/HomelabDashboard.Web
ASPNETCORE_ENVIRONMENT=Development dotnet run
```

In Development the app reads `deploy/homelab.json` (copy it from `deploy/homelab.example.json`). Set `Homelab__HostReport__Path` to a report file to see the host card.

## Deploy on the homelab host

1. Site config: `cp deploy/homelab.example.json deploy/homelab.json` and set your own addresses (this file is not committed).
   Optional secrets: `cp deploy/.env.example deploy/.env` and fill in the Pi-hole app password and the wg-easy metrics token.
2. `sudo bash deploy/install.sh` (opens port 8090 to the LAN and VPN in ufw, builds and starts the container).
3. Host checks every 5 minutes, as your normal user:
   `(crontab -l 2>/dev/null; echo "*/5 * * * * $HOME/homelab-dashboard/scripts/homelab-report.sh") | crontab -`
4. Open `http://<host address>:8090`.
5. Optional phone alerts: install the ntfy app, subscribe to a long random topic (`openssl rand -hex 16`), put it in `deploy/.env` as `Homelab__Ntfy__Topic`, set `Ntfy.DashboardUrl` in `homelab.json` so tapping the alert opens the page, and rebuild. On the public ntfy.sh server, anyone who knows the topic can read it: keep it secret.

## Project layout

```
src/HomelabDashboard.Core   probes, options, scheduler, store (no UI)
src/HomelabDashboard.Web    Blazor page, JSON API, health check
tests/                      xUnit tests with fake HTTP, DNS and clock
deploy/                     compose file, site config, install script
scripts/homelab-report.sh   cron job that feeds the host card
```

## How this was built

I built this with AI coding agents. Here's who did what:

- **Me:** the requirements (what to monitor, what counts as healthy, when a problem is worth a phone alert), and the architecture and security decisions, with the agents proposing options. Those decisions include least-privilege credentials (wg-easy's read-only metrics token, and a Pi-hole app password used only for read calls), a non-root read-only container, root-level host checks kept out of the container, LAN- and VPN-only exposure, and a manual approval step before infrastructure changes deploy.
- **Agents (Claude Code):** wrote most of the code, tests and docs from that brief. Most commits they worked on carry a `Co-Authored-By` trailer.
- **Review:** before each push from an agent session, a separate agent (Claude Opus) reviewed the change adversarially for bugs, security problems and leaked private details. Its findings were fixed before the push. CI then builds the app, runs the tests and smoke-tests the container.

The risks this design defends against, and the ones it accepts on purpose, are in [docs/threat-model.md](docs/threat-model.md).

## License

MIT
