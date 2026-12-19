#!/bin/sh
# Starts the RealStrike install station on this laptop.
#   ./run.sh [path/to/RealStrike.apk]        (default: ../Builds/Android/RWShooter.apk)
# Phones on the same Wi-Fi open the printed address (or scan the QR code on the page).
# Optional:  TESTFLIGHT_URL=https://testflight.apple.com/join/XXXX ./run.sh
set -e
cd "$(dirname "$0")"
APK="${1:-../Builds/Android/RWShooter.apk}"
[ -f "$APK" ] || { echo "APK not found: $APK"; exit 1; }
APK="$(cd "$(dirname "$APK")" && pwd)/$(basename "$APK")"
PORT="${PORT:-8080}"
IP="$(ipconfig getifaddr en0 2>/dev/null || ipconfig getifaddr en1 2>/dev/null || hostname -I 2>/dev/null | awk '{print $1}')"
[ -n "$IP" ] || { echo "Could not find this laptop's Wi-Fi address. Set it:  LAPTOP_IP=192.168.x.x ./run.sh"; exit 1; }
IP="${LAPTOP_IP:-$IP}"
docker build -q -t realstrike-installer . >/dev/null
echo "Open on the phones:  http://$IP:$PORT     (Ctrl+C to stop)"
exec docker run --rm --name realstrike-installer -p "$PORT:80" \
  -e PUBLIC_URL="http://$IP:$PORT" -e TESTFLIGHT_URL="${TESTFLIGHT_URL:-}" \
  -v "$APK:/usr/share/nginx/html/RealStrike.apk:ro" realstrike-installer
