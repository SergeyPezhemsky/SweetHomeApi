# Proposal

## Why
A single free-text command cannot express a routine. People need to compose actions, test them, and see which steps actually ran.

## What Changes
- Add an editor, quick launch, duplication, deletion and owner-scoped history.
- Validate a complete routine before starting a cancellable background run. Retain the existing action array and execution route.

## Capabilities
### New Capabilities
- `home-scenarios` covers user-defined routines and supervised execution.

### Modified Capabilities
None.

## Impact
Angular home module, ASP.NET SmartHome endpoints, HA client, PostgreSQL and WebSocket notifications.
