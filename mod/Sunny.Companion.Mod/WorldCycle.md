# 01B • World lifecycle rehearsal

Supersedes the request-time warp edit in GateIntegration.md and the
detached-reader note in FarmReader.md. The owner's Windows #141 report
confirmed compile compatibility only at 75da74da790d2b9a5be06a1d46add6c2bf853c8d.

Entry still has no approval or evidence. No subscription can start.
No manifest, placement or map writes. The following is dormant source.

1. Load the original yard with its existing cottage warp. Never query
   the world inside a content request.
2. After SaveLoaded, sample once per second on the main thread. Require
   a single stable gate, loaded maps, the original warp and one Sunny.
   The farm snapshot covers the front tile and one step south only.
   The yard scan uses the existing 12 by 10 dimensions. Only the verified
   original door may count as a walkable warp.
3. Compare two consecutive observations including the gate ID, coordinates,
   load generation and copied floor sets. Compute a diagnostic warp string
   and discard it. No warp is applied. The one-second interval can miss
   changes between samples and cannot authorize movement.
4. Invalidate on building list changes, observed relocation, missing or
   blocked input. A new stable pair is needed. On title return or lost
   admission at sampling, clear state and unsubscribe. A second load is
   refused. This is not proof of callback removal or game cleanup.

Run dotnet test mod/Sunny.Companion.Tests --filter WorldCycleTests.
Tests exercise synthetic farm data with the shipped yard. Construction
remains disabled. No owner means no preview. Before any future trial,
verify actual event ordering, all deferred callbacks, gate placement,
full approach, direct recheck at use, bounce and occupied-visitor recovery.
