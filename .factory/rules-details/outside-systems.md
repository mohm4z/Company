# Outside systems — the full rules

## No simulation in the code
- Nothing in the code composes an answer an outside system should give: no stub, twin or null object. A simulation never fails: it answers with invented data that a person reads as real, which is why none is in the binary.
- A pretend answer comes from the internal mock server through the real adapter, so the adapter's code is tested as it runs in production.
- The mocked systems are declared in one setting. A server outside the environments that may simulate (Project values: Environments) with that setting non-empty refuses to start.
- Where the transport is not HTTP (a database, a queue, a file), the mock is a stand-in on that transport, owned by the test environment and outside the product's schema and migrations, so the same adapter and query run. A visible marker shows which systems are mocked.
- Where a system can be neither mocked nor served, the code refuses with an explicit failure; it never answers «accepted» for something nobody received.

## An integration and its mock move together
- A new or changed integration updates, in the same change: the mock's contract and one example per case, the case-aware test script, and a run against the mock reported in numbers.
- An adapter is written from the partner's actual contract or recorded exchange, kept beside the mock, never from memory. A test proves only that the mock's examples agree with the adapter; whether they still match the partner is checked against that contract. A contract change moves the port, the adapter, the settings it reads, the seed, the endpoint, the screen, the mock and the operations note together.
- An example taken from a real exchange gets synthetic values of the same shape (names, identifiers, document numbers, images) before it is saved, and tests assert the synthetic value. The real exchanges stay outside the repository.
- Every payload an outside system sends in is validated, authenticated, deduplicated and recorded with a reference to the raw event and its processing status.
- A database another party owns is an outside contract: the product never creates, alters or drops anything in it, never re-reads or repairs a record it has sent, and keeps what it must remember of the exchange in its own database.
- If the project keeps a catalogue of outside systems, a new outside system also gets its catalogue row, so the monitoring screen shows its calls, errors, average time and last failure. An adapter without its row is unfinished.
- Developer tooling (the work tracker's client, the pipeline) is not an outside system: no catalogue row and no mock case.
- Where no real answer exists, write a realistic example from the contract, say so in its description and the work item's note, and close the item on it. Never wait for the partner.

## Nothing needs the internet
Follow Project values: Network policy. The rule names the sends, not the sites.

**1 - Runtime.**
- An outside system is reached only at an address from a setting: the partner's internal endpoint on a server, the internal mock server where there is no partner and simulation is allowed.
- A default in code or a seed is never an address the policy forbids. What the client needs ships in its build; nothing the running system needs is fetched later.

**2 - What leaves the developer's PC is named, and nothing else leaves.** Any other channel needs the lead's word.
- **The pipeline's reviewers**: asked from the PC only, by the kit. Only what the pipeline's boundary allows leaves.
- **The gate's vulnerable-package check**: the project's dependency-audit command runs against public advisory databases, on the PC in the development environment only. It sends the package list and nothing else, needs no key, and never runs on a server or at runtime.
- **The source host, with the developer's own token**: the repository and the work tracker, called from the PC, never from a server.

**3 - Reading needs no exception, but a question is a send.**
- **Reading is free**: documentation, a vendor page, a standard, a search. It is never a decision.
- **What is typed is a send**, and part 2 applies. A question names the technology (an API, an attribute, a documented behaviour), never a project entity, table, column, endpoint, label, business rule, setting value, personal value or credential.
- **A documentation server**, if the repository's MCP configuration declares one, is read-only and asked from the PC; only the search text leaves. It is not pre-approved: each session is asked once and may decline, and a long unattended run declines it.
