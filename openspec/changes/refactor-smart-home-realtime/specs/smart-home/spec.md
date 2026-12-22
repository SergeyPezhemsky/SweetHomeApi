# Spec Delta

## Purpose
Keep authenticated smart home dashboards consistent with observed Home Assistant device states.

## ADDED Requirements

### Requirement: Entity permissions
The system SHALL enforce a configured user allowlist on catalog reads, state updates, layout writes and command targets.

#### Scenario: Restricted user
- **WHEN** a user without a grant submits a scenario targeting a restricted entity
- **THEN** the API refuses it before sending any command

### Requirement: Valid device commands
The system SHALL validate every action against the supported device capabilities before dispatch.

#### Scenario: Invalid second action
- **WHEN** the second action in a scenario has an invalid value
- **THEN** neither action runs

### Requirement: Atomic layout
The system SHALL preserve the previous layout if replacement fails.

#### Scenario: Insert failure
- **WHEN** saving new widgets fails after deleting old widgets
- **THEN** the previous rooms and widgets remain available

### Requirement: Observed state
The dashboard SHALL apply individual Home Assistant state changes separately from command acknowledgments.

#### Scenario: External switch
- **WHEN** a physical switch changes in Home Assistant
- **THEN** the matching widget updates without reloading the layout or unrelated lists

#### Scenario: Command accepted
- **WHEN** a command succeeds without a state change
- **THEN** only an acknowledgment is emitted for the command

### Requirement: Connection recovery
The system SHALL fall back to REST reads while disconnected and synchronize again after reconnect.

#### Scenario: HA restart
- **WHEN** the Home Assistant connection recovers
- **THEN** the dashboard receives a fresh catalog including changes made during the outage
