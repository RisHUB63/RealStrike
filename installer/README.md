# RealStrike install station (Docker)

Serves the Android APK to phones on the same Wi-Fi: a page with a download button and a QR code.

```bash
./run.sh                                   # uses ../Builds/Android/RWShooter.apk
./run.sh ~/Desktop/RealStrike-1.0.0.apk    # or any APK
TESTFLIGHT_URL=https://testflight.apple.com/join/XXXX ./run.sh   # also shows the iPhone link
```

Needs Docker running on the laptop. Phones open the printed address (or scan the QR). The APK is mounted, not baked into
the image, so the image stays small and the page always serves your newest build.

**iPhone:** Docker cannot install apps on an iPhone (no USB passthrough on Mac, and iOS only runs apps Apple signed for that
phone). Use TestFlight and put its link in `TESTFLIGHT_URL`.
