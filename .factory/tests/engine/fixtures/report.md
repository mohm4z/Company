RESULT: the cancel endpoint refuses a shipped order with 409 and cancels the others.
SCOPE: src/Orders.Api/Cancel/CancelOrder.cs, tests/Orders.Api.Tests/Cancel/CancelOrderTests.cs
REUSE: OrderStateMachine (searched the endpoints and the state rules first).
CLEANUP: nothing left unused.
TESTS: 999 passed (the writer's own claim, replaced from the evidence)
MODELS: coder Sonnet; pr-reviewer Sonnet.
UNVERIFIED: none.
RISKS: a concurrent ship and cancel, decided by the version check.
