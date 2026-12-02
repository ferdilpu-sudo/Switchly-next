#!/usr/bin/env bash
set -euo pipefail

EXPECTED_FINGERPRINT="${SWITCHLY_ENTITLEMENT_KEY_SHA256:-DC9E5634D92538F338D0058CDFBA39D8221CD073FCB910B1565BE9966FE1A782}"
API_BASE="${SWITCHLY_API_BASE:-https://api.switchly.site}"
ENCRYPTED_KEY="${1:-}"

if [[ -z "$ENCRYPTED_KEY" ]]; then
  echo "Usage: $0 /path/to/switchly-entitlement-private.pem.enc" >&2
  exit 1
fi
if [[ ! -f "$ENCRYPTED_KEY" ]]; then
  echo "Encrypted entitlement key was not found: $ENCRYPTED_KEY" >&2
  exit 1
fi

for command_name in curl openssl sha256sum mktemp python3 cmp; do
  command -v "$command_name" >/dev/null 2>&1 || {
    echo "$command_name is required." >&2
    exit 1
  }
done

TMP_DIR="$(mktemp -d)"
trap 'rm -rf "$TMP_DIR"' EXIT
umask 077

PRIVATE_KEY="$TMP_DIR/entitlement-private.pem"
RECOVERED_PUBLIC_DER="$TMP_DIR/recovered-entitlement-public.der"
API_PUBLIC_KEY_PEM="$TMP_DIR/api-entitlement-public.pem"
API_PUBLIC_KEY_DER="$TMP_DIR/api-entitlement-public.der"

echo "Decrypting recovery copy to a temporary protected path."
openssl enc -d -aes-256-cbc -pbkdf2 -iter 200000 \
  -in "$ENCRYPTED_KEY" \
  -out "$PRIVATE_KEY"

curl -fsS "$API_BASE/v1/licensing/public-key" |
  python3 -c 'import json,sys; data=json.load(sys.stdin); assert data["algorithm"]=="ECDSA_P256_SHA256"; sys.stdout.write(data["public_key_pem"])'   > "$API_PUBLIC_KEY_PEM"

API_PEM_FINGERPRINT="$(sha256sum "$API_PUBLIC_KEY_PEM" | awk '{print toupper($1)}')"
if [[ "$API_PEM_FINGERPRINT" != "$EXPECTED_FINGERPRINT" ]]; then
  echo "Published entitlement key fingerprint mismatch." >&2
  echo "Expected: $EXPECTED_FINGERPRINT" >&2
  echo "Actual:   $API_PEM_FINGERPRINT" >&2
  exit 1
fi

openssl pkey \
  -pubin \
  -in "$API_PUBLIC_KEY_PEM" \
  -outform DER \
  -out "$API_PUBLIC_KEY_DER"

openssl pkey \
  -in "$PRIVATE_KEY" \
  -pubout \
  -outform DER \
  -out "$RECOVERED_PUBLIC_DER"

if ! cmp -s "$API_PUBLIC_KEY_DER" "$RECOVERED_PUBLIC_DER"; then
  echo "Recovered entitlement private key does not match the production public key." >&2
  exit 1
fi

echo "ENTITLEMENT KEY RECOVERY DRILL: PASS"
echo "Published fingerprint: $API_PEM_FINGERPRINT"
