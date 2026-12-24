# GatherBot (desktop app + Ashita bridge)

GatherBot is a Windows app that attaches to your running FFXI characters. It automates mining, logging, excavation, harvesting, fishing, chocobo digging and crafting, and it can run recorded routes that stop to gather at points along the way. It is meant for a LandSandBoat server you run yourself.

```
GatherBot.exe  (your desktop)  <-- 127.0.0.1:50777 -->  gbbridge addon  (inside each game, Ashita v4)
```

The app makes all the decisions. The small `gbbridge` addon reports what the character sees (position, status, nearby points, item counts, chat lines). It also carries out the app's requests: run toward a spot, trade a tool, start a synth, end the fishing mini-game, or type a command. You can attach several characters at once and run a different activity on each.

## Setup

1. **Get the app.** Download the latest `GatherBot-x.y.z.zip` from this repo's **Releases** page and unzip it anywhere. You need the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (the SDK includes it). You can also build it yourself with `build.bat`. See *Building it yourself* below.
2. **Install the bridge.** Copy the zip's `gbbridge` folder into `Ashita\addons\`.
3. **Run GatherBot.exe.** If Windows Firewall asks, you can deny outside access. The app only listens on your own PC (127.0.0.1).
4. **In each game:** `/addon load gbbridge`. Add it to `Ashita\scripts\default.txt` to load it automatically. The character appears in the app's list within a few seconds, and the bridge reconnects on its own if you restart the app.

If you used the old in-game `gatherbot` addon, unload it (`/addon unload gatherbot`) so that two things aren't steering the same character.

## Using it

Select a character on the left, choose a tab, and click Start. The Stop button, status line and log always show the selected character.

| Tab | What it does |
|---|---|
| **Gathering** | Finds the nearest Mining, Logging, Excavation or Harvesting Point, runs to it, and trades the tool (LSB gathers by trade). |
| **Routes** | Record a path, then run it on a loop. The bot leaves the route for any enabled point within the detect radius, works it, and comes back. |
| **Farming** | List monster names (e.g. `Forest Hare, Bumblebee`). The bot patrols a saved route, or stays where you start, and fights any of those monsters within the detection distance that nobody else has claimed. Options: weapon skill at a TP you choose, fight back against anything that attacks you, rest when HP is low, stop after N kills. Tick job abilities from a list of the ones your character has, to use in fights when their recast is ready. Dancers can keep a samba up and heal or cure debuffs with waltzes, and trusts can be called between fights. |
| **Fishing** | Equip a rod and bait and face the water. It casts, lands the fish when one bites, and recasts. |
| **Chocobo Dig** | While mounted with Gysahl Greens, it digs, rides 6+ yalms to a fresh spot, waits out the cooldown, and digs again. Fresh spots are either random points near where you started, or the next stretch of a saved route (tick "Ride a saved route between digs"). |
| **Crafting** | Enter a crystal and ingredients (`Bronze Ingot, Copper Ingot x2`). It repeats the synth every 15+ seconds. |
| **Options** | Safety stops, a time limit, random extra delay, and the port. |

### Recording a route

1. Type a name on the Routes tab and click **Record new route**.
2. Walk your path in game. A waypoint drops every 5 yalms. Click **Add waypoint here** at tight corners.
3. Click **Stop and save**.

Routes are stored as JSON in the `routes` folder next to the exe. In **Loop** mode, finish recording close to where you started, because the bot runs straight from the last waypoint back to the first. For dead-end paths, use **Turn around** mode.

**Zone lines and map changes.** Just keep walking while you record. When you go through a zone line or a level change (stairs, tunnels, any spot where the game loads the next map), the recorder notes where you went in and where you came out, then keeps recording. While running, the bot goes back to that spot and keeps running in the same direction until the map loads, then carries on. In Turn around mode it goes back through the same lines the other way.

- If a route ends on a different map than it starts, Loop mode can't run straight back, so the bot switches to Turn around for that route and says so in the log.
- After working a point, the bot rejoins the route on the same stretch of map, so it won't pick a waypoint on a floor above or below.
- Routes recorded before this version, which stop at the first map change, still load. Re-record them to get the part past the map change.

### Safety stops

- Zoning, death, or losing contact with the game.
- Inventory full.
- Running out of tools, greens, bait or materials.
- Your time limit.
- While you're engaged in combat, the bot pauses and resumes afterward. You can turn this off.
- If the app closes, every character stops running.

## Updates

GatherBot keeps itself up to date from this repo's GitHub Releases.

- **The app:** it checks when it starts and every 6 hours. When there's a new version, an **Install** button appears in the bottom bar. Click it, read what's new, and confirm. GatherBot downloads the update, restarts, and stops any running jobs while it restarts. Your `settings.json` and routes are kept.
- **The bridge:** the app carries its own copy of gbbridge. When an older bridge connects, the app replaces the file in that game's addon folder and runs `/addon reload gbbridge` for you. A character showing **[old bridge]** in the list means its update didn't go through, for example because Ashita is in a folder Windows won't let the app write to. Copy `gbbridge` from the release zip by hand in that case.
- **Options tab:** turn either kind of update off, pick a different repo (`owner/name`), or click **Check for updates now**.

### Publishing an update (for whoever maintains the repo)

1. Make the code changes.
2. Bump `version.txt` (for example `1.2.0` → `1.3.0`) and add a `## 1.3.0` section to `CHANGELOG.md`. That section becomes the "What's new" text in the app.
3. Push to `main`. The **Build and release** workflow builds the Windows app on GitHub, stamps the version into the exe and the bridge, and publishes the release. Every copy of GatherBot sees it within 6 hours, or right away on restart or *Check now*.

Pushes that don't change `version.txt` are only built (to catch errors), not released.

## Building it yourself

Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and run `build.bat`; the program lands in `publish\`. A local build shows "(local build)" as its version. It still checks for updates if you set the repo on the Options tab, but it won't push bridge updates.

## Changing the port

The default port is 50777. To change it, set **Port** on the Options tab (or in `settings.json`) and restart the app. Then run `/gbb port <same number>` in each game. Type `/gbb` to see the bridge's connection status.

## What's in this folder

| Path | |
|---|---|
| `src/GatherBot.Core` | Bot logic: sessions, jobs, routes, settings. No Windows-specific code. |
| `src/GatherBot.App` | The window (WinForms). |
| `ashita/gbbridge` | The in-game bridge addon. |
| `tests/` | Development tests: the real bridge in a simulated game, plus the updater against a fake release server. They're not needed to use the app. |
| `.github/workflows/release.yml` | Builds on every push; publishes a release when `version.txt` changes. |
| `version.txt`, `CHANGELOG.md` | The current version and the notes shown when updating. |

## Bridge protocol (for tinkering)

The app and bridge exchange one JSON object per line over TCP.

- **Bridge to app:** `hello`, `state` (10×/s: zone, status, position, free slots, watched item counts, watched entities), `text` (chat lines), `fish_bite`, `synth_result`, `synth_anim`, `err`, `bye`.
- **App to bridge:** `watch`, `run`, `stop_run`, `trade`, `synth`, `fish_end`, `cmd`, `echo`.

Packet layouts match current LandSandBoat (`src/map/packets/c2s/0x036`, `0x096`, `0x110`). If you run an older fork and an action does nothing, compare those first.
