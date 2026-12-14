# Visitor trial — closed by default

This revision supersedes the unconditional Entry subscription in #135.
There is no approval or observation source. Entry supplies null and returns
before subscribing. No normal or test save can activate this build. No manifest.
The previous compile result does not cover this revision.

TrialGate tests exercise a policy with synthetic facts only. Approval must
come from a separate trusted source bound to a single run. The host must
independently verify the exact folder, ID, save snapshot and build digests
plus isolation, backup, single-player state, mod inventory and cloud status.
The folder restriction is a proposed ASCII test naming convention. A prefix
is insufficient. Unknown evidence, any mismatch, stop or another load
permanently closes that gate instance. No re-arm within a session.

Still required before enabling anything:

- Establish evidence before content requests. Validate real save identity
  again at load. Reject changes between checks and use. Never synthesize
  true flags from a user config or rely only on SaveLoaded.
- Recheck at every deferred edit and load, wire stop and teardown, demonstrate
  independent exit and recovery, and follow [the visitor plan](WorldIntegration.md).
  Check alone cannot cancel a queued callback or roll back game-owned state.
- Review the actual map and overrides, verify both endpoints and repeat
  compile-only verification against pinned references. Separate approval
  is required for a specific isolated run. No activation is part of this PR.

Run the policy tests with `dotnet test mod/Sunny.Companion.Tests`.
