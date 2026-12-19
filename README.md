# RealStrike

A real-world "laser tag" shooter for phones. The back camera is your gun scope: you shoot **real people in the room**
who have joined the match and been scanned, and only that player's health drops. 2 to 5 players, iPhone and Android can mix.
No account, no server: one phone hosts the room and the others join over the same Wi-Fi or the host's hotspot.

> Play only with people who agreed to play. Never aim at strangers, police or security staff, and stay away from roads and crowds.

## How it works

- **Rooms:** the admin's phone hosts a room (TCP port 47800, `Assets/Scripts/Net/LocalRoomHost.cs`). Others join with a 4-character
  code. Phones must be on the host's Wi-Fi or hotspot (some routers block phone-to-phone traffic; the hotspot always works, even offline).
- **Who is who:** every player is scanned once (front, left, back, right) by a friend. The scan stores clothing colours, so a hit is
  credited to the right person. The scan is remembered for 12 hours and can be redone ("Changed clothes?").
- **Hits:** on-device body-pose detection (MediaPipe) finds the hit zone; head x2, torso x1, arm x0.75, leg x0.5.
  A person only counts as a target while holding a phone.
- **Match:** 7 weapons (handguns, assault rifles, shotgun, snipers), armour and health, 5-minute rounds with a leaderboard.
  Players joining mid-round wait in the room for the next round.

## Project layout

| Path | What |
|---|---|
| `Assets/Scripts/Game/` | `GameBootstrap` (wires everything), `PlayerTracker` |
| `Assets/Scripts/Pose/`, `Camera/` | MediaPipe pose + phone detection, camera frames, scan colours |
| `Assets/Scripts/Combat/` | weapons, damage, ammo, hit validation |
| `Assets/Scripts/Net/` | room host and client (plain TCP, JSON lines) |
| `Assets/Scripts/UI/` | design system `Ds.cs`, lobby screens, in-match HUD (all built from code) |
| `Assets/Scripts/Editor/` | build scripts, UI preview renderer, icon builder |
| `Assets/Resources/` | Figma icons and photos, fonts, gun pictures |
| `Assets/Models/` | pose and phone-detection models (`.bytes`) |
| `tools/lantest/` | tests for the room host (run without Unity) |
| `release/` | store release guide, privacy policy, store listing text |
| `server/` | optional old WebSocket relay, **not used** by the current game |

## Set up

1. Install **Unity 6000.7.1f1** with the iOS and Android build modules (Xcode for iOS, Android Studio SDK/NDK for Android).
2. Clone, then add the **MediaPipe Unity plugin** (not stored in git, about 390 MB): download `MediaPipeUnity.0.16.3.unitypackage`
   from <https://github.com/homuler/MediaPipeUnityPlugin/releases> and import it (Assets > Import Package > Custom Package).
   `Editor/MediaPipeDefineSetter.cs` then adds the `RWS_MEDIAPIPE` define. Without the plugin the project still opens and
   runs with a fake target.
3. Open the folder in Unity Hub. The scene and the HUD are created from code; no scene setup is needed.

## Build

Batch builds (see `release/RELEASE.md` for store builds, signing and the release flags):

```bash
UNITY=/Applications/Unity/Hub/Editor/6000.7.1f1/Unity.app/Contents/MacOS/Unity
$UNITY -batchmode -nographics -quit -projectPath . -buildTarget Android -executeMethod RWS.EditorTools.BuildTools.BuildAndroid
$UNITY -batchmode -nographics -quit -projectPath . -buildTarget iOS     -executeMethod RWS.EditorTools.BuildTools.BuildIOS
```

Outputs go to `Builds/` (ignored by git). Publish APKs through GitHub Releases, never commit them.

## Tests and previews

```bash
cd tools/lantest && dotnet run -c Release        # room host: join, ready, kick, late join, 5-player limit
UNITY ... -executeMethod RWS.EditorTools.UiPreview.Render      # lobby screens to PNG (not with -nographics)
UNITY ... -executeMethod RWS.EditorTools.UiPreview.RenderHud   # in-match HUD to PNG
```

## Signing and secrets

Keystores, provisioning files and `.env` files are git-ignored. Signing values are passed as environment variables at build time
(`release/RELEASE.md`). Never commit them.

## Status

Playtested by the author on iPhone 13 and Android phones. Not yet tested at scale or with many device models; see
`release/RELEASE.md` for what is still needed before a store release (store accounts, signing keystore, hosted privacy policy).
