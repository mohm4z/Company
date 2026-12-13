# The factory's PC setup: one pass, run once per PC from the clone, safe to run again. It needs no Python.
#   powershell -ExecutionPolicy Bypass -File .factory\tools\dev-pc\setup.ps1          set up what is missing
#   powershell -ExecutionPolicy Bypass -File .factory\tools\dev-pc\setup.ps1 -Check   report only: changes nothing (but an
#                                                     old local blocked-words copy, item 8), asks nothing
# Claude runs it for the developer (the pc-setup skill), with no keyboard: each question is then printed as an «asked:» line
# and answered on the next run, -Install <key>[,<key>…] for a yes (the key the line names). Nothing else is asked: the person
# is the token's Azure identity, the PC is this computer's own name (FACTORY_PC overrides it), and the clone stays where it is.
# Lanes and sessions go beside the clone, <clone>-work; -WorkFolder <folder> (or FACTORY_PCS) is an override nobody is asked for.
# Each item is done by the script, or printed as the exact step for the developer and checked again on the next run.
# The list is dev-pc.manifest.json (tools, dotnetTools, npmGlobals, userSettings), the same file `factory doctor` reads; each of
# doctor's checks is named below («# doctor: <check>»), done here or doctor's alone. It never reads or prints the token.
[CmdletBinding()]
param([switch]$Check, [string[]]$Install = @(), [string]$WorkFolder)

$ErrorActionPreference = 'Continue'
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false } catch { }
$OutputEncoding = New-Object System.Text.UTF8Encoding $false

$DevPc = $PSScriptRoot
$Kit = Split-Path -Parent (Split-Path -Parent $DevPc)          # <clone>\.factory
$Root = Split-Path -Parent $Kit                                # the clone
$Manifest = Get-Content -Raw -Encoding UTF8 (Join-Path $DevPc 'dev-pc.manifest.json') | ConvertFrom-Json
$script:n = 0
$script:open = 0

function Show-Item([string]$Mark, [string]$Name, [string]$Text) {
    $script:n++
    if ($Mark -eq [string][char]0x2717) { $script:open++ }
    Write-Output ("{0,3}. {1} [{2}] {3}" -f $script:n, $Mark, $Name, $Text)
}
$Ok = [string][char]0x2713       # done
$No = [string][char]0x2717       # still to do: the line says how
$Skip = '-'                      # not checked in check mode

function Ask([string]$Question, [string]$Key) {
    if ($Check) { return $false }
    if ($Install -contains $Key) { return $true }
    if ([Console]::IsInputRedirected) {     # run by Claude: no one can answer here, so the question goes to the developer
        Write-Output ("     asked: {0} — for yes, run this script again with -Install {1}" -f $Question, $Key)
        return $false
    }
    $a = Read-Host "$Question [y/N]"
    return ($a -match '^(y|yes)$')
}

function Update-SessionPath {
    $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
}

function Test-Tool([string]$Cmd) {
    if (-not (Get-Command $Cmd -ErrorAction SilentlyContinue)) { return $false }
    if ($Cmd -eq 'python') {
        # The Windows Store alias is a python.exe that prints nothing and exits 9009: only an answer counts.
        & python -c "import sys" *> $null
        return ($LASTEXITCODE -eq 0)
    }
    return $true
}

# winget's first run asks to accept its source agreements: with nobody able to answer (a captured stream, a script) it waits
# for ever. Every install accepts them on the command line and runs without a prompt.
function Get-WingetArgs([string]$Id, [string]$Version) {
    $a = @('install', '--exact', '--id', $Id)
    if ($Version) { $a += @('--version', $Version) }
    return ($a + @('--accept-source-agreements', '--accept-package-agreements', '--disable-interactivity', '--silent'))
}

# Installs one package and leaves winget's exit code in $script:wingetCode (-1: no winget). It returns nothing: its caller
# never captures winget's stream, so the developer sees winget's own progress, and a question, if one ever came, would show.
function Install-Winget([string]$Id, [string]$Version, [string]$Name) {
    $script:wingetCode = -1
    if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
        Write-Host "     winget is missing: install «App Installer» from the Microsoft Store, then run this script again."
        return
    }
    $wingetArgs = Get-WingetArgs $Id $Version
    Write-Host (("     ... installing {0} ({1}): this can take a few minutes. A Windows permission window (UAC) may open " +
                 "behind other windows: press Yes.") -f $Name, $Id)
    Write-Host ("     winget " + ($wingetArgs -join ' '))
    & winget @wingetArgs | Out-Host
    $script:wingetCode = $LASTEXITCODE
    Update-SessionPath
}

