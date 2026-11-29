#!/bin/bash
# Run once with sudo from the repo:  sudo bash deploy/install.sh
# 1) ufw: allow the dashboard port from the LAN and the VPN only  2) build and start  3) quick test.
set -euo pipefail
cd "$(dirname "$0")"
ufw status | grep -q 'Status: active' || { echo "ufw is not active: refusing to start (port 8090 would be open to everyone)"; exit 1; }
[ -f homelab.json ] || { echo "deploy/homelab.json missing: copy homelab.example.json and set your addresses"; exit 1; }
RUN_AS=${SUDO_USER:?run this with sudo from your normal account}
USER_HOME=$(getent passwd "$RUN_AS" | cut -d: -f6)
ufw allow from 192.168.1.0/24 to any port 8090 proto tcp comment 'homelab-dashboard LAN'
ufw allow from 10.42.42.0/24 to any port 8090 proto tcp comment 'homelab-dashboard VPN (wg-easy)'
[ -f .env ] && chmod 600 .env
# Create the report folder as the normal user first; otherwise Docker creates it as root and the cron job can't write to it.
STATE="$USER_HOME/homelab/state"
install -d -o "$RUN_AS" -g "$RUN_AS" "$STATE"
# Compose reads HOMELAB_STATE from .env for the volume path.
[ -f .env ] || install -m 600 -o "$RUN_AS" -g "$RUN_AS" /dev/null .env
grep -q "^HOMELAB_STATE=." .env || { sed -i "/^HOMELAB_STATE=/d" .env; echo "HOMELAB_STATE=$STATE" >> .env; }
docker compose up -d --build
for i in $(seq 1 30); do curl -sf http://127.0.0.1:8090/healthz >/dev/null && break; sleep 2; done
curl -sf http://127.0.0.1:8090/healthz >/dev/null || { echo "Dashboard did not become healthy:"; docker compose logs --tail 50; exit 1; }
echo "Dashboard is up on port 8090 of this machine"
