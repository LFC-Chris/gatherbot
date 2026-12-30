# Changelog

## 1.8.0
- Farming on a route: **wait at the start between laps**. At the end of each lap the bot returns to the route's first waypoint and waits for a random time in a range you set before starting the next lap. In back-and-forth mode it waits only at the start end.
  - **Or until a monster appears:** list monsters (for example a notorious monster) that end the wait early. When one appears within 50 yalms, the bot goes after it, even beyond your detection distance. Listed monsters are hunted any time they show up.
  - If a fight pulls the bot away during the wait, it walks back to the start and carries on waiting.

## 1.7.0
- **Random delay range:** "Random extra delay" on the Options tab is now a from/to range (up to 60 s). A fresh random amount is added to every wait between actions: gathering attempts, digs, casts, synths and after kills.
- **Breaks:** optionally, every so often (a random number of minutes in a range you set) the bot stops for a random length of time, then carries on. It only breaks at a safe moment: never mid-trade, mid-cast, mid-synth, mid-fight or crossing a zone line. If something attacks you, the break ends early. Each break is written to the log.
- Fixed: chocobo digging ignored the random extra delay on the dig cooldown and dug as soon as the plain cooldown ran out.

## 1.6.3
- Farming no longer stops just because a chat line says someone's "inventory is full" (loot messages can be about other party members). It still stops when your own free slots drop below the "Stop when free slots below" setting on the Options tab.
- While resting, the bot now always fights back if something attacks it, even with "Fight back" off. Before, it kept sitting back down and then gave up.
- Ticking or unticking job abilities mid-fight can no longer make the job stop with an error.
- One unreadable message from the game no longer drops the connection; it's noted in the log instead. Error lines now say where the error came from.

## 1.6.2
- Fixed: farming on a route could stop with "Zoned or warped unexpectedly" after chasing a monster more than about 20 yalms from the route. The warp check compared your position after the fight with where you left the route. It now keeps your position up to date during fights too.

## 1.6.1
- Fixed: the Farming tab's job ability list also showed job traits (passive ones like Double Attack). It now only lists abilities you can actually use. The fix is in the gbbridge addon, which updates itself when it connects.

## 1.6.0
- Farming: a **job ability checklist**. It lists the abilities your character has right now (main and support job), with the exact names from the game, and refreshes when you change jobs. Tick the ones to use: during fights the bot uses them whenever their recast is ready and you have the TP. Self-buffs like Berserk go on you, and ones like Provoke go on the monster.
  - Sambas and waltzes stay in the Dancer section, which has smarter rules for them.
  - An ability the game keeps refusing (for example, one that needs a pet) is dropped for the rest of the run after 3 tries.
- The gbbridge addon can now send the character's job abilities and the 1-hour ability's recast (it updates itself when it connects).

## 1.5.1
- Fixed: on a route, trusts were never called. The bot cast while the character was still moving, so the cast got interrupted, and after 3 of those it gave up on the trust. It now stops, waits until the character is standing still, then casts. An interrupted cast is retried a few seconds later and doesn't count as the trust failing to come.

## 1.5.0
- Farming: **Dancer support** (Dancer as main or support job).
  - Keeps a samba up while fighting: Drain, Aspir or Haste Samba, at the highest tier your level allows, whenever the effect is off and you have the TP (before weapon skills).
  - Curing Waltz when HP drops below a set %, using the strongest waltz you can afford.
  - Healing Waltz to remove debuffs (poison, paralysis, slow, blind, bio and so on) once they've lasted a few seconds, so it doesn't waste TP on ones that wear off by themselves.
- Farming: **Trusts**. Lists trusts to call between fights. It calls any that are missing (after resting if HP is low), and re-calls any that drop. If one won't come after 3 tries, it's skipped. In areas where trusts aren't allowed, it stops trying.
- The gbbridge addon now reports your buffs, ability recasts, jobs and party members (it updates itself when it connects).

## 1.4.0
- New **Farming** tab: list monster names to hunt, and the bot patrols a saved route (or stays where you start) and fights any of them that come within the detection distance.
  - Leaves monsters claimed by someone else alone.
  - Engages the same way /attack does, keeps facing the target with the game's lock-on, and stays in melee range.
  - Optional weapon skill at the TP you choose, fight back against anything that attacks you, and rest (/heal) when HP gets low.
  - Crosses zone lines in the route, like gathering and digging.
- The gbbridge addon now reports monster HP, claim and who they're attacking, plus your HP/MP/TP (it updates itself when it connects).
- "Pause while engaged in combat" no longer pauses farming (it still pauses everything else).

## 1.3.0
- Chocobo digging can ride a saved route between digs instead of roaming randomly: tick "Ride a saved route between digs" on the Chocobo Dig tab and pick a route. It digs every 6+ yalms along the route, crosses any zone lines in it, and loops or goes back and forth like the Routes tab.
- Routes and route digging now share the same route-following code, so both behave the same way at zone lines and when stuck.

## 1.2.0
- GatherBot now updates itself: it checks this repo's releases at startup and every 6 hours, and an "Install" button appears in the bottom bar when there's a new version.
- The gbbridge addon updates itself too: when an older bridge connects, the app replaces it and reloads it in game.
- Options tab: turn either kind of update off, choose the repo, or check now.

## 1.1.0
- Routes can cross zone lines and map changes (stairs, tunnels, level changes). Re-record routes made before this version.
- Routes that end on a different map than they start run back and forth.
- Fixed: move commands sent just before a map loaded could send the character the wrong way afterwards.
- Fixed: starting right at the end of a route counted as a finished lap.

## 1.0.0
- First desktop app version: mining, logging, excavation, harvesting, fishing, chocobo digging, crafting and routes, with the gbbridge addon.
