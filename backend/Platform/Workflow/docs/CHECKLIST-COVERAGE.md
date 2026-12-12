# Workflow checklist coverage

The design pack refers to a 152-row method checklist. The checked-in plan names 61 distinct row identifiers. This register records those references and keeps the existing decisions from section 10. A named scenario establishes the behavior described in its row. Full reconciliation requires the original checklist and its acceptance text.

The release evidence and outstanding deployment checks are in the [PR review](../../../../docs/reviews/pull-requests/PR-8-GENERIC-WORKFLOW-REVIEW.md). CI runs the provider tests against a disposable Oracle Free 23 schema and fails the Oracle job if a test skips.

| Method row | Source in design pack | Implementation evidence or scope decision |
| --- | --- | --- |
| AO-01 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L533) | History, retention and per-topic sequencing have regression coverage in the integrated solution. Confirm the complete original row. |
| AO-02 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1559) | `DistributionFlowTests` and `PeopleWorkFlowTests` exercise distribution, reassignment and delegation. |
| AO-04 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1715) | Deferred to a later release by the design pack. |
| AO-07 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1155) | History, retention and per-topic sequencing have regression coverage in the integrated solution. Confirm the complete original row. |
| AO-08 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1715) | Deferred to a later release by the design pack. |
| CD-02 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L309) | Domain validation and engine suites exercise the language and command rules. Check the full method acceptance text before assigning a final verdict. |
| CD-04 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L400) | Domain validation and engine suites exercise the language and command rules. Check the full method acceptance text before assigning a final verdict. |
| CI-05 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L657) | Kafka reloads the inbox and business services in a fresh scope on a recognized contention failure. The job and timer takeover tests exercise the provider locks. |
| DV-04 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L527) | Definition lifecycle tests cover publishing and retirement. `OracleRecoveryTests.Concurrent_imports_of_the_same_document_share_the_draft` exercises a unique-version race. |
| DV-05 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L871) | Definition lifecycle tests cover publishing and retirement. `OracleRecoveryTests.Concurrent_imports_of_the_same_document_share_the_draft` exercises a unique-version race. |
| DV-06 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1711) | Format validation and directory membership warnings. |
| DV-07 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L381) | Domain validation and engine suites exercise the language and command rules. Check the full method acceptance text before assigning a final verdict. |
| DV-08 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L871) | Definition lifecycle tests cover publishing and retirement. `OracleRecoveryTests.Concurrent_imports_of_the_same_document_share_the_draft` exercises a unique-version race. |
| DV-09 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L871) | Definition lifecycle tests cover publishing and retirement. `OracleRecoveryTests.Concurrent_imports_of_the_same_document_share_the_draft` exercises a unique-version race. |
| DV-11 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1715) | Deferred to a later release by the design pack. |
| DV-13 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1715) | Deferred to a later release by the design pack. |
| ER-01 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L808) | `OracleRecoveryTests.Repair_after_restart_replays_the_accepted_job_result_on_the_original_visit` and the broadcast test exercise failed repair, successful replay and persistence. |
| ER-03 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1713) | Compensation deferred. |
| EX-01 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L528) | `VersionMoveFlowTests` exercises version pinning and migration. |
| EX-02 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L528) | `OracleRecoveryTests.Concurrent_starts_return_one_case_and_expired_job_lease_is_fenced` checks competing starts, concealed replay for another caller and one outbox event. |
| EX-04 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L679) | Domain validation and engine suites exercise the language and command rules. Check the full method acceptance text before assigning a final verdict. |
| EX-13 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L692) | Domain validation and engine suites exercise the language and command rules. Check the full method acceptance text before assigning a final verdict. |
| EX-15 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L355) | Domain validation and engine suites exercise the language and command rules. Check the full method acceptance text before assigning a final verdict. |
| HT-08 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L692) | Domain validation and engine suites exercise the language and command rules. Check the full method acceptance text before assigning a final verdict. |
| HT-11 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1715) | Deferred to a later release by the design pack. |
| HT-12 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1715) | Deferred to a later release by the design pack. |
| HT-13 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1205) | `ReadRulesFlowTests` exercises read access for the caller and concealed duplicate starts. |
| IN-03 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1036) | `TimersAndMessagesFlowTests` exercises message idempotency. `OracleRecoveryTests.A_broadcast_fault_holds_the_receiver_and_delivers_each_sibling_copy_once` validates a fault across branches. |
| OP-02 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1114) | `VersionMoveFlowTests` exercises version pinning and migration. |
| OP-03 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1714) | Partial bulk operations. |
| PL-02 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L953) | Fork and call scenarios are in `ForkAndCallFlowTests`. The Oracle broadcast test covers two branches sharing a root. |
| PL-03 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L949) | Fork and call scenarios are in `ForkAndCallFlowTests`. The Oracle broadcast test covers two branches sharing a root. |
| PS-05 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1715) | Deferred to a later release by the design pack. |
| QD-03 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L541) | Verified last-slot contention and a single committed assignment in `OracleRecoveryTests.Two_claims_for_the_last_place_commit_one_assignment_and_absence_returns_it_once`. |
| QD-06 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L541) | Verified last-slot contention and a single committed assignment in `OracleRecoveryTests.Two_claims_for_the_last_place_commit_one_assignment_and_absence_returns_it_once`. |
| QD-07 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1152) | The same Oracle test covers the grace boundary, overlapping worker passes and a completion racing return. |
| QD-08 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1559) | `DistributionFlowTests` and `PeopleWorkFlowTests` exercise distribution, reassignment and delegation. |
| QD-10 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1151) | `DistributionFlowTests` and `PeopleWorkFlowTests` exercise distribution, reassignment and delegation. |
| QD-11 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1715) | Deferred to a later release by the design pack. |
| QD-14 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1715) | Deferred to a later release by the design pack. |
| SA-02 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L691) | Domain validation and engine suites exercise the language and command rules. Check the full method acceptance text before assigning a final verdict. |
| SP-02 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1701) | Platform contract and client package convention. |
| SP-04 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1702) | Platform event envelope and topic convention. |
| SP-05 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1703) | Platform body revision and idempotency convention. |
| SP-06 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1704) | History, retention and per-topic sequencing have regression coverage in the integrated solution. Confirm the complete original row. Per-topic ordering scope. |
| SP-07 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1007) | `OperationsFlowTests` exercises retries and incident resolution when attempts are exhausted. |
| SP-08 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1706) | Single platform issuer. |
| SP-09 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1707) | Trusted producers and registered clients. Deployment ACL verification remains open. |
| SP-10 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1700) | Approved single-organisation release scope. |
| SP-13 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1705) | Oracle is the supported provider. |
| SP-14 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1708) | Database and schema readiness in the platform form. |
| SP-16 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1709) | Gateway controls and the plan’s approved limits scope. |
| SP-19 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1710) | Partial conformance kit with the exclusions recorded in §10. Authenticated deployment run pending. |
| TM-03 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L905) | `TimersAndMessagesFlowTests` covers technical timer failure. The Oracle job and timer takeover test fences a stale worker. |
| TM-04 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L915) | `TimersAndMessagesFlowTests` covers technical timer failure. The Oracle job and timer takeover test fences a stale worker. |
| TM-05 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L919) | `TimersAndMessagesFlowTests` covers technical timer failure. The Oracle job and timer takeover test fences a stale worker. |
| TM-06 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L240) | Business-time calculations and duration validation are covered in domain tests. Confirm the exact checklist wording. |
| TM-10 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1712) | Case suspension pauses clocks. Step-level pause deferred. |
| TS-04 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L413) | `GoldenDefinitionTests` validates the three packaged documents and checks parser vocabulary against the published schema. CI also validates the files as JSON Schema instances. |
| TS-05 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L422) | The documents have validation coverage. An exhaustive transition walk for all three is still open. |
| TS-08 | [Design reference](../../../../docs/plans/WORKFLOW-PLAN.md#L1715) | Deferred to a later release by the design pack. |

The original checklist is still required to identify the other rows, confirm that these references match its current text and reconcile the 16 invariants with the 46 implementation status points.
