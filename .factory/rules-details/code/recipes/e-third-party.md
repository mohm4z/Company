# Recipe E. Calling a third party

1. Never from the business service. Define (or reuse) an Integration **capability** and operation in
   `Integration.Contracts`; implement it in a connector (`Integration.Connectors.<Vendor>`).
2. In the business service: a port in `Application/Abstractions` (`I<Thing>Verifier`), its adapter in
   `Infrastructure/AntiCorruptionLayer/Integration/`, a no-op default, an options switch (`Required | Off`).
3. Sync when the user must wait; async (`EnqueueAsync` + result handler) otherwise; inbound handler for partner events.
4. Allow the caller in `Integration:Callers`; follow [docs/plans/INTEGRATION-PLAN.md](../../../../docs/plans/INTEGRATION-PLAN.md).
