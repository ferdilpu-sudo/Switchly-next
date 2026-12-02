#!/usr/bin/env bash
set -euo pipefail

# Avoid permission errors when invoked as the restricted switchly user from
# another user's home directory during manual recovery drills.
cd /

DB_PATH="/var/lib/switchly-licensing/switchly-licensing.db"
BACKUP_DIR="/var/lib/switchly-licensing/backups"
STAMP="$(date -u +%Y%m%dT%H%M%SZ)"
TMP_PATH="$BACKUP_DIR/switchly-licensing-$STAMP.db"
ARCHIVE_PATH="$TMP_PATH.gz"

mkdir -p "$BACKUP_DIR"
sqlite3 "$DB_PATH" ".backup '$TMP_PATH'"
gzip -9 "$TMP_PATH"
chmod 600 "$ARCHIVE_PATH"

if [[ -n "${SWITCHLY_BACKUP_REMOTE:-}" ]]; then
  RCLONE_CONFIG="${SWITCHLY_RCLONE_CONFIG:-/etc/switchly-licensing/rclone.conf}"
  command -v rclone >/dev/null 2>&1 || {
    echo "rclone is required for configured off-host backups" >&2
    exit 1
  }
  if [[ ! -r "$RCLONE_CONFIG" ]]; then
    echo "rclone config is not readable: $RCLONE_CONFIG" >&2
    exit 1
  fi

  REMOTE_PATH="${SWITCHLY_BACKUP_REMOTE%/}/$(basename "$ARCHIVE_PATH")"
  echo "Uploading encrypted off-host backup: $REMOTE_PATH"
  rclone copyto \
    "$ARCHIVE_PATH" \
    "$REMOTE_PATH" \
    --config "$RCLONE_CONFIG"
  echo "Off-host backup upload completed."

  REMOTE_RETENTION_DAYS="${SWITCHLY_BACKUP_REMOTE_RETENTION_DAYS:-30}"
  echo "Pruning off-host database backups older than ${REMOTE_RETENTION_DAYS} days."
  rclone delete \
    "${SWITCHLY_BACKUP_REMOTE%/}" \
    --config "$RCLONE_CONFIG" \
    --min-age "${REMOTE_RETENTION_DAYS}d" \
    --max-depth 1 \
    --include 'switchly-licensing-*.db.gz'
fi

find "$BACKUP_DIR" \
  -type f \
  -name 'switchly-licensing-*.db.gz' \
  -mtime +14 \
  -delete
