# Spec Delta

## Purpose
Create, edit and supervise personal Home Assistant routines from the SweetHome dashboard.

## ADDED Requirements
### Requirement: Personal scenario library
Users SHALL manage only their own scenarios and pins.
#### Scenario: Another user's identifier
- **WHEN** a caller requests, edits, deletes, runs or stops a resource owned by another user
- **THEN** the API returns 404
#### Scenario: Existing actions
- **WHEN** a user opens a legacy action list
- **THEN** commands remain editable in their original order

### Requirement: Visual composition
Users SHALL select devices by room, choose supported controls, reorder steps, duplicate scenarios and launch pinned routines.
#### Scenario: Invalid branch
- **WHEN** any branch includes a forbidden target or invalid command
- **THEN** validation fails before any device command is sent

### Requirement: Supervised execution
The system SHALL execute ordered commands, delays, waits, conditions and parallel groups and retain run and step results.
#### Scenario: Timeout
- **WHEN** a wait times out
- **THEN** the run records the failed step and skips subsequent sequential commands
#### Scenario: Cancellation
- **WHEN** the owner stops an active delay
- **THEN** remaining commands do not run
#### Scenario: Draft test
- **WHEN** a user confirms a test
- **THEN** the draft executes without replacing the saved scenario
