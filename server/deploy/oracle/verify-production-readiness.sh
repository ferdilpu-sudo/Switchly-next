#!/usr/bin/env bash
set -euo pipefail

API_BASE="${SWITCHLY_API_BASE:-https://api.switchly.site}"
DB_PATH="${SWITCHLY_DB_PATH:-/var/lib/switchly-licensing/switchly-licensing.db}"
PRIVATE_KEY="${SWITCHLY_ENTITLEMENT_PRIVATE_KEY:-/etc/switchly-licensing/entitlement-private.pem}"
EXPECTED_FINGERPRINT="${SWITCHLY_ENTITLEMENT_KEY_SHA256:-DC9E5634D92538F338D0058CDFBA39D8221CD073FCB910B1565BE9966FE1A782}"
EXPECTED_MIGRATION="${SWITCHLY_EXPECTED_MIGRATION:-20260911183000_HardenBillingOrderGrant}"
RUN_BACKUP_RESTORE=false

if [[ "${1:-}" == "--with-backup-restore" ]]; then
  RUN_BACKUP_RESTORE=true
elif [[ -n "${1:-}" ]]; then
  echo "Usage: $0 [--with-backup-restore]" >&2
  exit 1
fi

for command_name in curl sqlite3 openssl sha256sum systemctl mktemp python3 cmp nginx; do
  command -v "$command_name" >/dev/null 2>&1 || {
    echo "MISSING DEPENDENCY: $command_name" >&2
    exit 1
  }
done

if [[ ! -f "$DB_PATH" ]]; then
  echo "Licensing database not found: $DB_PATH" >&2
  exit 1
fi

if [[ ! -f "$PRIVATE_KEY" ]]; then
  echo "Entitlement private key not found: $PRIVATE_KEY" >&2
  exit 1
fi

APP_DIR="/opt/switchly/licensing/current"
APP_BINARY="$APP_DIR/Switchly.Licensing.Api"
if [[ ! -x "$APP_BINARY" ]]; then
  echo "Licensing API executable not found: $APP_BINARY" >&2
  exit 1
fi

echo "== Switchly Oracle production readiness =="

systemctl is-active --quiet switchly-licensing
echo "PASS service: switchly-licensing active"

systemctl is-enabled --quiet switchly-licensing-backup.timer
systemctl is-active --quiet switchly-licensing-backup.timer
echo "PASS backup timer: enabled and active"

NGINX_CONFIG="$(nginx -T 2>&1)"
if ! grep -q 'real_ip_header CF-Connecting-IP;' <<<"$NGINX_CONFIG"; then
  echo "Nginx is not configured to restore the Cloudflare visitor IP." >&2
  exit 1
fi
if ! grep -q 'proxy_set_header X-Forwarded-For \$remote_addr;' <<<"$NGINX_CONFIG"; then
  echo "Nginx is not forwarding the normalized visitor IP to the API." >&2
  exit 1
fi
echo "PASS Cloudflare real-client-IP forwarding"

if [[ "$API_BASE" != https://* ]]; then
  echo "Production API base must use HTTPS: $API_BASE" >&2
  exit 1
fi

HSTS_HEADER="$(
  curl -fsSI "$API_BASE/health/live" |
    tr -d '\r' |
    grep -i '^strict-transport-security:' ||
    true
)"
if [[ -z "$HSTS_HEADER" ]]; then
  echo "Public licensing API is missing Strict-Transport-Security." >&2
  exit 1
fi
echo "PASS public HTTPS and HSTS policy"

check_health_endpoint() {
  local path="$1"
  local public_url="$API_BASE$path"
  local local_url="http://127.0.0.1:5187$path"
  local public_status
  local local_status

  public_status="$(curl -sS -o /dev/null -w '%{http_code}' "$public_url" || true)"
  if [[ "$public_status" == "200" ]]; then
    echo "PASS $path"
    return
  fi

  local_status="$(curl -sS -o /dev/null -w '%{http_code}' -H 'Host: api.switchly.site' "$local_url" || true)"

  echo "Health endpoint failed: $path" >&2
  echo "Public HTTPS status : $public_status" >&2
  echo "Local API status    : $local_status" >&2

  if [[ "$local_status" == "404" ]]; then
    echo "The deployed Licensing API does not expose $path." >&2
    echo "Redeploy the current production API before continuing." >&2
  elif [[ "$local_status" == "200" && "$public_status" != "200" ]]; then
    echo "The local API is healthy but the public reverse proxy path is not." >&2
    echo "Inspect the api.switchly.site Nginx configuration." >&2
  else
    echo "Inspect switchly-licensing service logs and the reverse proxy." >&2
  fi

  exit 1
}

check_health_endpoint "/health/live"
check_health_endpoint "/health/ready"
check_health_endpoint "/health/commerce"

INTEGRITY="$(sqlite3 "$DB_PATH" 'PRAGMA integrity_check;')"
if [[ "$INTEGRITY" != "ok" ]]; then
  echo "SQLite integrity check failed: $INTEGRITY" >&2
  exit 1
fi
echo "PASS SQLite integrity: ok"

JOURNAL_MODE="$(sqlite3 "$DB_PATH" 'PRAGMA journal_mode;' | tr '[:upper:]' '[:lower:]')"
if [[ "$JOURNAL_MODE" != "wal" ]]; then
  echo "SQLite journal mode is not WAL: $JOURNAL_MODE" >&2
  exit 1
fi
echo "PASS SQLite journal mode: WAL"

MIGRATION_FOUND="$(
  sqlite3 "$DB_PATH"     "SELECT COUNT(*) FROM __EFMigrationsHistory WHERE MigrationId='$EXPECTED_MIGRATION';"
)"
if [[ "$MIGRATION_FOUND" != "1" ]]; then
  echo "Expected EF migration is missing: $EXPECTED_MIGRATION" >&2
  exit 1
