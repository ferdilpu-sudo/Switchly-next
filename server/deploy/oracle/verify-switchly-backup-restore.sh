#!/usr/bin/env bash
set -euo pipefail

REMOTE="${SWITCHLY_BACKUP_REMOTE:-}"
RCLONE_CONFIG="${SWITCHLY_RCLONE_CONFIG:-/etc/switchly-licensing/rclone.conf}"

if [[ -z "$REMOTE" ]]; then
  echo "SWITCHLY_BACKUP_REMOTE is required." >&2
  exit 1
fi

for command_name in rclone gzip sqlite3 mktemp; do
  command -v "$command_name" >/dev/null 2>&1 || {
    echo "$command_name is required." >&2
    exit 1
  }
done

TMP_DIR="$(mktemp -d)"
trap 'rm -rf "$TMP_DIR"' EXIT
umask 077

LATEST="$(
  rclone lsf "${REMOTE%/}" \
    --config "$RCLONE_CONFIG" \
    --files-only \
    --include 'switchly-licensing-*.db.gz' |
  sort |
  tail -n 1
)"

if [[ -z "$LATEST" ]]; then
  echo "No remote Switchly licensing backup was found." >&2
  exit 1
fi

ARCHIVE="$TMP_DIR/$LATEST"
RESTORED="$TMP_DIR/restored.db"

echo "Downloading remote backup: ${REMOTE%/}/$LATEST"
rclone copyto \
  "${REMOTE%/}/$LATEST" \
  "$ARCHIVE" \
  --config "$RCLONE_CONFIG"

gzip -t "$ARCHIVE"
gzip -dc "$ARCHIVE" > "$RESTORED"
chmod 600 "$RESTORED"

INTEGRITY="$(sqlite3 "$RESTORED" 'PRAGMA integrity_check;')"
if [[ "$INTEGRITY" != "ok" ]]; then
  echo "SQLite integrity check failed: $INTEGRITY" >&2
  exit 1
fi

for table_name in Users AuthChallenges AuthSessions Subscriptions DeviceActivations BillingOrders PaymentEvents; do
  FOUND="$(
    sqlite3 "$RESTORED" \
      "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='$table_name';"
  )"
  if [[ "$FOUND" != "1" ]]; then
    echo "Required table is missing from restored backup: $table_name" >&2
    exit 1
  fi
done

echo "REMOTE BACKUP RESTORE DRILL: PASS"
echo "Backup: ${REMOTE%/}/$LATEST"
echo "SQLite integrity: ok"
