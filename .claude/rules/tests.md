---
paths:
  - "backend/**/tests/**"
  - "backend/Tests/**"
  - "**/*.test.ts"
  - "**/*.test.tsx"
---

# tests

Owner: the QA engineer. Rules: «Code quality standard», «A request happens more than once — concurrency, jobs, offline».
Applies to `backend/Services/Sales/tests/Sales.IntegrationTests/CachedCustomerReadStoreTests.cs`; not to `backend/Services/Sales/src/Sales.Application/Features/Customers/Commands/CreateCustomer/CreateCustomerCommandHandler.cs`.
Details: the area file of `.factory/rules-details/code/` that covers tests, when the project has one (index: its `README.md`).
