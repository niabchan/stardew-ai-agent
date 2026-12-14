# Prototype 01 • Visiting Sunny

**Offline rehearsal only. World access unresolved. Do not install or run.**

The owner reported a successful Windows compile of the #135 sources at
`b073f8aa2c1ed61780f53e958b6355e2280d1b17` against Stardew Valley 1.6.15.24356
and SMAPI 4.5.2, with zero warnings or errors. This supersedes the pending
compile note in the original README for that snapshot only. No content has
been loaded in-game as part of this review.

## Visitor route

Both exterior endpoints on the world map remain unset. In a future patch,
preserve the existing Warp entries and add a pair only after reviewing both maps.
Coordinates use zero-based tiles. The new yard endpoints are proposals only.

| Step | Trigger or start | Destination | Static steps before transition |
|---|---|---|---|
| Enter from a side path | World entrance TBD | Yard (8,6) | Unknown |
| Walk to cottage | Yard (8,6) | (5,1) → Home (5,7) | 8 |
| See Sunny before 08:00 | Home (5,7) | (5,4), adjacent to spawn (5,3) | 3 |
| Leave cottage | Home (5,4) | (5,8) → Yard (5,2) | 4 |
| Return to world | Yard (5,2) | (10,6) → world landing TBD | 9 |

Arrival and exit are two steps apart. A visitor can turn back immediately.
The east edge is still fenced. A future path needs a visible exit marker and
a check against accidental activation. The internal doors have just one
tile of separation from their landings. Check for immediate bounce in both
directions before treating the visit as working.

Run `python mod/tests/test_sunny_visit.py -v` from the repository root.
The test searches four-way paths over Back tiles with empty Buildings,
excluding unrelated triggers and the stationary NPC. It also exercises a
blocked doorway and the occupied yard. This model omits bounding boxes,
warp activation distance, moving actors, render order and engine routing.

The PNG review verified image integrity and decoded RGBA pixels with Pillow.
All 16 sprite cells (16×32) have visible pixels. The first and third cells
repeat in each row, giving 12 distinct frames. The single portrait (64×64)
and all 16 sheet tiles (16×16) are populated. Both TMX files reference the
local CottageTiles.png. Tests pin those reviewed bytes. Repeat the pixel
review before changing hashes. Animation, dialogue expressions and actual
[SMAPI sheet resolution](https://github.com/Pathoschild/SMAPI/blob/821167e5c511bf3a2d98f604e5e838561c469219/src/SMAPI/Framework/ContentManagers/ModContentManager.cs#L362-L466)
remain unobserved.

## Selecting a world endpoint

The following older source examples identify risks to check on the exact
installation. They do not establish a free tile in the target version.

- **BusStop first.** [warpFarmer](https://github.com/Dannode36/StardewValleyDecompiled/blob/5225ef409e42a6159a82cf81200bf6eb315c9961/Stardew%20Valley/StardewValley/Game1.cs#L9325-L9347)
  raises X below 10 to 10. [Arrival logic](https://github.com/Dannode36/StardewValleyDecompiled/blob/5225ef409e42a6159a82cf81200bf6eb315c9961/Stardew%20Valley/StardewValley.Locations/BusStop.cs#L180-L215)
  can start a bus sequence depending on context and coordinates. Look first
  for a reachable side route with return X ≥ 10 and Y > 16. Reject it if
  the map lacks suitable space. Avoid boarding, signs and through traffic.
- **Forest fallback.** Check [merchant and obstacle logic](https://github.com/Dannode36/StardewValleyDecompiled/blob/5225ef409e42a6159a82cf81200bf6eb315c9961/Stardew%20Valley/StardewValley.Locations/Forest.cs#L26-L73),
  events and seasonal changes. No automatic fallback at runtime.

Next offline evidence needed for each candidate is a local summary of the
exact map version and overrides, dimensions, both proposed points, walkable
neighbours, existing warps in both directions, action tiles, collision,
NPC routes and dynamic exclusions. Keep game assets local. Require a path
from ordinary public ground to the entrance and from a separate landing
back to public ground without crossing the trigger. Reject any unknown,
forced relocation, conflicting edit, dead end or changed map. Verify the
effective in-game map separately before exposing any connection.

## First appearance rehearsal • requirements still unimplemented

[ModEntry](ModEntry.cs) subscribes at Entry. The linked SMAPI source handles
[save loading stages](https://github.com/Pathoschild/SMAPI/blob/821167e5c511bf3a2d98f604e5e838561c469219/src/SMAPI/Framework/SCore.cs#L728-L750)
before [SaveLoaded](https://github.com/Pathoschild/SMAPI/blob/821167e5c511bf3a2d98f604e5e838561c469219/src/SMAPI/Framework/SCore.cs#L876-L891).
Checking only that final event cannot guard prior asset requests.

| Condition | Required outcome before any live trial |
|---|---|
| No exact-run approval, unmatched build, unknown or multiple saves, multiplayer or unexpected mods | Keep the candidate absent. Require an isolated profile with cloud sync off and only a disposable, backed-up Test_ save. Bind exact save ID and snapshot. A name prefix alone is insufficient. |
| Asset requested before admission, duplicate ID or partial edit | No early edits. If ordering cannot be established, block the trial. If partial content has loaded, terminate the session. |
| Stop, timeout, title return, second load or lost identity | Latch stop for the process, suppress future work including queued callbacks, and end the session. A proposed F11 handler cannot undo loaded content or halt game-owned schedules. Independently verify an exit path if input fails. |
| Unexpected save, crash or uncertain cleanup | Keep sync off. Verify process exit, remove only trial files and discard the disposable copy while closed. Verify backup integrity and isolation before reuse. |

A separately approved first observation should be limited to a spring morning
before 08:00. Record map ID, time, exactly one Niabchan_Sunny at Home (5,3),
visible sprite, player position and safe return. Report absence, duplication,
wrong position, missing texture and inability to return separately. If the
window closes, mark the observation inconclusive. Exit without saving.
A later schedule test must observe departure and arrival separately.
These observations would still say nothing about memory, choice or perspective.

No manifest, world patch, runtime authorization, native co-op, network or
model integration is included. Existing gates remain unchanged.
