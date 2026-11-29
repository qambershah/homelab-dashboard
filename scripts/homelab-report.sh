#!/bin/bash
# Runs homelab-check.sh and writes its output where the dashboard reads it (mounted at /data).
# Install (as your normal user, not root):
#   (crontab -l 2>/dev/null; echo "*/5 * * * * $HOME/homelab-dashboard/scripts/homelab-report.sh") | crontab -
set -u
CHECK=${HOMELAB_CHECK:-$HOME/homelab/bin/homelab-check.sh}
OUT_DIR=${HOMELAB_STATE:-$HOME/homelab/state}
mkdir -p "$OUT_DIR"
tmp=$(mktemp "$OUT_DIR/.report.XXXXXX")
{
  echo "# generated: $(date --iso-8601=seconds)"
  timeout 120 bash "$CHECK" 2>&1
} > "$tmp"
chmod 644 "$tmp"
mv -f "$tmp" "$OUT_DIR/homelab-check.txt"   # atomic: the dashboard never reads a half-written file
