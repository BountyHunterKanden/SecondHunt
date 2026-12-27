<a name="installing"></a>
<p><a href="#installing"><img src="images/hy-h2-installing.webp" width="100%" alt="Installing"></a></p>

- [Android](#android)
- [Windows](#windows)
- [Linux](#linux)
- [Sync or move your saves and profile](#sync-or-move-your-saves)
- [Updating](#updating)
- [Importing the Prime games](#importing-the-prime-games)

You'll need your own _Metroid Prime Hunters_ (USA) ROM, version 1.0 or 1.1 (game code AMHE). Other regions aren't
supported yet, and the app will tell you if your file is one of them.

## Android

You'll need an Android 8.0+ device with OpenGL ES 3.0. A controller is recommended, but touch controls work too.

1. Download the APK from [Releases](https://github.com/BountyHunterKanden/SecondHunt/releases).
2. Open it on your device. Android will ask you to allow installs from your browser or file manager.
3. On first launch, pick your ROM file. Second Hunt unpacks it once, and after that it goes straight into the game.

**Play Protect** may say the app is harmful. It isn't, and Google has been asked to review it. Until then, tap More
details, then Install anyway.

## Windows

You'll need Windows 10 or 11, 64-bit, with a graphics card or chip that has OpenGL 3.3 or newer, and a keyboard and
mouse or a controller.

1. Download the Windows zip from [Releases](https://github.com/BountyHunterKanden/SecondHunt/releases) and unzip it
   anywhere you can write to (not Program Files).
2. Open `SecondHunt.exe`. Windows may say it protected your PC, since the app isn't signed with a paid certificate.
   Click More info, then Run anyway.
3. On first launch, choose where to keep your files: APPDATA (`%LOCALAPPDATA%\Second Hunt`) or PORTABLE (a `data`
   folder next to the game). That folder holds your settings, saves, replays and online identity. You can
   move it later from SECOND HUNT SETTINGS > APP > FILES > DATA FOLDER.
4. Pick your ROM file or drop it on the window.

**Firewall.** For LAN and online matches, Windows Firewall has to let Second Hunt through. Windows usually asks the
first time you host or join, but the prompt can hide behind a full-screen window, and on a network set to Public
nothing gets through until it's allowed. If other devices can't see your match, or joining says no answer, go to
Windows Security > Firewall & network protection > Allow an app through firewall, add `SecondHunt.exe` and tick both
Private and Public.

## Linux

You'll need a 64-bit x86 PC (not ARM) with a graphics driver that has OpenGL 3.3 or newer, and a keyboard and mouse or a
controller. Your system needs glibc 2.34 or newer: Ubuntu 22.04, Linux Mint 21, Debian 12, Fedora 35, or anything newer.

1. Download the `.AppImage` from [Releases](https://github.com/BountyHunterKanden/SecondHunt/releases) and put it
   anywhere you like. It's the whole game in one file, with nothing to install.
2. Allow it to run: right-click it > Properties > Permissions > Allow executing file as program (the words differ
   between desktops). In a terminal, `chmod +x SecondHunt-*.AppImage` does the same.
3. Double-click it, then pick your ROM file or drop it on the window.

The file picker and message boxes use `zenity` or `kdialog`. Most desktops have one. If nothing opens when you pick a
file, install `zenity`. The game needs OpenSSL (1.1, 3 or 4), and sound needs PulseAudio or PipeWire. Nearly every
desktop has them.

Your settings, saves, replays and online identity are in `~/.local/share/Second Hunt`. To remove the game, delete the
AppImage and that folder.

**It doesn't start?** Run it from a terminal to see why. If it says it can't mount, add `--appimage-extract-and-run` to
the end. If you use a firewall, allow Second Hunt through it for LAN matches.

<a name="sync-or-move-your-saves"></a>

## Sync or move your saves and profile

This is also how you move from Windows to Linux, or to a new phone.

**Cloud save** keeps an encrypted copy of your Hunter License, settings and campaign files on the online server and syncs
it between your devices as you play. Your **backup code** is what makes another device the same hunter, so you need both.
It works between Android, Windows and Linux on Beta 7 or newer. Cloud save is off until you turn it on.

**On the device that has your saves:**
1. Go to OPTIONS > SECOND HUNT SETTINGS > APP > FILES and turn CLOUD SAVE on. Wait until its hint says "synced just now".
2. Go to the ONLINE tab, press SHOW on BACKUP CODE and write the code down. Keep it secret: anyone who has it can play
   as you.

**On the other device:**
1. Install Second Hunt and pick your ROM. Leave CLOUD SAVE off for now.
2. Go to OPTIONS > SECOND HUNT SETTINGS > ONLINE > RESTORE FROM A BACKUP CODE and type the code.
3. Say YES to becoming that hunter. This replaces the online profile on this device, so write down its own backup code
   first if you want to keep it.
4. Say YES to bringing the cloud save here. If both devices have a campaign file in the same slot, the game asks which
   one to use.

Leave CLOUD SAVE on for both and they stay in sync. **Only moving?** Turn it off on the old device afterwards and say NO
to deleting the copy on the server.

- **Keep your backup code somewhere safe** even if you only play on one device. If you lose the device and don't have the
  code, nobody can bring your hunter or your cloud save back.
- **Without cloud save:** EXPORT PROFILE (same FILES page) saves your license, settings and campaign files as one file in
  your downloads. Copy it to the other device, restore your backup code there first, then use IMPORT PROFILE. Without the
  code, your license stays behind.
- **Picked the wrong file?** REPLACED FILES on the same page brings back a campaign file that was replaced or deleted.
- **What doesn't come over:** games you imported from discs (import them again), replays, song choices, and screen and
  touch settings.
- **Didn't get the question about the cloud save?** Turn CLOUD SAVE on in APP > FILES after restoring the code, and say YES
  when it asks to sync.
- **The code won't show?** If a STREAMING switch hides your friend code, it hides the backup code too. Turn that off first.
- **Delete the server's copy:** turn CLOUD SAVE off and say YES when it asks. That turns it off on your other devices too,
  and each keeps its own files.

## Updating

When a new version is out, the main menu asks if you want to update. You can also check any time from the main menu
with SECOND HUNT SETTINGS > APP > UPDATES > CHECK FOR UPDATES. Say yes and Second Hunt downloads the update, checks its
signature and installs it over the old one. Your saves and settings stay.

- **Android:** the first update asks you to let Second Hunt install apps, then Android asks you to confirm the update.
- **Windows:** the game restarts by itself when it's done.
- **Linux:** the game tells you when a new version is out and opens its download page. Download the new AppImage and
  delete the old one.

UPDATE ALERTS on the same page turns off the check at launch.

## Importing the Prime games

The new arenas, the new hunters, the HD suits and the Prime music all come from your own copies of the Prime
games. Nothing from them ships with Second Hunt. Go to OPTIONS > SECOND HUNT SETTINGS > IMPORT GAMES and pick a disc
image or game file:

- _Metroid Prime_ and _Metroid Prime 2: Echoes_ (GameCube): `.iso`, `.gcm`, `.rvz` or `.wia`
- _Metroid Prime 3: Corruption_, _Metroid Prime Trilogy_ and _Super Smash Bros. Brawl_ (Wii): `.rvz` or `.wia`, or `.iso` / `.wbfs` with your
  own key file
- _Metroid Prime 4: Beyond_ (Switch): `.xci` or `.nsp`, with your own `prod.keys`

Second Hunt reads what it needs from the disc and keeps only that. Any of the GameCube and Wii files can be inside a `.zip`. Which regions and
revisions work is listed under Which discs work on the [front page](../README.md#getting-started).
