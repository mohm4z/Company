---
name: schema-change
description: Add or change a table, column, index or entity in the project's database (backend/Project.Data, the ProjectDbContext, EF Core migrations, the deploy/oracle scripts, the data dictionary). Use this whenever the work touches an entity class under backend/Project.Data/Entities, adds a field the screens or API need to store, mentions a migration, a column comment or description, the Arabic data dictionary, the Oracle create migration, or `dotnet ef` — even if the request only says "add a field", "store this value", "save the X on the movement", or "add a new table".
---

# the project schema changes

The rules are «Database schema», «Reference data is seeded» and «Reuse is proved, and data access has one home» of the
repository's `CLAUDE.md`, and this file copies none of them: it is the order of work for a schema change — what to edit,
which tool to run and where, what to read afterwards.

## The procedure

1. **The entity** — in `backend/Project.Data/Entities/<area>/` (the areas are the folders there). Every new property gets its
   description on the line above it:
   ```csharp
   [Comment("رمز حالة الطلب من مجال الرموز ORDER_STATUS")]
   public string? OrderStatusCode { get; set; }
   ```
   A new entity class gets a `[Comment]` too, a `DbSet` in `backend/Project.Data/ProjectDbContext.cs`, its keys, indexes and
   relationships in `OnModelCreating`, and its repository in `backend/Project.Data/Repositories/` — the home of its queries.
   Inherit `AuditableEntity` unless the table is a log without identity semantics. Column names come from the property
   name (`ToSnake`); do not set them by hand.
2. **In a lane, stop there.** The coder changes the entity, the context and the repository, and the report says a
   migration is owed: the tool of step 3 runs in the main tree, after merge-to-my-local-branch («Database schema», rule 2).
3. **The tool, in the main tree** — in place of `dotnet ef` typed by hand:
   ```powershell
   .\tools\Add-Migration.ps1 -Context the project
   ```
   It needs the `dotnet-ef` tool (`.factory/tools/dev-pc/dev-pc.manifest.json`, checked by `factory doctor`) and no database. It regenerates the context's one create migration whole
   (`backend/Project.Data/Migrations/Oracle/`), its one create script (`deploy/oracle/001_project_schema.sql`), `docs/DATA-DICTIONARY.md`,
   and then it runs the schema tests. The descriptions are inside the script as `COMMENT ON`. It refuses while git shows an unsaved
   change under the paths it writes, and prints the commands that undo a run before it deletes anything.
   - `-Context Workflow` — for a change to one of the workflow engine's seven tables (schema `KIT_WORKFLOW`): its own migration, `Migrations/Workflow/Oracle`, and its script `deploy/oracle/048_workflow_schema.sql`.
   - `-Context Identity` — for a change to one of Identity's fourteen tables (schema `KIT_IDENTITY`): its own migration, `Migrations/Identity/Oracle`, and its script `deploy/oracle/050_identity_schema.sql`; its first run also writes the owner's script `049_identity_schema_owner.sql`.
4. **Nothing chains onto the create migration.** A default, a backfill or a data move is the seed's or a one-off data script, never a
   schema migration («Database schema», rule 4); a generated create file is never edited by hand.
5. **The Oracle script's row** in `deploy/oracle/README.md`, and `docs/DEPLOYMENT.md` when a DBA step changes.
6. **The rows the change needs** — a lookup, a setting, a permission, a first row — are written by `ProjectSeeder`
   (`backend/Project.Logic/Seeding/`) in the same change («Reference data is seeded»).
7. **The commit and the pull requests** are «Delivery»; the entity, the create migration with its snapshot, the create script and
   the dictionary are one change.

## Writing the description

Arabic, one line, for a DBA or an auditor who has never seen the code: what the value is, its unit or format, the code list
when the property is an enum (each member with its Arabic meaning), `بالتوقيت العالمي (UTC)` for a timestamp, the reference
domain of a coded value (`من مجال الرموز PLATE_COLOR`). Never a bare translation of the property name. Examples that pass
review:

- `رمز الفرع الذي سُجّل فيه الطلب`
- `حالة الإرسال: Pending بانتظار الإرسال، Sending قيد الإرسال، Sent أُرسل، Failed فشل وسيُعاد، Dead توقفت المحاولات`
- `وقت انتهاء دورة الحركة (فسح أو حجز أو إلغاء) بالتوقيت العالمي (UTC)`

The test refuses a description that is empty, English-only, missing on the class, or longer than
`SchemaDocumentation.MaxLength`.

## Provider-neutral code

What is specific to Oracle lives in `backend/Project.Data`: the store types in `ProjectDbContext.ApplyConventions`,
the reading of a database error in `DbErrors` (`IsUniqueViolation`). The rest is «Database schema», rule 3.

## Which engine

Oracle, alone (the lead, 2026-12-02: SQL Server is not used; the job store moves to Oracle in step 2): `Database:Oracle` holds the connection string («Built once,
configured per environment»); the settings file that holds it is never printed. Oracle runs in Docker on the PC that hosts it
(`.factory/docs/dev-cycle.md` §1); this PC runs the project's tests on SQLite.

## When the tests fail

- `Every_table_and_column_has_an_arabic_description` lists `TABLE.COLUMN` names: add the `[Comment]`, run the tool again.
- `Oracle_migrations_cover_the_model`: the model changed without the create migration being regenerated. Run the tool.
- `The_model_keeps_its_tables_and_columns`: a table or column was dropped or renamed; fix the entity or `ApplyConventions`, never the create file by hand.
- `SchemaScriptDescriptionTests`: a schema script lacks a description the model carries; run the tool again.

## Verify before calling it done

- The two schema test classes, by the filter the tool uses:
  `dotnet test tests/Project.Tests --filter "FullyQualifiedName~SchemaConventionTests|FullyQualifiedName~SchemaScriptDescriptionTests"`.
- `dotnet run --project tools/Project.SchemaTool -- --check` opens no database and prints
  "Every table and column carries an Arabic description."
- The create migration read; `docs/DATA-DICTIONARY.md` shows the new column with its description and its Oracle type.
- On `Local` the API refuses to start while a table or column has no description; every other environment logs it.
