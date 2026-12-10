#!/bin/sh
# certbot deploy hook: copy the live certificate to /etc/letsencrypt/labsoft-nginx, readable by the
# nginx group (gid 101) only. certbot's own archive stays root-only. Runs after issue and each renewal.
set -eu
SRC="${RENEWED_LINEAGE:?}"
DST=/etc/letsencrypt/labsoft-nginx
[ -s "$SRC/fullchain.pem" ] && [ -s "$SRC/privkey.pem" ] || exit 0

mkdir -p "$DST"
chown 0:101 "$DST"
chmod 0750 "$DST"
umask 027
cp -L "$SRC/fullchain.pem" "$DST/fullchain.pem.new"
cp -L "$SRC/privkey.pem" "$DST/privkey.pem.new"
chown 0:101 "$DST/fullchain.pem.new" "$DST/privkey.pem.new"
chmod 0644 "$DST/fullchain.pem.new"
chmod 0640 "$DST/privkey.pem.new"
# Key first, then chain: nginx's watcher keys off the chain's mtime.
mv -f "$DST/privkey.pem.new" "$DST/privkey.pem"
mv -f "$DST/fullchain.pem.new" "$DST/fullchain.pem"
echo "Deployed certificate from $SRC for nginx" >&2
