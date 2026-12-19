#!/bin/sh
# Runs when the container starts: builds the QR code and the page from the PUBLIC_URL given by run.sh.
set -e
URL="${PUBLIC_URL:-http://localhost:8080}"
HTML=/usr/share/nginx/html
qrencode -t SVG -m 1 -s 8 -o "$HTML/qr.svg" "$URL"
if [ -n "$TESTFLIGHT_URL" ]; then
  IOS="<a class=\"btn\" href=\"$TESTFLIGHT_URL\">Get it on TestFlight</a>"
else
  IOS="<p class=\"muted\">The iPhone version is installed through TestFlight. Ask the host for the TestFlight link.</p>"
fi
sed -e "s#__URL__#$URL#g" /opt/index.template.html > "$HTML/index.html"
# the iPhone block contains slashes and quotes, so it is added with a small awk instead of sed
awk -v ios="$IOS" '{ gsub(/__IOS__/, ios); print }' "$HTML/index.html" > "$HTML/index.tmp" && mv "$HTML/index.tmp" "$HTML/index.html"
if [ ! -f "$HTML/RealStrike.apk" ]; then echo "WARNING: no APK mounted at $HTML/RealStrike.apk (run.sh does this)"; fi
echo "RealStrike install station: $URL"
