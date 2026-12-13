# Lane spec: item 101, the cancel endpoint

## Story
Read on 2026-12-10 from the Feature: as a customer I want to cancel an order before it ships, so that I am not charged.

## Acceptance
- AC-1 An order that has not shipped is cancelled and its state is Cancelled.
- AC-2 An order that has shipped is refused with 409 and stays as it was.

## Scenarios
@AC-1
Scenario: cancel before shipping
  Given an order in state Placed
  When the customer cancels it
  Then its state is Cancelled

@AC-2
Scenario: cancel after shipping is refused
  Given an order in state Shipped
  When the customer cancels it
  Then the answer is 409 and the state is Shipped

## Paths
- src/Orders.Api/Cancel/**
- tests/Orders.Api.Tests/Cancel/**

## Non-goals
none

## Reuse
Searched the endpoints and the order state rules for an existing transition: the state change uses the existing OrderStateMachine.

## Tests
CancelOrderTests: both scenarios, the refusal written first.

## Risks
A concurrent ship and cancel: the version check decides.
