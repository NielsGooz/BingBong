# Listening: the speaker page, its sound and the live state. Needs no account.
root /usr/share/nginx/html;
add_header X-Content-Type-Options nosniff always;
add_header X-Frame-Options DENY always;
add_header Referrer-Policy same-origin always;

# A variable in proxy_pass makes nginx look the name up again, so a restarted container is found.
resolver 127.0.0.11 valid=5s;
proxy_http_version 1.1;
proxy_set_header Host $http_host;
proxy_set_header X-Forwarded-For $remote_addr;
proxy_set_header X-Forwarded-Proto $scheme;

location = /speaker {
  try_files /speaker.html =404;
}
location = /icon.svg {}
location /_next/ {
  try_files $uri =404;
}
location /_next/static/ {
  expires 1y;
}
location ~ ^/hub(/|$) {
  set $api http://api:8080;
  proxy_pass $api;
  # Headers set here replace the ones above, so they are repeated.
  proxy_set_header Host $http_host;
  proxy_set_header X-Forwarded-For $remote_addr;
  proxy_set_header X-Forwarded-Proto $scheme;
  proxy_set_header Upgrade $http_upgrade;
  proxy_set_header Connection $connection_upgrade;
  proxy_read_timeout 1h;
  proxy_buffering off;
}
# Album covers and station logos. Reading only, also over plain HTTP.
location ~ ^/api/(covers|logos)/[A-Za-z0-9-]+$ {
  limit_except GET { deny all; }
  set $api http://api:8080;
  proxy_pass $api;
}
# Publishing (WHIP) is not passed on.
location ~ ^/live/[a-z0-9-]+/whep(/|$) {
  set $media http://mediamtx:8889;
  proxy_pass $media;
}
