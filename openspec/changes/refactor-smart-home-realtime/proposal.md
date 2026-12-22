# Proposal

## Why
Physical changes do not reach the dashboard. Command acknowledgments masquerade as state changes and device rules diverge across the catalog and execution paths.

## What Changes
- Share device definitions, validate commands and saved actions, and replace layouts atomically.
- Apply configurable per-user access to HA entities across reads, writes and streaming.
- Maintain an HA state subscription and send targeted updates to Angular. Keep HTTP endpoints and REST fallback.

## Capabilities
### New Capabilities
- `smart-home` covers device control, layout persistence and live state delivery.

### Modified Capabilities
None.

## Impact
Application, persistence, API, Angular home module, tests and client documentation. No database changes.
