# 01B • Farm arch rehearsal

One hypothetical player-operated door on Farm leads to the existing global
Niabchan_SunnyYard. Sunny stays a single NPC with the same Home. Forest B
remains a separate fallback. No building, warp or map edits are installed.

The caller supplies one stable snapshot including all candidate owners,
a positive per-load generation, absolute door tile, a distinct farm path
anchor and known passable tiles. Exclude obstacles, occupied tiles, unrelated
triggers and unknown terrain. The synthetic test farm is a straight path.
A player can approach the tile below the door and return by the reverse path
in this symmetric model. Recompute after movement. Discard a stale plan.
Repeated planning creates no world objects.

| Leg | From | To | Excluded |
|---|---|---|---|
| Yard arrival to cottage | (6,7) | (5,1) | (6,8) |
| From cottage to farm exit | (5,2) | (6,8) | (5,1) |

The real Yard.tmx still has one warp. In the proposed layout the Farm
exit would have to precede the cottage warp if the engine lands one tile
above the first warp. The current order would imply (5,0), a blocked tile.
Verify this assumption on the pinned build, the one-tile bounce risk,
visibility of the new gate, outdoor interior support and location identity
before any integration. Do not share this layout with the Forest variant.

Run `dotnet test mod/Sunny.Companion.Tests --filter FarmArchTests`.
The plan is a distance summary. Equal summaries do not prove identical
paths or authorize transit. Real placement, save persistence, movement
locks, recovery for a stranded visitor and NPC travel on Farm remain open.
Keep #137 closed. No runtime, deployment, save access or model calls.