fi
echo "PASS EF migration: $EXPECTED_MIGRATION"

TMP_DIR="$(mktemp -d)"
trap 'rm -rf "$TMP_DIR"' EXIT
umask 077

API_PUBLIC_KEY_PEM="$TMP_DIR/api-entitlement-public.pem"
API_PUBLIC_KEY_DER="$TMP_DIR/api-entitlement-public.der"
LOCAL_PUBLIC_KEY_DER="$TMP_DIR/local-entitlement-public.der"

curl -fsS "$API_BASE/v1/licensing/public-key" |
  python3 -c 'import json,sys; data=json.load(sys.stdin); assert data["algorithm"]=="ECDSA_P256_SHA256"; sys.stdout.write(data["public_key_pem"])'   > "$API_PUBLIC_KEY_PEM"

API_PEM_FINGERPRINT="$(sha256sum "$API_PUBLIC_KEY_PEM" | awk '{print toupper($1)}')"
if [[ "$API_PEM_FINGERPRINT" != "$EXPECTED_FINGERPRINT" ]]; then
  echo "Published entitlement key fingerprint mismatch." >&2
  echo "Expected: $EXPECTED_FINGERPRINT" >&2
  echo "Actual:   $API_PEM_FINGERPRINT" >&2
  exit 1
fi
echo "PASS published entitlement key fingerprint: $API_PEM_FINGERPRINT"

openssl pkey   -pubin   -in "$API_PUBLIC_KEY_PEM"   -outform DER   -out "$API_PUBLIC_KEY_DER"   2>/dev/null

openssl pkey   -in "$PRIVATE_KEY"   -pubout   -outform DER   -out "$LOCAL_PUBLIC_KEY_DER"   2>/dev/null

if ! cmp -s "$API_PUBLIC_KEY_DER" "$LOCAL_PUBLIC_KEY_DER"; then
  echo "Live entitlement private key does not match the public key served by the API." >&2
  echo "Published DER SHA256: $(sha256sum "$API_PUBLIC_KEY_DER" | awk '{print toupper($1)}')" >&2
  echo "Local DER SHA256    : $(sha256sum "$LOCAL_PUBLIC_KEY_DER" | awk '{print toupper($1)}')" >&2
  exit 1
fi
echo "PASS live entitlement private key matches published public key"

KEY_MODE="$(stat -c '%a' "$PRIVATE_KEY")"
if [[ "$KEY_MODE" != "640" && "$KEY_MODE" != "600" ]]; then
  echo "Entitlement private key permissions are too broad: $KEY_MODE" >&2
  exit 1
fi
echo "PASS entitlement key permissions: $KEY_MODE"

APP_DIR_MODE="$(stat -c '%a' "$APP_DIR")"
APP_DIR_OWNER="$(stat -c '%U:%G' "$APP_DIR")"
APP_BINARY_MODE="$(stat -c '%a' "$APP_BINARY")"
APP_BINARY_OWNER="$(stat -c '%U:%G' "$APP_BINARY")"

if (( (8#$APP_DIR_MODE & 18) != 0 )); then
  echo "Application directory must not be group/world writable: $APP_DIR_MODE" >&2
  exit 1
fi
if (( (8#$APP_BINARY_MODE & 18) != 0 )); then
  echo "Application executable must not be group/world writable: $APP_BINARY_MODE" >&2
  exit 1
fi
if [[ "$APP_DIR_OWNER" != "root:root" ]]; then
  echo "Application directory must be owned by root:root, not $APP_DIR_OWNER" >&2
  exit 1
fi
if [[ "$APP_BINARY_OWNER" != "root:root" ]]; then
  echo "Application executable must be owned by root:root, not $APP_BINARY_OWNER" >&2
  exit 1
fi
echo "PASS application directory permissions: $APP_DIR_MODE $APP_DIR_OWNER"
echo "PASS application executable permissions: $APP_BINARY_MODE $APP_BINARY_OWNER"

if $RUN_BACKUP_RESTORE; then
  if [[ ! -x /usr/local/bin/switchly-verify-backup-restore ]]; then
    echo "Backup restore verifier is not installed." >&2
    exit 1
  fi

  if [[ -f /etc/switchly-licensing-backup.env ]]; then
    set -a
    # shellcheck disable=SC1091
    source /etc/switchly-licensing-backup.env
    set +a
  fi

  /usr/local/bin/switchly-verify-backup-restore
  echo "PASS off-host backup restore drill"
fi

echo
echo "ORACLE PRODUCTION READINESS: PASS"
if ! $RUN_BACKUP_RESTORE; then
  echo "Note: run again with --with-backup-restore for the off-host restore gate."
fi