# The ✗ line of a failed install: winget's exit code and the one command to run by hand.
function Get-WingetFailure([string]$Id, [string]$Name) {
    $command = "winget " + ((Get-WingetArgs $Id $null) -join ' ')
    if ($script:wingetCode -eq -1) { return "not installed: winget is missing (install «App Installer» from the Microsoft Store), then this script again" }
    if ($script:wingetCode -ne 0) {
        return ("not installed: winget exit {0} (0x{1:X8}); run «{2}» in PowerShell and read its message, then this script again" -f $script:wingetCode, $script:wingetCode, $command)
    }
    return "installed, but $Name is not on PATH yet: open a new PowerShell window and run this script again"
}

# factory.json names the solution (verify.build) and the client (client.root).
$config = $null
$configPath = Join-Path $Root 'factory.json'
if (Test-Path $configPath) { try { $config = Get-Content -Raw -Encoding UTF8 $configPath | ConvertFrom-Json } catch { } }
$solution = $null
if ($config -and $config.verify -and $config.verify.build) { $solution = @($config.verify.build | Where-Object { "$_" -match '\.slnx?$' })[0] }

# The folder dotnet runs in: the solution's. dotnet reads the global.json there or in a folder above it.
$SdkFolder = $Root
if ($solution) { $SdkFolder = Split-Path -Parent (Join-Path $Root $solution) }

function Get-PinnedSdk {
    $dir = $SdkFolder
    while ($dir -and $dir.StartsWith($Root)) {
        $f = Join-Path $dir 'global.json'
        if (Test-Path $f) { try { return (Get-Content -Raw $f | ConvertFrom-Json).sdk.version } catch { return $null } }
        $dir = Split-Path -Parent $dir
    }
    return $null
}

# The SDK dotnet itself picks in the solution's folder (global.json, its rollForward, later patches), or $null; then
# $script:SdkSaid is the first line dotnet wrote on stderr. dotnet's whole output is read before its exit code: a pipeline
# cut short (Select-Object -First 1) stops dotnet before it exits and leaves $LASTEXITCODE at -1, a present SDK reported
# missing whenever the PC is slow (item 33a).
function Get-ResolvedSdk {
    $script:SdkSaid = ''
    Push-Location $SdkFolder
    try {
        foreach ($wait in 0, 1, 2) {                    # a first run, or another dotnet busy, can fail: ask again
            if ($wait) { Start-Sleep -Seconds $wait }
            $all = @(& dotnet --version 2>&1); $code = $LASTEXITCODE
            $said = @($all | Where-Object { $_ -is [System.Management.Automation.ErrorRecord] } | ForEach-Object { "$_".Trim() } | Where-Object { $_ })
            $v = @($all | Where-Object { $_ -isnot [System.Management.Automation.ErrorRecord] } | ForEach-Object { "$_".Trim() } | Where-Object { $_ })
            if ($code -eq 0 -and $v.Count) { return $v[0] }
            if ($said.Count) { $script:SdkSaid = $said[0] }
        }
    } finally { Pop-Location }
    return $null
}

Write-Output ("The factory's PC setup for {0}{1}" -f $Root, $(if ($Check) { '  (check only: nothing is changed)' } else { '' }))
Write-Output ''

# ---- 1. Tools: dev-pc.manifest.json «tools», in its order. Required ones are installed; optional ones are asked.
# doctor: python
# doctor: git
# doctor: dotnet
# doctor: node
# doctor: pc tools
$pinned = Get-PinnedSdk
foreach ($t in $Manifest.tools) {
    $name = $t.cmd
    $have = Test-Tool $name
    $what = "{0} ({1})" -f $t.winget, $t.for
    $missing = "missing: winget install --exact --id {0}" -f $t.winget
    if ($have -and $name -eq 'dotnet') {
        $sdk = Get-ResolvedSdk
        if ($sdk) { $what = "SDK $sdk in $SdkFolder" + $(if ($pinned) { " (global.json pins $pinned)" } else { '' }) }
        else {
            $have = $false
            $missing = ".NET SDK {0} (or a later patch) missing: winget install --exact --id {1}" -f $(if ($pinned) { $pinned } else { '' }), $t.winget
            if ($script:SdkSaid) { $missing += " (dotnet --version said: $($script:SdkSaid))" }
        }
    }
    if ($have) { Show-Item $Ok $name "already here: $what"; continue }
    if ($Check) { Show-Item $No $name $missing; continue }
    $want = $t.required -or (Ask ("Install the optional {0}, for {1}?" -f $name, $t.for) $name)
    if (-not $want) { Show-Item $Ok $name "optional, not wanted on this PC"; continue }
    Install-Winget $t.winget $null $name
    $ready = ($script:wingetCode -eq 0) -and (Test-Tool $name)
    if ($ready -and $name -eq 'dotnet') { $ready = [bool](Get-ResolvedSdk) }
    if ($ready) { Show-Item $Ok $name "installed: $what" }
    else { Show-Item $No $name (Get-WingetFailure $t.winget $name) }
}

