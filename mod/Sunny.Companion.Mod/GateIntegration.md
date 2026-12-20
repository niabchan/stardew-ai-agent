# 01B • Inert content adapter

This supersedes the missing content handlers in FarmArch.md. Entry still
returns before subscribing. TrialGate receives no approval or evidence.
ObserveArch deliberately returns null. There is no manifest or placement.

- Data/Buildings checks both pinned files and rejects an existing ID even
  with different case. Only the label and description come from JSON.
  The typed fields follow the reviewed fixture. Construction stays disabled.
- Buildings/Niabchan_SunnyArch loads the original image and checks dimensions.
- Maps/Niabchan_SunnyYard requires a visit at request and another matching
  observation at edit. Only the original cottage warp is eligible. The farm
  exit comes first. The source TMX is unchanged. Unknown evidence or failure
  in the new guarded callbacks latches stop. No game asset has been edited
  during the offline rehearsal.

## Open before any trial

Game-free tests cover validation, not the SMAPI bridge. A Windows compile
checks type compatibility only. Verify actual loading order, including
whether a farm owner can be known before the yard is requested. Do not
fabricate a scene to satisfy that dependency. A map edit can outlive its
snapshot. There is no movement lock, cache refresh, teardown, collision
probe, asset rollback or independent stop yet. Verify the final loaded map,
door order, one-tile bounce, local sheet resolution, and duplicate building
and instance prevention. Other content handlers still need lifecycle review.
No activation, save access, NPC travel on Farm or changes to legacy gates.
