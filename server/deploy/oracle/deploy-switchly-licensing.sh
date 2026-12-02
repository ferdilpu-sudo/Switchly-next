#!/usr/bin/env bash
set -euo pipefail

STAGING_DIR="${1:-}"
APP_ROOT="/opt/switchly/licensing"
CURRENT_DIR="$APP_ROOT/current"
RELEASES_DIR="$APP_ROOT/releases"
SERVICE="switchly-licensing"
STAMP="$(date -u +%Y%m%dT%H%M%SZ)"
ROLLBACK_DIR="$RELEASES_DIR/$STAMP"

if [[ "$EUID" -ne 0 ]]; then
  echo "Run this deployment helper as root." >&2
  exit 1
fi

if [[ -z "$STAGING_DIR" ]]; then
  echo "Usage: $0 /path/to/published-linux-arm64" >&2
  exit 1
fi

STAGING_DIR="$(readlink -f "$STAGING_DIR")"
if [[ ! -d "$STAGING_DIR" ]]; then
  echo "Staging directory not found: $STAGING_DIR" >&2
  exit 1
fi

if [[ ! -f "$STAGING_DIR/Switchly.Licensing.Api" ]]; then
  echo "Published API executable is missing from staging." >&2
  exit 1
fi

if [[ ! -f /etc/switchly-licensing.env ]]; then
  echo "Production environment file is missing." >&2
  exit 1
fi

if [[ ! -f /etc/switchly-licensing/entitlement-private.pem ]]; then
  echo "Persistent entitlement signing key is missing." >&2
  exit 1
fi

mkdir -p "$RELEASES_DIR"

rollback() {
  echo "Deployment validation failed. Rolling back..." >&2
  systemctl stop "$SERVICE" || true
  rm -rf "$CURRENT_DIR"
  if [[ -d "$ROLLBACK_DIR" ]]; then
    mv "$ROLLBACK_DIR" "$CURRENT_DIR"
  fi
  systemctl start "$SERVICE" || true
  exit 1
}

echo "Stopping $SERVICE..."
systemctl stop "$SERVICE"

if [[ -d "$CURRENT_DIR" ]]; then
  echo "Preserving previous release at $ROLLBACK_DIR"
  mv "$CURRENT_DIR" "$ROLLBACK_DIR"
fi

install -d -o root -g root -m 755 "$CURRENT_DIR"
cp -a "$STAGING_DIR"/. "$CURRENT_DIR"/

chown -R root:root "$CURRENT_DIR"
find "$CURRENT_DIR" -type d -exec chmod 755 {} +
find "$CURRENT_DIR" -type f -exec chmod 644 {} +
chmod 755 "$CURRENT_DIR/Switchly.Licensing.Api"
if [[ -f "$CURRENT_DIR/createdump" ]]; then
  chmod 755 "$CURRENT_DIR/createdump"
fi

echo "Starting $SERVICE..."
systemctl start "$SERVICE"

READY=false
for _ in {1..30}; do
  STATUS="$(
    curl -sS -o /dev/null -w '%{http_code}'       -H 'Host: api.switchly.site'       http://127.0.0.1:5187/health/ready || true
  )"
  if [[ "$STATUS" == "200" ]]; then
    READY=true
    break
  fi
  sleep 1
done

if ! $READY; then
  journalctl -u "$SERVICE" -n 80 --no-pager >&2 || true
  rollback
fi

COMMERCE_STATUS="$(
  curl -sS -o /dev/null -w '%{http_code}' \
    -H 'Host: api.switchly.site' \
    http://127.0.0.1:5187/health/commerce || true
)"
if [[ "$COMMERCE_STATUS" != "200" ]]; then
  echo "Production commerce readiness failed with HTTP $COMMERCE_STATUS." >&2
  journalctl -u "$SERVICE" -n 80 --no-pager >&2 || true
  rollback
fi

LIVE_STATUS="$(
  curl -sS -o /dev/null -w '%{http_code}'     -H 'Host: api.switchly.site'     http://127.0.0.1:5187/health/live || true
)"
if [[ "$LIVE_STATUS" != "200" ]]; then
  rollback
fi

echo "DEPLOYMENT: PASS"
echo "Current release : $CURRENT_DIR"
echo "Rollback release: $ROLLBACK_DIR"
echo "health/live     : 200"
echo "health/ready    : 200"
echo "health/commerce : 200"