# ---- 2. Claude Code: the native installer, then the developer's own sign-in.
# doctor: claude
if (-not (Test-Tool 'claude') -and -not $Check) {
    Write-Host "     ... installing Claude Code with its native installer (https://claude.ai/install.ps1): this can take a few minutes"
    Invoke-RestMethod https://claude.ai/install.ps1 | Invoke-Expression
    Update-SessionPath
    $env:Path = "$env:USERPROFILE\.local\bin;$env:Path"
}
# The claude PATH finds first must answer --version; an old npm install often does not, and it can stand before the native one.
$native = Join-Path $env:USERPROFILE '.local\bin\claude.exe'
$npmFix = 'npm uninstall -g @anthropic-ai/claude-code'
if (-not (Test-Tool 'claude')) {
    Show-Item $No 'claude' "missing: run «irm https://claude.ai/install.ps1 | iex» in PowerShell, then this script again"
} else {
    $first = (Get-Command claude).Source
    & claude --version *> $null
    $answers = ($LASTEXITCODE -eq 0)
    $isNpm = ($first -match '\\npm\\')
    if (-not $answers -and $isNpm -and -not $Check -and (Ask "The npm install of Claude Code at $first is broken. Remove it ($npmFix) and use the native one?" 'claude-native')) {
        & npm uninstall -g @anthropic-ai/claude-code
        if (-not (Test-Path $native)) { Invoke-RestMethod https://claude.ai/install.ps1 | Invoke-Expression }
        Update-SessionPath
        $env:Path = "$env:USERPROFILE\.local\bin;$env:Path"
        $first = (Get-Command claude -ErrorAction SilentlyContinue).Source
        & claude --version *> $null
        $answers = ($LASTEXITCODE -eq 0)
        $isNpm = ($first -match '\\npm\\')
    }
    if (-not $answers -and $isNpm) {
        Show-Item $No 'claude' "broken npm install at ${first}: install the native one («irm https://claude.ai/install.ps1 | iex»), then remove the npm one («$npmFix»)"
    } elseif (-not $answers) {
        Show-Item $No 'claude' "the claude at $first does not answer «claude --version»: install the native one («irm https://claude.ai/install.ps1 | iex»)"
    } elseif ($isNpm -and (Test-Path $native)) {
        Show-Item $No 'claude' "the npm claude at $first stands before the native one on PATH: «$npmFix»"
    } else {
        $status = (& claude auth status 2>$null) -join "`n"
        if ($status -match '"loggedIn"\s*:\s*true') { Show-Item $Ok 'claude' "installed ($first) and signed in" }
        else { Show-Item $No 'claude' 'installed, not signed in: open a new terminal, run «claude» once and sign in in the browser' }
    }
}

# ---- 3. .NET tools and npm globals of the manifest.
$dotnetList = ''
if (Test-Tool 'dotnet') { $dotnetList = ((& dotnet tool list -g 2>$null) -join "`n").ToLower() }
foreach ($t in $Manifest.dotnetTools) {
    if ($dotnetList.Contains($t.id.ToLower())) { Show-Item $Ok $t.id "already here ($($t.for))"; continue }
    if ($Check -or -not (Test-Tool 'dotnet')) { Show-Item $No $t.id "missing: dotnet tool install -g $($t.id)"; continue }
    if (-not $t.required -and -not (Ask ("Install the optional {0}, for {1}?" -f $t.id, $t.for) $t.id)) {
        Show-Item $Ok $t.id 'optional, not wanted on this PC'; continue
    }
    Write-Host ("     ... installing {0}: this can take a minute" -f $t.id)
    & dotnet tool install -g $t.id | Out-Host
    if ($LASTEXITCODE -eq 0) { Show-Item $Ok $t.id 'installed' } else { Show-Item $No $t.id "not installed: dotnet tool install -g $($t.id)" }
}
$npmList = ''
if (Test-Tool 'npm') { $npmList = ((& npm ls -g --depth=0 2>$null) -join "`n").ToLower() }
foreach ($t in $Manifest.npmGlobals) {
    if ($t.reviewer) { continue }           # the reviewer is its own item, below: pinned, signed in and pinged
    if ($npmList.Contains($t.id.ToLower())) { Show-Item $Ok $t.id "already here ($($t.for))"; continue }
    if ($Check -or -not (Test-Tool 'npm')) { Show-Item $No $t.id "missing: npm install -g $($t.id)"; continue }
    if (-not $t.required -and -not (Ask ("Install the optional {0}, for {1}?" -f $t.id, $t.for) $t.id)) {
        Show-Item $Ok $t.id 'optional, not wanted on this PC'; continue
    }
    Write-Host ("     ... installing {0}: this can take a minute" -f $t.id)
    & npm install -g $t.id | Out-Host
    if ($LASTEXITCODE -eq 0) { Show-Item $Ok $t.id 'installed' } else { Show-Item $No $t.id "not installed: npm install -g $($t.id)" }
}

# ---- 3b. The second-family reviewer (item 32): the manifest's npmGlobals entry marked «reviewer», installed at the version
# the kit pins there, signed in once by the person (codex login: the browser opens; the script never reads, prints or holds
# the credential, Codex's own «login status» answers), then pinged the model-check skill's way with the model and effort of
# factory.json «reviewer» on the command line. A ✗ is an item left: the argue of every task needs it, so the PC is not ready.
# The same steps, in the same order, are tools/factory/review.py reviewer_state, which factory doctor and factory argue use.
# doctor: reviewer
function Get-ReviewerEntry($Manifest) {
    return @($Manifest.npmGlobals | Where-Object { $_.reviewer })[0]
}

# Where the reviewer stands: @{ step = install | signin | config | ping | ok; mark; text }. Never asks, never installs.
function Get-ReviewerState($Entry, $Reviewer) {
    $tick = [string][char]0x2713; $cross = [string][char]0x2717      # its own marks: it is also run on its own
    $cmd = $Entry.cmd; $pin = $Entry.version
    $install = "npm install -g {0}@{1}" -f $Entry.id, $pin
    if (-not (Get-Command $cmd -ErrorAction SilentlyContinue)) {
        return @{ step = 'install'; mark = $cross; text = "not installed: $install, then run this script again" }
    }
    $v = ((& $cmd --version 2>$null) -join ' ').Trim(); $code = $LASTEXITCODE
    if ($code -ne 0 -or -not $v) {
        return @{ step = 'install'; mark = $cross; text = "the $cmd on PATH does not answer «$cmd --version»: $install" }
    }
    if ($v -notmatch ('(?<![\d.])' + [regex]::Escape($pin) + '(?![\d.])')) {
        return @{ step = 'install'; mark = $cross; text = "$v here; the kit pins ${pin}: $install" }
    }
    & $cmd login status *> $null
    if ($LASTEXITCODE -ne 0) {
        return @{ step = 'signin'; mark = $cross; text = ("installed, not signed in: open a new terminal, run «codex login» and " +
                                                         "sign in in the browser with your own account, then run this script again") }
    }
    if (-not $Reviewer -or -not $Reviewer.model -or -not $Reviewer.effort) {
        return @{ step = 'config'; mark = $cross; text = ("Codex $pin, signed in; factory.json names no reviewer model and effort " +
                                                         "(«reviewer»): the lead's project setup writes them") }
    }
    $answer = Join-Path ([IO.Path]::GetTempPath()) ("factory-reviewer-ping-{0}.txt" -f [guid]::NewGuid().ToString('N'))
    $effort = 'model_reasoning_effort="{0}"' -f $Reviewer.effort
    'Reply with exactly: OK' | & $cmd exec -s read-only -m $Reviewer.model -c $effort --skip-git-repo-check -o $answer - *> $null
    $code = $LASTEXITCODE
    $got = ''
    if (Test-Path $answer) { $got = "$(Get-Content -Raw $answer)".Trim(); Remove-Item $answer -ErrorAction SilentlyContinue }
    $said = "{0} at effort {1}" -f $Reviewer.model, $Reviewer.effort
    if ($got -match '^OK\b') { return @{ step = 'ok'; mark = $tick; text = "Codex $pin, signed in; $said answered OK" } }
    return @{ step = 'ping'; mark = $cross; text = ("Codex $pin, signed in; $said did not answer OK (codex exit $code): run the " +
                                                  "model-check skill's ping by hand and read its message (a quota, or a model this account lacks)") }
}

# The state, again after each fix $Fix makes (install, then the person's sign-in), each fix tried once.
function Get-ReviewerResult($Entry, $Reviewer, [scriptblock]$Fix) {
    $state = Get-ReviewerState $Entry $Reviewer
    $tried = @()
    while ($state.step -ne 'ok' -and $tried -notcontains $state.step -and (& $Fix $state)) {
        $tried += $state.step
        $state = Get-ReviewerState $Entry $Reviewer
    }
    return $state
}

function Show-Reviewer($State) { Show-Item $State.mark 'reviewer' $State.text }

$reviewerEntry = Get-ReviewerEntry $Manifest
$reviewerConfig = $null
if ($config -and $config.reviewer) { $reviewerConfig = $config.reviewer }
$reviewerFix = {
    param($s)
    if ($Check) { return $false }
    if ($s.step -eq 'install') {
        if (-not (Test-Tool 'npm')) { return $false }
        Write-Host ("     ... installing the reviewer, {0}@{1}: this can take a minute" -f $reviewerEntry.id, $reviewerEntry.version)
        & npm install -g ("{0}@{1}" -f $reviewerEntry.id, $reviewerEntry.version) | Out-Host
        Update-SessionPath
        return $true
    }
    if ($s.step -eq 'signin' -and -not [Console]::IsInputRedirected) {
        Write-Host '     Sign in to Codex, the second-family reviewer: your browser opens; sign in there with your own account.'
        & $reviewerEntry.cmd login | Out-Host
        return $true
    }
    return $false
}
Show-Reviewer (Get-ReviewerResult $reviewerEntry $reviewerConfig $reviewerFix)

# ---- 4. Git: long paths and the credential manager.
# doctor: git config
if (Test-Tool 'git') {
    if ((& git config --global --get core.longpaths) -ne 'true') {
        if ($Check) { Show-Item $No 'git long paths' 'off: git config --global core.longpaths true' }
        else { & git config --global core.longpaths true; Show-Item $Ok 'git long paths' 'turned on (core.longpaths true)' }
    } else { Show-Item $Ok 'git long paths' 'on' }
    $helper = & git config --get credential.helper
    if ($helper) { Show-Item $Ok 'git credential.helper' $helper }
    elseif ($Check) { Show-Item $No 'git credential.helper' 'none: git config --global credential.helper manager' }
    else { & git config --global credential.helper manager; Show-Item $Ok 'git credential.helper' 'set to manager (Git Credential Manager)' }
} else { Show-Item $No 'git config' 'Git is missing (item above)' }

# ---- 5. The work folder: lanes and sessions go beside the clone, wherever it is (tools/factory/identity.py derives the same).
# FACTORY_PCS, or -WorkFolder which sets it, is an override; nothing asks for it and no folder layout is required.
function Get-WorkFolder([string]$Root, [string]$Pcs) {
    if ($Pcs) { return $Pcs.TrimEnd('\') }
    return ($Root.TrimEnd('\') + '-work')
}

# This PC's name: FACTORY_PC (an override), else the computer's own name. Never asked.
function Get-ThisPc {
    if ($env:FACTORY_PC -and $env:FACTORY_PC.Trim()) { return $env:FACTORY_PC.Trim() }
    if ($env:COMPUTERNAME) { return $env:COMPUTERNAME }
    return [System.Net.Dns]::GetHostName().Split('.')[0]
}

# The «pc name» line: this PC and the person the token names, or how to get the person.
function Get-PcLine([string]$Pc, [string]$You) {
    if ($You) { return "this PC: $Pc; you: $You" }
    return ("this PC: $Pc; you: not known yet: your name comes from your Azure token, so finish the «token file» item, " +
            "then run this script again")
}

# doctor: work folder
$pcs = $env:FACTORY_PCS
if (-not $pcs) { $pcs = [Environment]::GetEnvironmentVariable('FACTORY_PCS', 'User') }
if ($WorkFolder -and -not $Check) {
    New-Item -ItemType Directory -Force -Path $WorkFolder | Out-Null
    [Environment]::SetEnvironmentVariable('FACTORY_PCS', $WorkFolder.TrimEnd('\'), 'User')
    $env:FACTORY_PCS = $WorkFolder.TrimEnd('\')
    $pcs = $env:FACTORY_PCS
}
$work = Get-WorkFolder $Root $pcs
if ($pcs -and -not (Test-Path $work)) { Show-Item $No 'work folder' "FACTORY_PCS names a missing folder: $work (create it, or remove FACTORY_PCS so lanes go beside the clone)" }
elseif ($pcs) { Show-Item $Ok 'work folder' "$work (FACTORY_PCS): lanes and sessions go there" }
else { Show-Item $Ok 'work folder' "$work, beside the clone: lanes and sessions go there (made on first use)" }

# ---- 6. The factory command on PATH (the user's own PATH, read and written whole: never cut at 1024 characters).
$bin = Join-Path $Kit 'tools\bin'
$userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
$parts = @($userPath -split ';' | Where-Object { $_ })
if ($parts -contains $bin) { Show-Item $Ok 'PATH' "has $bin" }
elseif ($Check) { Show-Item $No 'PATH' "lacks $bin" }
else {
    [Environment]::SetEnvironmentVariable('Path', (($parts + $bin) -join ';'), 'User')
    Show-Item $Ok 'PATH' "added $bin (a new terminal sees it)"
}

# ---- 7. The token file: made from a template and opened in Notepad; the developer types the token. Never read here.
# The scopes to tick are the one list, dev-pc.manifest.json «tokenScopes» (item 30): shown when the token is made, then each
# probed live through the factory's own command (factory scopes, which reads the token from its file and never prints it).
function Get-ScopeNames($Manifest, [string]$Role) {
    return @($Manifest.tokenScopes.$Role | ForEach-Object { $_.scope })
}

# One line per scope: «<scope> — <what it is for>».
function Get-ScopeLines($Manifest, [string]$Role) {
    return @($Manifest.tokenScopes.$Role | ForEach-Object { "{0} — {1}" -f $_.scope, $_.for })
}

# The new token file: how to make the token, each scope to tick, then the three keys; the token is typed by the person.
function Get-TokenTemplate([string]$Org, [string]$Project, $Manifest) {
    $lines = @('# The factory''s token file. Never commit it, never paste the token anywhere else.',
               '# Make the token in Azure DevOps: User settings -> Personal access tokens -> New Token, for this organisation,',
               '# Scopes: Custom defined (Show all scopes), and tick each of these:')
    $lines += @(Get-ScopeLines $Manifest 'developer' | ForEach-Object { "#   $_" })
    $lines += ('# The lead ticks instead: ' + ((Get-ScopeNames $Manifest 'lead') -join '; '))
    $lines += @('# Paste it after AZDO_PAT= below, save, close Notepad.', "AZDO_ORG=$Org", "AZDO_PROJECT=$Project", 'AZDO_PAT=')
    return $lines
}

# factory scopes --json, with the token file's path in FACTORY_ENV (never the token): the probe's answer, or $null.
function Get-ScopeProbe([string]$Kit, [string]$EnvFile) {
    $keep = $env:PYTHONPATH; $keepEnv = $env:FACTORY_ENV
    try {
        $env:PYTHONPATH = Join-Path $Kit 'tools'; $env:FACTORY_ENV = $EnvFile
        $text = (& python -B -m factory scopes --json 2>$null) -join "`n"
        if (-not $text) { return $null }
        return ($text | ConvertFrom-Json)
    } catch { return $null } finally { $env:PYTHONPATH = $keep; $env:FACTORY_ENV = $keepEnv }
}

# The probe, again after each fix while $Again says so: the token is never asked for again (it does not change in Azure).
function Get-ScopeResult([string]$Kit, [string]$EnvFile, [scriptblock]$Again) {
    $probe = Get-ScopeProbe $Kit $EnvFile
    while ($probe -and -not $probe.done -and (& $Again $probe)) { $probe = Get-ScopeProbe $Kit $EnvFile }
    return $probe
}

# One numbered line for the token, then one per scope; a ✗ is an item left, so setup does not say it is done.
function Show-ScopeProbe($Probe) {
    if (-not $Probe) { Show-Item ([string][char]0x2717) 'token scopes' 'not probed: run «factory scopes» in a new terminal and read its message'; return }
    Show-Item $Probe.token.mark 'token' $Probe.token.text
    foreach ($r in @($Probe.rows)) { Show-Item $r.mark $r.scope $r.text }
}

# doctor: token file
# The same lookup as factory doctor and the Azure client (tools/factory/envfile.py): FACTORY_ENV, else .secrets\pilot.env in
# one of the six folders above .factory\tools\factory. A new file goes to <home>\.factory\factory.env, and FACTORY_ENV names it.
$envFile = $env:FACTORY_ENV
if (-not $envFile) { $envFile = [Environment]::GetEnvironmentVariable('FACTORY_ENV', 'User') }
$foundBy = 'FACTORY_ENV'
if (-not $envFile) {
    $dir = Join-Path $Kit 'tools\factory'
    for ($i = 0; $i -lt 6 -and $dir; $i++) {
        $dir = Split-Path -Parent $dir
        if ($dir -and (Test-Path (Join-Path $dir '.secrets\pilot.env'))) { $envFile = Join-Path $dir '.secrets\pilot.env'; $foundBy = 'search'; break }
    }
}
if (-not $envFile -and $Check) {
    Show-Item $No 'token file' ("FACTORY_ENV is not set and no .secrets\pilot.env is found above the kit: the script makes <home>\.factory\factory.env (AZDO_ORG, AZDO_PROJECT, AZDO_PAT; scopes: " + ((Get-ScopeNames $Manifest 'developer') -join '; ') + ")")
}
if (-not $envFile) { $envFile = Join-Path $env:USERPROFILE '.factory\factory.env'; $foundBy = 'new' }
if (-not (Test-Path $envFile) -and -not $Check) {
    $org = '<org>'; $project = '<project>'
    $url = & git -C $Root remote get-url origin 2>$null
    if ($url -match 'dev\.azure\.com/([^/]+)/([^/]+)/_git/') { $org = $Matches[1]; $project = [Uri]::UnescapeDataString($Matches[2]) }
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $envFile) | Out-Null
    [IO.File]::WriteAllLines($envFile, (Get-TokenTemplate $org $project $Manifest), (New-Object System.Text.UTF8Encoding $false))
    Write-Output '     Make your token in Azure DevOps: User settings -> Personal access tokens -> New Token, this organisation,'
    Write-Output '     Scopes: Custom defined (Show all scopes), and tick each of these:'
    foreach ($line in (Get-ScopeLines $Manifest 'developer')) { Write-Output "       $line" }
    Write-Output "     Notepad opens $envFile : paste your token after AZDO_PAT=, save and close it."
    Start-Process notepad -ArgumentList "`"$envFile`"" -Wait
}
if (-not $Check -and [Environment]::GetEnvironmentVariable('FACTORY_ENV', 'User') -ne $envFile -and (Test-Path $envFile)) {
    [Environment]::SetEnvironmentVariable('FACTORY_ENV', $envFile, 'User')
    $env:FACTORY_ENV = $envFile
    if ($foundBy -eq 'search') { $foundBy = 'FACTORY_ENV' }
}
if ($Check -and $foundBy -eq 'new') { }   # said above
elseif (-not (Test-Path $envFile)) { Show-Item $No 'token file' ("missing: $envFile with AZDO_ORG, AZDO_PROJECT, AZDO_PAT (scopes: " + ((Get-ScopeNames $Manifest 'developer') -join '; ') + ")") }
elseif ($foundBy -eq 'search') { Show-Item $Ok 'token file' "$envFile, found the way factory doctor finds it (FACTORY_ENV is not set: run this script without -Check to set it)" }
else { Show-Item $Ok 'token file' "$envFile (factory doctor checks its keys; the token is never shown)" }

# The token's scopes, probed right after the token is saved (and on every run, -Check too: the probe changes nothing). Run by
# hand, a ✗ waits here: the person fixes the token in Azure, presses Enter, and it is probed again without asking for it.
# doctor: token scopes
$again = {
    param($p)
    if ($Check -or [Console]::IsInputRedirected) { return $false }
    foreach ($r in @($p.token) + @($p.rows)) { if ($r.mark -eq $No) { Write-Host ("     {0} {1}" -f $No, $r.text) } }
    $a = Read-Host '     Fix each line above in Azure, then press Enter to check again (s: stop here)'
    return ($a -notmatch '^s')
}
if ((Test-Path $envFile) -and (Test-Tool 'python') -and (Test-Path (Join-Path $Kit 'tools\factory\__main__.py'))) {
    Show-ScopeProbe (Get-ScopeResult $Kit $envFile $again)
} elseif (Test-Path $envFile) { Show-Item $Skip 'token scopes' 'probed once Python answers (item above)' }

# This PC and its person: the person is read by the factory's own command (the token stays in its file, never read here),
# only when Python answers and the token file exists. Never ✗: no layout is checked.
$you = ''
if ((Test-Path $envFile) -and (Test-Tool 'python') -and (Test-Path (Join-Path $Kit 'tools\factory\__main__.py'))) {
    $keep = $env:PYTHONPATH; $keepEnv = $env:FACTORY_ENV
    try {
        $env:PYTHONPATH = Join-Path $Kit 'tools'; $env:FACTORY_ENV = $envFile
        $who = (& python -B -m factory whoami 2>$null) -join "`n"
        if ($LASTEXITCODE -eq 0 -and $who) { $you = "$(($who | ConvertFrom-Json).you)" }
    } catch { $you = '' } finally { $env:PYTHONPATH = $keep; $env:FACTORY_ENV = $keepEnv }
}
Show-Item $Ok 'pc name' (Get-PcLine (Get-ThisPc) $you)

# ---- 8. The prompt guard's blocked words: the project's list, filled by the lead in the project setup and committed, so this
# PC gets it with the clone and every pull. Information only, never a step of this PC's: the script never opens, asks for or
# creates it. Read by factory doctor's own rule (tools/factory/doctor.py, blocked_words_line), which also removes an old
# local copy git does not track when the project's list holds each of its words, even with -Check: the pull that brings the
# project's list is refused while it is there. Words are never printed.
# doctor: blocked words
function Get-BlockedWords([string]$Kit) {
    $words = Join-Path $Kit 'tools\guards\blocked-words.txt'
    if (-not (Test-Path $words)) { return @('-', "waiting for the lead's project setup: until the project's list arrives with git pull, messages are not checked") }
    if (-not ((Test-Tool 'python') -and (Test-Path (Join-Path $Kit 'tools\factory\__main__.py')))) {
        return @('-', 'from the project: counted once Python answers (item above)')
    }
    $keep = $env:PYTHONPATH
    try {
        $env:PYTHONPATH = Join-Path $Kit 'tools'
        $row = ((& python -B -m factory doctor --blocked-words 2>$null) -join "`n") | ConvertFrom-Json
        $text = $row.text
        if ($row.fix) { $text = "$text; $($row.fix)" }
        return @($row.mark, $text)
    } catch { return @('-', 'not read here: run factory doctor') } finally { $env:PYTHONPATH = $keep }
}
$blocked = Get-BlockedWords $Kit
Show-Item $blocked[0] 'blocked words' $blocked[1]

# ---- 9. Sign-ins: Azure Repos (Git Credential Manager opens the browser once); the reviewer's is its own item (3b).
# doctor: azure — doctor also checks the token against the project
if ($Check) { Show-Item $Skip 'azure repos' 'sign-in not checked in check mode' }
elseif (Test-Tool 'git') {
    & git -C $Root ls-remote --heads origin *> $null
    if ($LASTEXITCODE -eq 0) { Show-Item $Ok 'azure repos' 'signed in: the clone reads origin' }
    else { Show-Item $No 'azure repos' "not signed in: run «git -C $Root fetch origin» and sign in in the browser" }
}

# ---- 10. Claude Code's own settings that save tokens (manifest «userSettings»), in <home>\.claude\settings.json.
# doctor: settings
$userSettings = Join-Path $env:USERPROFILE '.claude\settings.json'
if (-not (Test-Path $userSettings)) {
    Show-Item $No 'claude settings' 'no <home>\.claude\settings.json yet: run «claude» once, then this script again'
} else {
    try {
        $s = Get-Content -Raw -Encoding UTF8 $userSettings | ConvertFrom-Json
        $wrong = @($Manifest.userSettings | Where-Object { "$($s.($_.key))" -ne "$($_.value)" })
        if ($wrong.Count -eq 0) { Show-Item $Ok 'claude settings' 'the token-saving keys are set' }
        elseif ($Check) { Show-Item $No 'claude settings' ("to set: " + (($wrong | ForEach-Object { "$($_.key)=$($_.value)" }) -join ', ')) }
        else {
            Copy-Item $userSettings "$userSettings.bak-factory" -Force
            foreach ($k in $wrong) { $s | Add-Member -NotePropertyName $k.key -NotePropertyValue $k.value -Force }
            [IO.File]::WriteAllText($userSettings, ($s | ConvertTo-Json -Depth 50), (New-Object System.Text.UTF8Encoding $false))
            Show-Item $Ok 'claude settings' ("set " + (($wrong | ForEach-Object { $_.key }) -join ', ') + " (the old file is settings.json.bak-factory)")
        }
    } catch { Show-Item $No 'claude settings' "<home>\.claude\settings.json is not valid JSON: fix it by hand" }
}

# ---- 11. The project restored in the clone, so the first task's verify does not fail on a cold PC (factory.json names both).
if (-not $solution) { Show-Item $Skip 'dotnet restore' 'factory.json names no solution in verify.build' }
elseif ($Check) { Show-Item $Skip 'dotnet restore' "not run in check mode ($solution)" }
elseif (-not (Test-Tool 'dotnet')) { Show-Item $No 'dotnet restore' '.NET SDK is missing (item above)' }
else {
    Write-Host ("     ... restoring {0}: this can take a few minutes on a new PC" -f $solution)
    Push-Location $Root; & dotnet restore $solution | Out-Host; $code = $LASTEXITCODE; Pop-Location
    if ($code -eq 0) { Show-Item $Ok 'dotnet restore' $solution } else { Show-Item $No 'dotnet restore' "failed: run «dotnet restore $solution» in $Root and read its error" }
}
$client = $null
if ($config -and $config.client -and $config.client.root) { $client = Join-Path $Root $config.client.root }
if (-not $client -or -not (Test-Path (Join-Path $client 'package-lock.json'))) { Show-Item $Skip 'npm ci' 'factory.json names no client with a package-lock.json' }
elseif ($Check) { Show-Item $Skip 'npm ci' "not run in check mode ($client)" }
elseif (-not (Test-Tool 'npm')) { Show-Item $No 'npm ci' 'Node is missing (item above)' }
else {
    Write-Host ("     ... installing the client's packages (npm ci in {0}): this can take a few minutes" -f $client)
    Push-Location $client; & npm ci | Out-Host; $code = $LASTEXITCODE; Pop-Location
    if ($code -eq 0) { Show-Item $Ok 'npm ci' $client } else { Show-Item $No 'npm ci' "failed: run «npm ci» in $client and read its error" }
}

# doctor: guard — doctor's alone: it runs the hooks, which need Python
# doctor: branch policies — doctor's alone: the lead's Azure policies (FACTORY.md step 1)
# doctor: skills — doctor's alone: a personal copy of a kit skill
# doctor: plugins — doctor's alone: a language-server plugin that competes with project-lsp
# doctor: skill cost — doctor's alone: what the skills' descriptions cost
# doctor: team — doctor's alone: this PC's line in the team's PC registry, written when no check FAILs
Write-Output ''
if ($script:open -eq 0) { Write-Output 'Nothing left to do here.' } else { Write-Output ("{0} item(s) left: each line above says how." -f $script:open) }
Write-Output 'Last: open a new terminal (it sees the new PATH and variables), then run: factory doctor   (no FAIL means the PC is ready)'
if ($Check -or $script:open -eq 0) { exit 0 } else { exit 1 }
