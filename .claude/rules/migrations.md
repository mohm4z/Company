---
paths:
  - "**/Migrations/**"
---

# migrations

Owner: the SA. Rules: «Database schema», «Logic lives in the logic layer only — never in a database, never in the client».
Applies to `backend/Services/Sales/src/Sales.Infrastructure/Persistence/Migrations/20261207130906_InitialCustomers.cs`; not to `backend/Services/Sales/src/Sales.Domain/Customers/Customer.cs`.
Details: `.factory/rules-details/code/data-persistence.md` §5.
