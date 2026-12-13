# Sunny · Cottage and yard

![Fixture layout rendered from both TMX maps with Sunny at the two scheduled positions](preview.png)

Left shows the cottage at spawn. Right shows the same character at the yard goal.
This static preview composites the original tiles and first sprite frame. It is not a game capture.
The furniture tiles are decorative collision tiles, with no interaction or inventory.

## Source-only scope

The candidate registers data for one standard NPC and two locations. The game owns spawning
and the spring fallback timetable. Departure at 08:00 targets the yard, departure at 16:00
targets home. Schedule selection, traversal and arrival remain unverified. Core's decision session
and YardTrace do not drive or observe this NPC. No model, P2, HTTP, installed files or game runs.

| From | Trigger | To | Landing | Goal |
|---|---|---|---|---|
| Home | (5,8) | Yard | (5,2) | (5,6) |
| Yard | (5,1) | Home | (5,7) | (5,3) |

Both 12-by-10 maps use 16-pixel source tiles. The Core fixture uses 64-pixel world tiles.
The gate pair is internal only. The yard perimeter is deliberately closed to the outside world.
No existing map or player spawn is edited. A world connection must be reviewed against an
actual map layout for two-way access, collisions, NPC paths and a safe return before deployment.

## Verification boundary

Run the game-free suite with `dotnet test mod/Sunny.Companion.Tests`.
It reads the shipped TMX and PNG headers and checks a synthetic route. It cannot exercise
SMAPI content loading, graphics, game collision or off-screen scheduling.

There is no manifest, automatic deployment, or packaging target. The separate Mod project needs
a future compile-only check against matching real assemblies via SunnyGameReferences (see csproj).
Never use placeholder types. Verify NPC data, map loading, asset collisions and save lifecycle
before considering an isolated run. SMAPI edits are separate events and cannot guarantee atomic
registration. The source does not enforce session admission or stop. Do not install this candidate.
The original P2 gates remain unchanged.
