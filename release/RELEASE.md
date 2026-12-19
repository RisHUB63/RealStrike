# Releasing RealStrike on the App Store and Google Play

Checked against the store rules as of December 2026:

- **Google Play:** new apps and updates must target **Android 16 (API 36)** from 31 Aug 2026. The build targets API 36.
- **Google Play:** apps must be uploaded as an **Android App Bundle (.aab)**.
- **Google Play:** apps targeting Android 15 and later must support **16 KB memory pages**. Every native library in the build already does; this was checked on the APK.
- **Google Play, new personal developer accounts:** you must run a **closed test with at least 12 testers for 14 days** before you can apply for production.
- **Apple:** uploads must be built with **Xcode 26 or later** and the iOS 26 SDK. This Mac has Xcode 27.

Steps 1–4 are things only you can do (accounts, money, a domain, signing keys). Steps 5–7 use the scripts already in the project.

---

## 1. Developer accounts (you)

- **Apple Developer Program**: US$99 a year, at developer.apple.com/programs. The free "personal team" used for testing cannot publish. After you join, put your new **Team ID** in `Assets/Scripts/Editor/BuildTools.cs` (`appleDeveloperTeamID`).
- **Google Play Console**: one-time US$25, at play.google.com/console. Google checks your identity, which can take a few days.

## 2. Choose the app ID (decide before the first upload, it can never change)

The ID is currently `com.rws.realworldshooter` (`BundleId` in `BuildTools.cs`). It is permanent once an app is published, so change it now if you want your own, for example `com.yourname.realstrike`.

## 3. Game server: not needed any more

Rooms are hosted on the **admin's phone**:
- **The host:** can be on Wi-Fi, or on mobile data with their hotspot switched on.
- **Other players:** join that Wi-Fi or that hotspot, then enter the room code.

Nothing runs on the internet, so there's no server to rent and no domain to buy.

The `server/` folder, with its Docker and Caddy setup, is kept only as an optional extra, in case you ever want internet play across different networks. You can skip the rest of this section.

1. Rent any small Linux server with Docker. 1 CPU and 1 GB is plenty to start.
2. Buy or use a domain. Point a subdomain, such as `play.yourdomain.com`, at the server's IP with a DNS **A record**.
3. Copy the `server/` folder to the server and run:
   ```
   RS_DOMAIN=play.yourdomain.com docker compose up -d
   ```
   Caddy gets a free HTTPS certificate automatically. Check `https://play.yourdomain.com/health`; it should answer `ok`.
4. The relay already has these protections:
   - a 5-player room limit
   - admin-only start
   - a cap of 60 messages a second per player
   - a cap of 10 connections per address
   - dead-connection cleanup
   - nothing written to disk

## 4. Android upload key (you, once; keep it safe forever)

```
keytool -genkeypair -v -keystore ~/realstrike-upload.keystore -alias realstrike -keyalg RSA -keysize 2048 -validity 10000
```

- **Choose the passwords yourself.**
- **Back up the file and the passwords.** Use Play App Signing, which Play Console offers on the first upload, so Google keeps the final signing key and this file is only your upload key.

## 5. Build the store versions

Set the version once per release, and raise the build number by 1 for every upload.

**Android (.aab):**
```
export RWS_RELEASE=1 RWS_VERSION=1.0.0 RWS_BUILD_NUMBER=1
export RWS_KEYSTORE=~/realstrike-upload.keystore RWS_KEY_ALIAS=realstrike
read -s RWS_KEYSTORE_PASS && export RWS_KEYSTORE_PASS   # type it, nothing is shown
read -s RWS_KEY_PASS && export RWS_KEY_PASS
/Applications/Unity/Hub/Editor/6000.7.1f1/Unity.app/Contents/MacOS/Unity -batchmode -nographics -quit \
  -projectPath ~/learning/RealWorldShooter -buildTarget Android \
  -executeMethod RWS.EditorTools.BuildTools.BuildAndroid -logFile /tmp/realstrike-android.log
```
This produces `Builds/Android/RealStrike.aab`.

**iOS (archive and upload):**
```
export RWS_RELEASE=1 RWS_VERSION=1.0.0 RWS_BUILD_NUMBER=1
/Applications/Unity/Hub/Editor/6000.7.1f1/Unity.app/Contents/MacOS/Unity -batchmode -nographics -quit \
  -projectPath ~/learning/RealWorldShooter -buildTarget iOS \
  -executeMethod RWS.EditorTools.BuildTools.BuildIOS -logFile /tmp/realstrike-ios.log
cd ~/learning/RealWorldShooter/Builds/iOS
xcodebuild -project Unity-iPhone.xcodeproj -scheme Unity-iPhone -configuration Release \
  -archivePath ../RealStrike.xcarchive -allowProvisioningUpdates archive
xcodebuild -exportArchive -archivePath ../RealStrike.xcarchive \
  -exportOptionsPlist ../../release/ExportOptions.plist -exportPath ../ipa -allowProvisioningUpdates
```
Or open the archive in Xcode (Window, then Organizer) and press **Distribute App**.

### What release mode changes automatically

- **Developer text:** the yellow debug text and its setting are gone.
- **Scan rule:** the match can only start once every player is scanned.
- **Network:** there's no plain-HTTP exception on iOS. The phones connect directly on the local network, and iOS asks each player once for local network access.
- **Device filter:** the app is offered only to phones that have ARKit (iPhone) or ARCore (Android).
- **iOS encryption:** iOS declares "standard encryption only", so App Store Connect does not ask about export compliance on every upload.

## 6. Testing before release

- **Apple, TestFlight:** upload the build, add yourself and friends as testers, and play a real match on the public server.
- **Google, closed test (required for new personal accounts):**
  1. Create a closed testing track.
  2. Add **12 or more testers** by email, or with a Google Group.
  3. Keep them testing for **14 days**.
  4. Then apply for production access in Play Console.

## 7. Store listings

The texts are in `release/store-listing.md` and the privacy policy is in `release/privacy-policy.md`. You still need to:

- **Privacy policy:** publish it at a public web address. Both stores require one.
- **Support page:** add a support URL or email address.
- **Screenshots:** take them on the phones in landscape, playing a real match.
  - **App Store:** iPhone 6.9" screenshots, 2868×1320 in landscape.
  - **Google Play:** at least 2 phone screenshots and a 1024×500 feature graphic.
- **Content rating:** answer the age-rating questionnaires honestly. Suggested answers are in the store listing file.
- **Data safety (Play) and App Privacy (Apple):** fill in both forms. The answers are in the privacy policy file.

## Review risks to know about

- **Pointing phones at people as weapons.** Present the game as **AR laser tag**: no blood, no realistic gore, and only people who have joined a match can be hit. The landing page shows a safety notice. Say all of this in the review notes too. Give the reviewer the steps:
  1. Install on two phones.
  2. Create a room on one phone and join it on the other.
  3. Scan each other.
  4. Start the match.
- **Two devices needed.** Apple's reviewers may not have a second person. Mention this in the review notes, and offer a video showing a match.
- **Local network.** Reviewers must put their two devices on the same Wi-Fi, or one on the other's hotspot, and allow local network access. Say so in the review notes.
