# Lane spec: a defect

## Story
The customer cannot cancel.

## Acceptance
- AC-1 cancel works
- AC-2 refusal after shipping

## Scenarios
@AC-1
Scenario: cancel
  Given x
@AC-7
Scenario: ghost
  Given y
Scenario: untagged
  Given z

## Paths
- src/Orders.Data/Migrations/**

## Non-goals
[NEEDS CLARIFICATION: is a partial cancel in scope?]

## Reuse
nothing

## Tests
a test
