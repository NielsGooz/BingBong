#!/usr/bin/env bash
# Proves that everything built so far works. Any failure ends with a non-zero exit code.
# Needs: Docker, .NET 10 SDK, Node, pnpm, and Edge (or CHANNEL= with Playwright's Chromium).
set -euo pipefail
cd "$(dirname "$0")"
export MSYS_NO_PATHCONV=1
export LAN_IP=${VERIFY_IP:-127.0.0.1} HTTPS_PORT=18443 HTTP_PORT=18000 RTC_PORT=18189
export CHANNEL=${CHANNEL-msedge}
dc() { docker compose -f compose.yaml -f compose.override.yaml -f compose.verify.yaml "$@"; }
step() { printf '\n== %s\n' "$*"; }

step "Engine: sound tests"
dotnet test engine.tests -c Release --nologo -v q

step "API: accounts, permissions, week plan, library, alarms and intercom"
dotnet test api.tests --nologo -v q

step "Web: types, lint, logic tests"
(cd web && pnpm install --frozen-lockfile && pnpm exec next typegen && pnpm exec tsc --noEmit && pnpm lint && pnpm test)

step "Containers: build and start"
free=$(df -Pk . | awk 'NR==2 {print int($4 / 1048576)}')
[ "$free" -ge 10 ] || { echo "Only $free GB free on this disk. The images need about 10 GB."; exit 1; }
trap 'code=$?; [ $code -eq 0 ] || dc logs --tail 40 || true; dc down -v --timeout 2 >/dev/null 2>&1 || true; exit $code' EXIT
dc down -v --timeout 2 >/dev/null 2>&1 || true # An interrupted run leaves its accounts behind.
dc build || dc build # Once more, for a download that arrived damaged. The checksums stay.
mkdir -p media/verify
dc run --rm --no-deps -v "$(pwd -W 2>/dev/null || pwd)/media/verify:/out" --user root --entrypoint ffmpeg engine \
  -hide_banner -loglevel error -y $(for hz in 440 880; do echo "-f lavfi -i sine=frequency=$hz:sample_rate=48000:duration=3600"; done) \
  -map 0 -af volume=10dB -ac 2 -b:a 64k /out/440.mp3 -map 1 -af volume=10dB -ac 2 -b:a 64k /out/880.mp3
dc up -d --wait

step "Closed doors: nothing can publish, the engine is not exposed"
code() { curl -sk -o /dev/null -w '%{http_code}' "$@"; }
[ "$(code -X POST https://localhost:18443/live/everywhere/whip)" = 405 ] || [ "$(code -X POST https://localhost:18443/live/everywhere/whip)" = 404 ]
[ "$(code https://localhost:18443/healthz)" = 404 ]
# Over plain HTTP only listening works. The console and the API are sent to HTTPS.
[ "$(code http://localhost:18000/speaker)" = 200 ]
[ "$(code http://localhost:18000/)" = 302 ]
[ "$(code http://localhost:18000/speaker.html)" = 302 ]
[ "$(code -X POST http://localhost:18000/api/health)" = 302 ]
[ "$(code -X POST http://localhost:18000/live/everywhere/whip)" = 302 ]
[ "$(code -X POST http://localhost:18000/api/setup)" = 302 ]
[ "$(code https://localhost:18443/api/health)" = 200 ]

step "Voices: both languages speak, without internet"
dc exec -T tts python - <<'PY'
import json, urllib.error, urllib.request
def ask(**body):
    return urllib.request.urlopen(urllib.request.Request("http://localhost:8080/speak", json.dumps(body).encode())).read()
# The same sentence as in Canora's own samples, where it takes 6.175 s.
said = len(ask(text="Goedemorgen! Vandaag wordt het een zonnige dag met temperaturen rond de 21 graden.", voice="noor")) / 48000
assert 5.9 < said < 6.5, said
assert 2 < len(ask(text="Lunch is ready in the canteen.", voice="heart")) / 48000 < 5
for wrong in (dict(text="...", voice="noor"), dict(text="x", voice="../x"), dict(text="x")):
    try:
        ask(**wrong)
    except urllib.error.HTTPError as e:
        assert e.code in (400, 422), e.code
    else:
        raise AssertionError(wrong)
try:
    urllib.request.urlopen("https://huggingface.co", timeout=3)
except OSError:
    print("no way out: good")
else:
    raise AssertionError("the voices can reach the internet")
PY

step "Browser: first-time setup, console, permissions, real stream, restarts"
(cd web && pnpm exec playwright install webkit && BASE_URL=https://localhost:18443 PROXY_URL=https://localhost:18444 pnpm exec playwright test --reporter=list)

step "Everything passed"
