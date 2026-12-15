#!/bin/sh
# Uses the company certificate from deploy/certs. Without one it makes a temporary self-signed certificate.
# /run/tls is a volume, so an exception that someone made in a browser survives an update.
set -e
mkdir -p /run/tls
names="DNS:localhost,DNS:${SITE_HOST:-bingbong.local},IP:127.0.0.1,IP:${LAN_IP:-127.0.0.1}"
if [ -s /certs/tls.crt ] && [ -s /certs/tls.key ]; then
  cp /certs/tls.crt /certs/tls.key /run/tls/
  rm -f /run/tls/self-signed
  echo "certificate: company certificate from deploy/certs"
elif [ "$(cat /run/tls/self-signed 2>/dev/null)" = "$names" ] && openssl x509 -checkend 2592000 -noout -in /run/tls/tls.crt >/dev/null; then
  echo "certificate: temporary self-signed, kept"
else
  # A plain server certificate. Phones are stricter about one that claims to be an authority.
  printf '[req]\ndistinguished_name=dn\nprompt=no\nx509_extensions=ext\n[dn]\nCN=BingBong temporary certificate\n[ext]\nbasicConstraints=critical,CA:FALSE\nkeyUsage=critical,digitalSignature\nextendedKeyUsage=serverAuth\nsubjectAltName=%s\n' "$names" > /tmp/cert.cnf
  openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:prime256v1 -nodes -days 365 -config /tmp/cert.cnf \
    -keyout /run/tls/tls.key -out /run/tls/tls.crt 2>/dev/null
  printf %s "$names" > /run/tls/self-signed
  echo "certificate: temporary self-signed, browsers will warn"
fi
