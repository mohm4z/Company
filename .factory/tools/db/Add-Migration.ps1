<#
  One schema change, one create migration and one create script per context (Project on Oracle alone, lane 2536). Run from the main tree, once
  per merge, after the entities in backend/Project.Data/Entities are edited and merged:

      .\tools\Add-Migration.ps1 -Context Project,Workflow,Identity   # every context in one run: one check, one recovery, one dictionary
      .\tools\Add-Migration.ps1 -Context Project                     # one context

  Two runs one after the other refuse on the second until the first run's output is committed, because the guard of step 0 finds the
  first run's scripts and dictionary unsaved; regenerating several without a commit between them is the one run of them all.

  There are three contexts: Project's own, and each module's - the workflow engine's seven tables in the schema KIT_WORKFLOW and
  Identity's fourteen in KIT_IDENTITY, each created and changed only by the module's own context. A run makes one context's
  migration afresh from its current model; nothing is added on top of an earlier migration, and nothing carries a past change - a schema change
  is the entity edit and this run.

  What it does, in order:
    0. refuses while git shows a change, tracked or untracked, under the paths it writes - each named context's Oracle folder,
       deploy/oracle/*.sql and docs/DATA-DICTIONARY.md - and prints the starting commit and the commands that undo a run (restore those paths from it, remove
       the untracked files) before the first deletion, so a run that fails or is stopped is undone from git
    Steps 1 to 4 run for each named context in turn; 5 and 6 run once at the end.
    1. deletes the context's migration files (.cs) under its Oracle folder:
       Migrations/Oracle for Project, Migrations/<Module>/Oracle for a module (Workflow, Identity)
    2. dotnet ef migrations add Initial for its Oracle context (OracleProjectDbContext, Oracle<Module>DbContext); the design-time factories in
       Project.Data need no database connection
    3. refuses unless exactly one migration results
    4. deletes every numbered deploy/oracle script the context's migrations produced - the scripts that write its own history table; never
       000_* (the schema user), never a module's owner script, never an operator's hand-written script
    5. writes the context's one create script with dotnet ef migrations script --idempotent, without a byte-order mark:
       deploy/oracle/001_project_schema.sql for Project, 048_workflow_schema.sql for Workflow, 050_identity_schema.sql for Identity. A module's
       owner script - the block that makes its schema's owner, one number before its create script (047_workflow_schema_owner.sql,
       049_identity_schema_owner.sql) - is written before it from Project.SchemaTool --oracle-owner <Module> when it is missing, and is never
       rewritten or deleted
    6. docs/DATA-DICTIONARY.md from the Arabic [Comment] descriptions (tools/Project.SchemaTool) - there is no separate description script:
       the schema scripts carry the descriptions as COMMENT ON (116.1)
    7. the schema tests (tests/Project.Tests, SchemaConventionTests and SchemaScriptDescriptionTests) - they fail while a table or column has no
       Arabic description, while the model has changes the migration lacks, or while a schema script lacks a description. While a module
       has no migration yet they wait, with a warning, for the run that makes it.

  Rules this enforces (see CLAUDE.md): every new column carries an Arabic [Comment]; the generated scripts and the dictionary are committed
  with the code change.

  No migration carries a column change whose only difference is the column's order. ProjectDbContext numbers every table's
  columns by where the property is written in the entity, so removing a property from the middle of an entity renumbers every
  later column, and EF used to write an AlterColumn for each of them whose only change was Relational:ColumnOrder. Column order
  only means something when a table is created. Step 2 therefore passes through backend/Project.Data/Infrastructure/ProjectDesignTimeServices.cs,
  which dotnet ef finds by itself in the startup project and which drops exactly those operations, Up and Down. A column whose order
  changes together with anything else (type, length, nullability, comment, default, any other annotation) keeps its AlterColumn, order
  included. The model snapshot is written from the model and keeps the new order, so a table created later still orders its columns by
  the entity.

  Needs the dotnet-ef tool:  dotnet tool install -g dotnet-ef --version 10.*
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory)][ValidateSet('Project', 'Workflow', 'Identity')][string[]]$Context,
  [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$data = Join-Path $root 'backend\Project.Data\Project.Data.csproj'
$tests = Join-Path $root 'tests\Project.Tests\Project.Tests.csproj'
$tool = Join-Path $root 'tools\Project.SchemaTool\Project.SchemaTool.csproj'
$oracleDir = Join-Path $root 'deploy\oracle'
. (Join-Path $PSScriptRoot 'Add-Migration.Functions.ps1')

function Invoke-Native([string]$Label, [scriptblock]$Command) {
  # Not $previous: a caller's script block is late-bound and resolves its variables in *this* scope, so a local named
  # $previous silently replaced the migration id a step passes in - the command ran as "migrations script Continue".
  $savedPreference = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
  try { & $Command } finally { $ErrorActionPreference = $savedPreference }
  if ($LASTEXITCODE -ne 0) { throw "$Label failed (exit code $LASTEXITCODE)" }
}

function Get-MigrationIds([string]$EfContext) {
  $json = & dotnet ef migrations list --project $data --startup-project $data --context $EfContext --no-connect --json --prefix-output 2>$null |
    Where-Object { $_ -like 'data:*' } | ForEach-Object { $_.Substring(5) }
  if ($LASTEXITCODE -ne 0) { throw "dotnet ef migrations list failed for $EfContext" }
  return @(($json -join "`n" | ConvertFrom-Json) | ForEach-Object { $_.id })
}

function Write-PlainUtf8([string]$Path, [string]$Text) {
  # No byte-order mark: SQL*Plus reading a script from stdin takes a BOM as a token (SP2-0734).
  [System.IO.File]::WriteAllText($Path, $Text, (New-Object System.Text.UTF8Encoding($false)))
}

function Remove-Bom([string]$Path) {
  # dotnet ef writes its scripts with a byte-order mark, and SQL*Plus running one with @ reads the mark as part of the first
  # word ("unknown command DECLARE", SP2-0042) and skips the whole first block. Measured on the container's SQL*Plus 23.
  #
  # TrimStart, because this function did not do what it says for its whole life: Windows PowerShell 5.1's
  # `Get-Content -Raw -Encoding UTF8` keeps the mark as U+FEFF inside the string it returns, so reading the file and
  # writing it straight back put the mark exactly where it was. Twelve committed scripts carried one, and SQL*Plus
  # rejected the first block of every one of them - the failure this function was written to prevent, happening
  # behind it. PowerShell 7 does strip it, which is why this never showed up in a review.
  Write-PlainUtf8 $Path ((Get-Content -Raw -Encoding UTF8 $Path).TrimStart([char]0xFEFF))
}

function Invoke-Dictionary {
  Write-Host '== data dictionary' -ForegroundColor Cyan
  Invoke-Native 'Project.SchemaTool' { dotnet run --project $tool -- $root }
}

function Invoke-SchemaTests {
  if ($SkipTests) { return }
  $waiting = @(Get-ModulesWithoutMigrations (Split-Path $data))
  if ($waiting.Count -gt 0) {
    Write-Warning "The schema tests wait for the first migration of $($waiting -join ', '): .\tools\Add-Migration.ps1 -Context $($waiting -join ',') makes it and runs them."
    return
  }
  Write-Host '== schema tests' -ForegroundColor Cyan
  Invoke-Native 'dotnet test' { dotnet test $tests --filter "FullyQualifiedName~SchemaConventionTests|FullyQualifiedName~SchemaScriptDescriptionTests" --nologo -v q }
}

$Context = @($Context | Select-Object -Unique)

Write-Host "== 0/6 the paths this run writes ($($Context -join ', '))" -ForegroundColor Cyan
$recovery = Assert-CleanOutputPaths $root $Context
Write-Host "   starting commit: $((& git -C $root rev-parse HEAD).Trim())"
Write-Host '   if this run fails or is stopped, undo it with:'
$recovery | ForEach-Object { Write-Host "     $_" }

foreach ($name in $Context) {
  $set = Get-MigrationContext $name
  $folder = Join-Path (Split-Path $data) $set.OracleFolder
  $script = Join-Path $oracleDir $set.Script

  Write-Host "== 1/6 the $name migration files under $($set.OracleFolder) go" -ForegroundColor Cyan
  if (Test-Path $folder) { Get-ChildItem $folder -Filter '*.cs' | Remove-Item -Force }

  Write-Host "== 2/6 Oracle migration Initial ($name)" -ForegroundColor Cyan
  Invoke-Native 'dotnet ef migrations add Initial (Oracle)' { dotnet ef migrations add Initial --project $data --startup-project $data --context $set.Oracle --output-dir $set.OracleFolder }
  $ids = @(Get-MigrationIds $set.Oracle)
  if ($ids.Count -ne 1) { throw "Expected one $name migration after the run, found $($ids.Count)." }

  Write-Host "== 3/6 the numbered scripts of the old $name migrations go" -ForegroundColor Cyan
  Get-ContextScripts $oracleDir $name | Remove-Item -Force

  if ($set.Owner -and -not (Test-Path (Join-Path $oracleDir $set.Owner))) {
    # A module's first run: before its create script, the block that makes the schema's owner, at the number before it.
    $ownerScript = Join-Path $oracleDir $set.Owner
    Invoke-Native "Project.SchemaTool --oracle-owner $name" { dotnet run --project $tool -- --oracle-owner $name $ownerScript }
    Write-Host "   $ownerScript  (list it in deploy/oracle/README.md)"
  }

  Write-Host "== 4/6 deploy/oracle/$($set.Script)" -ForegroundColor Cyan
  Invoke-Native 'dotnet ef migrations script (Oracle)' { dotnet ef migrations script --idempotent --project $data --startup-project $data --context $set.Oracle --output $script }
  Remove-Bom $script
  Write-Host "   $script  (list it in deploy/oracle/README.md)"
}

Write-Host '== 5/6' -ForegroundColor Cyan
Invoke-Dictionary
Write-Host '== 6/6' -ForegroundColor Cyan
Invoke-SchemaTests
Write-Host 'Done. Review the migration, then commit it with the entity change, the script and docs/DATA-DICTIONARY.md.' -ForegroundColor Green
