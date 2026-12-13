<!--
The ea variant: the Enterprise Architecture Application Blueprint shape the lead's blueprints follow (each system's own
`Blueprint` folder under <root>/the project\Docs\). The baseline is the newest accepted blueprint OF THE SAME
SYSTEM — list the versions; when there is none, or it is unclear which is accepted, ask. Keep its headings, its tables'
columns and its styles; carry none of its content unchecked. The second column says what each section holds; the third,
which section of hld-template.md supplies it, so one fact is gathered once.
Build the Word file with the docx skill, then check the delivered .docx itself: headings against this outline, every
figure present and readable, no line left from the baseline.
-->
| Heading | What it holds | From the internal template |
|---|---|---|
| **1 Introduction** | | |
| 1.1 Purpose | why the document exists, its scope and version | §1 |
| 1.2 Roles and Responsibilities | who prepared, reviewed and approves | the cover table |
| **2 Application Architecture** | | |
| 2.1 Application Details | the name, owner, users, criticality, hosting model | §1, §10 |
| 2.2 Responsibilities | what the application does and does not do | §1 goals and non-goals |
| 2.3 Application Assessment | the quality goals and how each is met | §2 |
| 2.4 Logical Architecture | the building-block diagram and its table | §6 |
| 2.5 Application Modules and Functionality listing | one row per module: functions, owner, status | §6 |
| **3 Integration Architecture** | | |
| 3.1 Integration Architecture Diagram | the context diagram | §4 |
| 3.2 Integration Details | one row per outside system: direction, protocol, frequency, failure behaviour | §9 |
| **4 Technology Architecture** | | |
| 4.1 Technology List | every product and version, and the module that owns it | §5, §10 |
| 4.2 Deployment Structure | the environments and the Kubernetes layout | §10 |
| 4.3 License / 4.3.1 Software License | each product's licence and cost model | §10 (ask when a licence is not in the repository) |
| **5 Business Continuity** | for each failure: the degraded behaviour, who restores it (the project or which team), how recovery is seen, the approved objective or «not set» | §10.1, §9 failure behaviour |
| **6 Appendix** | | |
| 6.1 References | the documents and register rows cited | every Source column |
| 6.2 Security Requirements and Controls | the controls and where each is enforced | §11 |
| 6.3 Non-functional Requirements | the numbers and their status | §2, «The numbers» |
| 6.4 Assumptions and Open Items | | §13 |
| 6.5 Glossary | | §14 |
| 6.6 Review Comments and Resolution | each reviewer comment, the answer, the change | the change log |
