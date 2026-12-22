# Design

## Context
One configured HA connection serves authenticated users with separate saved layouts. See proposal.md.

## Goals / Non-Goals
Keep HTTP routes stable and distinguish accepted commands from observed state. Automation scheduling, HA configuration editing and multi-home storage are outside this change.

## Decisions
- Use common domain handlers for presentation and command preparation. Validate complete action lists before dispatch. A transaction spans layout deletion and insertion.
- Restrict exact entity IDs per user with optional configuration. Keep existing shared access when restrictions are absent. Avoid inferring permissions from editable widgets.
- Subscribe before requesting states. Buffer interleaved updates, invalidate snapshots on disconnect and fall back to REST reads. Do not retry service calls.
- Use bounded per-socket queues to keep slow browsers off the HA read loop. Angular merges individual states and reloads the catalog on resynchronization.

## Risks / Trade-offs
- The cache is process-local. Each API replica owns a subscription. REST remains available during recovery.
- Previously saved actions can be invalid. Check again at execution and retain the original data.
- Upgrade the dashboard alongside the API. Disable realtime to revert to REST reads.
