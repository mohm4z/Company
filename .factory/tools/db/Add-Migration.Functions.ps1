# The functions tools/Add-Migration.ps1 shares with its tests: this file declares functions and a table, and
# runs nothing, so a test loads it alone, with none of the tool's parameters or commands.

# The contexts, one create migration and one create script each (Project on Oracle alone, lane 2536). Project's own, and each module's in its own
# schema: the workflow engine's (its seven tables, KIT_WORKFLOW, a work item) and Identity's (its fourteen tables, KIT_IDENTITY, a work item). Each
# has its Oracle context name, the folder of its migrations (relative to backend/Project.Data), the one script it writes in deploy/oracle, a
# module's owner script (the block that makes its schema's owner, one number before its create script, written once and never deleted), and the
# history table its script writes to, spelled as an Oracle script writes it. Every row but Project's is a module: the tool reads the modules from
# this table alone (Get-ModuleContextNames).
$script:MigrationContexts = [ordered]@{
  Project    = @{ Oracle = 'OracleProjectDbContext';    OracleFolder = 'Migrations/Oracle';          Script = '001_project_schema.sql';                                                 OracleHistoryTable = '"__EFMigrationsHistory"' }
  Workflow = @{ Oracle = 'OracleWorkflowDbContext'; OracleFolder = 'Migrations/Workflow/Oracle'; Script = '048_workflow_schema.sql'; Owner = '047_workflow_schema_owner.sql'; OracleHistoryTable = '"KIT_WORKFLOW"."__EFMigrationsHistory"' }
  Identity = @{ Oracle = 'OracleIdentityDbContext'; OracleFolder = 'Migrations/Identity/Oracle'; Script = '050_identity_schema.sql'; Owner = '049_identity_schema_owner.sql'; OracleHistoryTable = '"KIT_IDENTITY"."__EFMigrationsHistory"' }
}

function Get-ModuleContextNames {
  # Every context but Project's own, in the table's order.
  return @($script:MigrationContexts.Keys | Where-Object { $_ -ne 'Project' })
}

function Get-MigrationContext([string]$Name) {
  if (-not $script:MigrationContexts.Contains($Name)) { throw "Unknown context '$Name': use one of $($script:MigrationContexts.Keys -join ', ')." }
  return $script:MigrationContexts[$Name]
}

function Get-ModuleMigrationSources([string]$DataDirectory, [string]$Module) {
  # The migration classes a module's Oracle folder holds under backend/Project.Data: none until its create migration is first made.
  $dir = Join-Path $DataDirectory (Get-MigrationContext $Module).OracleFolder
  return @(if (Test-Path $dir) { Get-ChildItem $dir -Filter '*.cs' -Recurse })
}

function Get-ModulesWithoutMigrations([string]$DataDirectory) {
  # a work item: a module whose create migration is still to be made fails the schema tests until it exists, so a run that does not name it waits
  # for it, with a warning, and the tests run at the run that makes it.
  return @(Get-ModuleContextNames | Where-Object { @(Get-ModuleMigrationSources $DataDirectory $_).Count -eq 0 })
}

function Get-ContextScripts([string]$Directory, [string]$Context) {
  # The numbered Oracle scripts a context's migrations produced, found by what they write - an INSERT into the context's own history table -
  # never by their names: a Project script and a module's script can end in the same words. Never 000_* (the schema user), never a module's
  # owner script (it writes no history row) and never an operator's hand-written script (none writes one).
  $history = [regex]::Escape((Get-MigrationContext $Context).OracleHistoryTable)
  $pattern = "(?s)INSERT INTO $history\s*\("
  return @(Get-ChildItem $Directory -Filter '*.sql' | Where-Object {
      $_.Name -match '^\d{3}_' -and $_.Name -notmatch '^000_' -and $_.Name -notmatch '_owner\.sql$' -and (Get-Content -Raw -Encoding UTF8 $_.FullName) -match $pattern
    })
}

function Get-OutputPaths([string[]]$Context) {
  # What a run writes, as paths relative to the repository root with forward slashes: each named context's Oracle folder, the scripts
  # directly in deploy/oracle (a glob pathspec, whose * never crosses a /, so the folder's README and its legacy and sas folders are never
  # touched), each context's one script, a module's owner script, and the dictionary. A run of several contexts checks and undoes them together
  # (lane 2536, hunt r4).
  $sets = @($Context | ForEach-Object { Get-MigrationContext $_ })
  return [pscustomobject]@{
    Folders    = @($sets | ForEach-Object { "backend/Project.Data/$($_.OracleFolder)" })
    Scripts    = ':(glob)deploy/oracle/*.sql'
    Files      = @($sets | ForEach-Object { "deploy/oracle/$($_.Script)"; if ($_.Owner) { "deploy/oracle/$($_.Owner)" } })
    Dictionary = 'docs/DATA-DICTIONARY.md'
  }
}

function Get-DirtyOutputPaths([string]$Root, [string[]]$Context) {
  # The tracked changes and the untracked files under the paths a run writes (A2, A11): a run that fails or is stopped is undone from git,
  # so it starts only where git has nothing to lose.
  $paths = Get-OutputPaths $Context
  $lines = @(& git -C $Root status --porcelain --untracked-files=all -- @($paths.Folders) $paths.Scripts $paths.Dictionary)
  if ($LASTEXITCODE -ne 0) { throw "git status failed in $Root" }
  return @($lines | Where-Object { $_ })
}

function Get-RecoveryCommands([string]$Root, [string[]]$Context, [string]$Head) {
  # The commands that undo a run, printed before it acts so they stay usable after a forced stop: the tracked output paths restored from
  # the starting commit, then the untracked files of the contexts' folders and the exact paths of their scripts and the dictionary removed.
  $paths = Get-OutputPaths $Context
  return @(
    "git -C `"$Root`" restore --source $Head --staged --worktree -- $($paths.Folders -join ' ') '$($paths.Scripts)' $($paths.Dictionary)",
    "git -C `"$Root`" clean -f -- $($paths.Folders -join ' ') $($paths.Files -join ' ') $($paths.Dictionary)"
  )
}

function Assert-CleanOutputPaths([string]$Root, [string[]]$Context) {
  # Refuses before anything is deleted, naming each dirty path; on success returns the recovery commands, each starting from this commit.
  $dirty = Get-DirtyOutputPaths $Root $Context
  $head = (& git -C $Root rev-parse HEAD).Trim()
  if ($LASTEXITCODE -ne 0) { throw "git rev-parse failed in $Root" }
  if ($dirty.Count -gt 0) { throw "Nothing is deleted: the paths this run writes hold changes git has not saved ($($dirty.Count)). Commit or restore them first:`n  $($dirty -join "`n  ")" }
  return Get-RecoveryCommands $Root $Context $head
}
