# What the hld and lld skills borrow, and from where

Researched 2026-12-06 (`<root>/the project\Docs\Architecture\HLD-LLD-skills\01-research-2026-12-06.md`). Each
source is borrowed for its structure or its idea; no source's text is copied into a the project document.

| Source | Licence | Borrowed | Where in the skills |
|---|---|---|---|
| **arc42** (Starke, Hruschka — arc42.org) | CC BY-SA 4.0 — an adaptation of the template keeps the licence and the attribution; the content written into it does not | the twelve-section spine: goals, constraints, context, strategy, building blocks, runtime, deployment, cross-cutting, decisions, quality, risks, glossary | `hld/assets/hld-template.md` (attributed in its header) |
| **C4 model** (Simon Brown — c4model.com) | the notation is free to use | the levels (context, container, component, code); every element a name, a type and a description; every relation a verb and its technology; a title and a key on each diagram; in a modular monolith the modules are components of one container | hld §3 and the templates' diagrams; lld's component view |
| **Mermaid** | MIT | the diagram text, `flowchart` and `sequenceDiagram` and `stateDiagram-v2` by default — they render in Markdown previews that support Mermaid (Azure DevOps, VS Code with Mermaid support), not in every one; they are rendered on this PC by Mermaid CLI (`mmdc`, MIT, npm global, approved by the lead on 2026-12-06) through the PC's own Chrome or Edge, and a PC without it reports the render `UNVERIFIED`; the C4 diagram types only where they render | both templates |
| **ISO/IEC/IEEE 42010:2022** | paywalled — not read; the idea only | stakeholders → concerns → the view that answers each | hld template §1 |
| **MADR 4.0.0** (github.com/adr/madr) | MIT OR CC0-1.0 | context, options with their cost, decision, consequences, confirmation | `hld/assets/adr-template.md` |
| **IEEE 1016-2009** (software design descriptions) | paywalled — not read; the idea only | the LLD's viewpoints as a checklist: composition, dependency, information, interface, interaction, state, algorithm, resource | `lld/assets/lld-template.md` |
| **Design docs** (the common industry shape) | — | goals and **non-goals**; alternatives considered | both templates |
| **anthropics/skills `doc-coauthoring`** | none stated for the skill | the reader test: a fresh agent given only the document answers the reader's questions | step 4 of both skills |
| **wshobson/agents `c4-architecture`** | MIT | documenting existing code bottom-up: code → component → container → context | the *as-built* tense |
| **The EA Application Blueprint** (the organisation's own template) | the project's own | the board's shape | `hld/assets/ea-blueprint-outline.md` |

Not taken: PlantUML (a Java renderer this PC does not run), Structurizr (a server), any skill that starts a local server
or runs a shell script of its own.
