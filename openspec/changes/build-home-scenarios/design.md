# Design
## Context
ActionsJson holds a flat array. The HA integration validates capability and grants and supplies live state.

## Goals / Non-Goals
Support reusable manual scenarios, including HA scenes/scripts. No scheduling or changes to HA configuration.

## Decisions
- Extend the array with discriminated steps. Missing kind is a device command. Validate both branches, bounded depth, size and timeouts against the user's live catalog.
- Store pins and run history in PostgreSQL. Run a frozen copy using a bounded single-instance worker, independently of HTTP disconnects. Report per-step outcomes, publish progress, support stopping waits and future commands.
- Use Angular CDK reorder and keyboard buttons, room-filtered catalog selectors and typed inputs. Test runs require confirmation and run real actions without saving a definition.

## Risks / Trade-offs
An accepted HA command cannot be rolled back. Mark unfinished runs interrupted on startup and never replay. The runner assumes the existing single API instance.
