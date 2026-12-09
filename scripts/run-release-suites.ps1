<#
.SYNOPSIS
    Runs the 13 release test suites of CRMS-LR-020 (CRMSQA#24) one by one and writes a result per suite.

.DESCRIPTION
    Reads docs/loan-repayment/certification/test-suites.json, builds the solution once, then runs each suite's test classes
    with its own filter. For every suite it writes, under the output folder:

      <Suite>/                      the TRX results of each test project the suite touched
      <Suite>.evidence.zip          run.json (suite, environment, commit, migration, the exact command), the TRX files
                                    and the traceability register the run was made against: import it on
                                    Certification > Evidence register, which stores and fingerprints it
      summary.md, summary.json      one line per suite: passed, failed, skipped, and the SHA-256 of its bundle

    By default it never starts Docker and never calls the core banking sandbox: RealDb and LiveIntegration classes
    are left out. -IncludeRealDb adds the real-MySQL classes (needs Docker); -IncludeLive adds the sandbox checks.
    The exit code is 1 when any suite has a failed test, so a pipeline can stop on it.

.EXAMPLE
    pwsh scripts/run-release-suites.ps1
    pwsh scripts/run-release-suites.ps1 -Suite FinancialReversal,MakerCheckerSecurity -Environment UAT
    pwsh scripts/run-release-suites.ps1 -IncludeRealDb -Output C:\evidence\2026-12-09
#>
[CmdletBinding()]
param(
    [string[]] $Suite = @(),
    [string] $Environment = "Developer",
    [string] $Output = "",
    [switch] $IncludeRealDb,
    [switch] $IncludeLive,
    [switch] $NoBuild
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$manifestPath = Join-Path $root "docs/loan-repayment/certification/test-suites.json"
$register = Join-Path $root "docs/loan-repayment/traceability.md"
$manifest = Get-Content -Raw -Path $manifestPath | ConvertFrom-Json

if (-not $Output) { $Output = Join-Path $root ("artifacts/release-suites/" + (Get-Date -Format "yyyyMMdd-HHmmss")) }
New-Item -ItemType Directory -Force -Path $Output | Out-Null

$commit = (& git -C $root rev-parse HEAD).Trim()
$dirty = (& git -C $root status --porcelain)
if ($dirty) { $commit = "$commit (uncommitted changes)" }
$migration = Get-ChildItem -Path (Join-Path $root "src/CRMS.Infrastructure/Persistence/Migrations") -Filter "*_*.cs" |
    Where-Object { $_.Name -notlike "*.Designer.cs" -and $_.Name -match '^\d{14}_' } |
    Sort-Object Name | Select-Object -Last 1 | ForEach-Object { $_.BaseName }

$solution = Join-Path $root "CRMS.slnx"
if (-not $NoBuild) {
    Write-Host "Building $solution ..."
    & dotnet build $solution --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "The build failed; no suite was run." }
}

$selected = $manifest.suites | Where-Object { $Suite.Count -eq 0 -or $Suite -contains $_.name -or $Suite -contains $_.id }
if (-not $selected) { throw "No suite matches '$($Suite -join ", ")'." }

$rows = @()
$anyFailed = $false
foreach ($s in $selected) {
    $classes = @($s.classes)
    if ($IncludeRealDb) { $classes += @($s.realDb) }
    if ($IncludeLive) { $classes += @($s.live) }
    $classes = $classes | Where-Object { $_ }
    $match = ($classes | ForEach-Object { "FullyQualifiedName~.$_." }) -join "|"
    $filter = "($match)"
    if (-not $IncludeLive) { $filter += "&FullyQualifiedName!~LiveIntegration" }
    if (-not $IncludeRealDb) { $filter += "&FullyQualifiedName!~RealDb" }

    $suiteDir = Join-Path $Output $s.name
    if (Test-Path $suiteDir) { Remove-Item -Recurse -Force $suiteDir }
    New-Item -ItemType Directory -Force -Path $suiteDir | Out-Null

    $command = "dotnet test CRMS.slnx --no-build --filter `"$filter`" --logger trx --results-directory <out>/$($s.name)"
    Write-Host ""
    Write-Host "== $($s.id) $($s.name) ($($classes.Count) classes)"
    $started = (Get-Date).ToUniversalTime()
    & dotnet test $solution --no-build --nologo --filter $filter --logger "trx" --results-directory $suiteDir | Out-Host

    $total = 0; $passed = 0; $failed = 0; $skipped = 0
    $trxFiles = Get-ChildItem -Path $suiteDir -Filter "*.trx" -Recurse
    foreach ($t in $trxFiles) {
        [xml]$x = Get-Content -Raw -Path $t.FullName
        $c = $x.TestRun.ResultSummary.Counters
        $total += [int]$c.total; $passed += [int]$c.passed; $failed += [int]$c.failed; $skipped += [int]$c.notExecuted
    }
    if ($failed -gt 0 -or $total -eq 0) { $anyFailed = $true }

    $run = [ordered]@{
        suite = $s.name; suiteId = $s.id; gate = $s.gate; environment = $Environment; commit = $commit; migrationVersion = $migration
        command = $command; ranAtUtc = $started.ToString("o"); machine = [Environment]::MachineName
        includeRealDb = [bool]$IncludeRealDb; includeLive = [bool]$IncludeLive
        total = $total; passed = $passed; failed = $failed; skipped = $skipped
    }
    $run | ConvertTo-Json | Set-Content -Encoding UTF8 -Path (Join-Path $suiteDir "run.json")
    Copy-Item -Path $register -Destination (Join-Path $suiteDir "traceability.md")

    $zip = Join-Path $Output "$($s.name).evidence.zip"
    if (Test-Path $zip) { Remove-Item -Force $zip }
    Compress-Archive -Path (Join-Path $suiteDir "*") -DestinationPath $zip
    $sha = (Get-FileHash -Algorithm SHA256 -Path $zip).Hash.ToLowerInvariant()

    $result = if ($total -eq 0) { "NO TESTS" } elseif ($failed -gt 0) { "FAIL" } else { "PASS" }
    $rows += [pscustomobject]@{ id = $s.id; suite = $s.name; gate = $s.gate; result = $result; total = $total; passed = $passed
        failed = $failed; skipped = $skipped; bundle = "$($s.name).evidence.zip"; sha256 = $sha }
    Write-Host "   $result  $passed/$total passed, $failed failed, $skipped skipped  sha256 $sha"
}

$rows | ConvertTo-Json | Set-Content -Encoding UTF8 -Path (Join-Path $Output "summary.json")
$md = @("# Release test suites (CRMS-LR-020)", "", "Commit $commit, migration $migration, environment $Environment, run $(Get-Date -Format u).",
    "RealDb included: $([bool]$IncludeRealDb). Sandbox (LiveIntegration) included: $([bool]$IncludeLive).", "",
    "| ID | Suite | Gate | Result | Passed | Failed | Skipped | Bundle SHA-256 |", "|---|---|---|---|---|---|---|---|")
foreach ($r in $rows) { $md += "| $($r.id) | $($r.suite) | $($r.gate) | $($r.result) | $($r.passed)/$($r.total) | $($r.failed) | $($r.skipped) | ``$($r.sha256)`` |" }
$md | Set-Content -Encoding UTF8 -Path (Join-Path $Output "summary.md")
Write-Host ""
Write-Host "Results in $Output (summary.md, summary.json and one .evidence.zip per suite)."
if ($anyFailed) { exit 1 } else { exit 0 }
