# Changelog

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
