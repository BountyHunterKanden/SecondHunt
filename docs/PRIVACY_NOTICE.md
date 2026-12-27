> Not legal advice. Written from what the server code actually keeps (`src/SecondHunt.Server/Store.cs`, `HubChat.cs`, `deploy/`). If
> the server changes what it keeps, update this file (and docs/ONLINE_RULES_IN_APP.md, the in-app page) in the same change.

# Second Hunt online play: privacy notice

Second Hunt is a free fan project run by one person (BountyHunterKanden). This notice covers **online play only**.
The campaign, bots and local multiplayer send nothing anywhere. Your game files stay on your device and are never
uploaded, unless you turn on CLOUD SAVE (below).

Contact for anything in this notice, including deleting your data: secondhuntgame@gmail.com.

## What we keep on the server

| What | Why | How long |
|---|---|---|
| Your **online profile key**: a random public key your device made. It isn't linked to your name, email or phone, and we never ask for those | It's how the server knows it's you | Until you delete your profile |
| Your **hunter name and tag** (e.g. KANDEN#4821) and your **friend code** | So others can find and add you | Until you delete your profile |
| Your **Hunter License** numbers (wins, kills, favourite hunter and so on, as the game counts them) | Others can view your license | Until you delete your profile |
| Your **rank and online totals** (rank points, wins, matches, time played, kills, and which hunters, modes, arenas and weapons you use) and your **record against each player** you've met (rounds, wins, when you last played) | Your rank, the Gaming Hub's boards and the head-to-head on a license | Until you delete your profile |
| **Which matches have counted for your rank**: an ID for each match or rank change, whether it counted, and why not if it didn't | So no match counts twice | About 400 days, or until you delete your profile |
| **How many LAN matches a day** you and another player played for rank | Only the first 5 a day count | A few days |
| A **LAN match result** that names a hunter who hasn't been online yet | It counts once they have | Until then, or about 60 days |
| **Replays you share** with friends, and a **recording of your own online match** when it didn't reach your device: the file, its title, mode, arena and date, and who it's for | Passing the replay on | Until it has been taken or deleted, or 7 days |
| Your **friends, rivals, requests, blocks** and **recent players** lists | The friends features | Until you delete your profile (or remove them) |
| Your **online match count** and any **chat limits** on your profile | A moderator's chat mute | Kept after a profile delete, so a new profile can't wipe a ban or limit |
| **Reports** you send or that are about you, including, for a chat report, **the last few typed lines** of the reported player and of that game | So the moderator can check the report | Handled reports: 30 days. Unhandled: 90 days. Then deleted |
| Only if you **upload a map to the map list** (the map maker's PUBLISH): the **map file and its texture pack**, its card (title, author, credits, licence lines as you published them), **which profile uploaded it**, when, and how many times it was downloaded. Everyone online can see the card with your hunter name and download the map | The map list | Until you take it off the list (MAP LIST > MINE > UNLIST) or delete your online profile. A map taken down after a report: its files are deleted, but its map id, file hashes and the uploading profile stay on the takedown list so it can't come back |
| **Bans**: the banned key, name, reason and end date, and a **scrambled ID of each device** the banned profile logged in from (a one-way hash of the device's own ID: Android's app ID or the computer's install ID) | Keeping a banned player out, also after they clear the app's data or reinstall it | Until the ban ends (or forever for a permanent ban) |
| Only if you turn on **CLOUD SAVE** (SETTINGS > APP > FILES; off by default): an **encrypted copy of your settings and saves** (your Hunter License, settings and campaign files, locked with a key only your device's online identity has: the server can't read it) | Syncing your profile between your devices | Until you delete your online profile, turn CLOUD SAVE off and choose to delete it, or stop playing for a year (no online login in 365 days) |
| **Nightly backups** of the above | Recovering from a server failure | The last 14 days |

## What we never keep

- **Voice.** Voice chat goes from player to player (through our relay or Cloudflare's) and is never recorded or stored.
- **Typed chat**, except inside a report. Chat lines sit in the server's memory for at most 3 hours so a report can
  include them; they are never written to disk unless someone reports them.
- **IP addresses.** The server needs your IP address to connect a match, but only holds it in memory while you're
  connected. It isn't written to any log or database.
- **Anything from your device** beyond the above: no contacts, no location, no advertising IDs, no analytics, no
  trackers, no ads. The game sends a scrambled device ID each time it logs in; the server holds it in memory while
  you're connected and only writes it down if your profile is banned (see Bans above).

## Who else handles it

- **Akamai (Linode)** hosts the server in the US (Chicago). Your profile data is stored there.
- **Cloudflare** relays some matches' traffic (its "TURN" service) when two players can't connect directly. It sees your
  IP address and the encrypted match traffic, not your profile. Cloudflare's privacy policy: https://www.cloudflare.com/privacypolicy/
- Nobody else. Nothing is sold or shared for advertising.

If you play from outside the US, your data is sent to and stored in the US.

## Your choices

- **Mute, block, report** any player from their name or their chat line.
- **Voice** is off for strangers by default; turn it on or off per player or for everyone.
- **Hide yourself** from name search (ONLINE PLAY > SETTINGS).
- **Delete your online profile:** ONLINE PLAY > SETTINGS > DELETE ONLINE PROFILE. That erases your name, license,
  rank, totals, friends and lists from the server at once (backups age out within 14 days). Your match count, any chat limit or ban,
  reports, a LAN result still waiting and replays you already shared stay for the times above.
- Ask for a copy of your data, or for anything above, at secondhuntgame@gmail.com.

## Children

Online play is for players 13 and older (`docs/LEGAL_AGE_NOTICE_13_PLUS.md`). If you believe a child under 13 has an
online profile, tell us at secondhuntgame@gmail.com and we'll delete it.

## Changes

We'll update this notice when what we keep changes, and show the new version in the game. Last changed: 2026-11-28 (the map list).
