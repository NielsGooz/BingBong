#!/bin/sh
# Uses the company certificate from deploy/certs. Without one it makes a temporary self-signed certificate.
set -e
mkdir -p /run/tls
if [ -s /certs/tls.crt ] && [ -s /certs/tls.key ]; then
  cp /certs/tls.crt /certs/tls.key /run/tls/
  echo "certificate: company certificate from deploy/certs"
else
  openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:prime256v1 -nodes -days 365 \
    -subj "/CN=bingbong" -addext "subjectAltName=DNS:localhost,DNS:${SITE_HOST:-bingbong.local},IP:127.0.0.1,IP:${LAN_IP:-127.0.0.1}" \
    -keyout /run/tls/tls.key -out /run/tls/tls.crt 2>/dev/null
  echo "certificate: temporary self-signed, browsers will warn"
fi
