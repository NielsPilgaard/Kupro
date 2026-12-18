<#
.SYNOPSIS
  Task 048: compare the voice readers on the corpus and print one table, to decide Voice:Reader.

.DESCRIPTION
  Runs VoiceModelEvalTests once per reader on the same sample, with the model and key from notes/voice-eval.env
  (KUPRO_VOICE_EVAL_ENDPOINT, _KEY, _MODEL). Each run writes artifacts/voice-eval/<date>-<model>-...md with the
  failing cases. Offline costs nothing; a model run costs about €1.4 per 1,000 cases with reasoning off.

.EXAMPLE
  pwsh scripts/voice-eval.ps1                                  # 60 cases: Offline, OfflineFirst, Model
  pwsh scripts/voice-eval.ps1 -Sample 0 -Readers Offline       # the whole corpus, free
  pwsh scripts/voice-eval.ps1 -Model mistral-small-3.2-24b-instruct-2506 -Readers Model
  pwsh scripts/voice-eval.ps1 -Model qwen3.8-27b -EuroIn 0.6 -EuroOut 3.3 -Readers Model   # € only with the model's rates
  pwsh scripts/voice-eval.ps1 -EnvFile notes/tensorx.env -Readers Model   # another vendor; -Reasoning unset if it refuses 'none'
#>
param(
    [int]$Sample = 60,
    [ValidateSet('Offline', 'OfflineFirst', 'Model')]
    [string[]]$Readers = @('Offline', 'OfflineFirst', 'Model'),
    [string]$Model,
    [string]$Reasoning = 'none',
    [string]$Tag,
    [string]$EnvFile = 'notes/voice-eval.env',
    # € per million tokens; needed for a model other than the default, or the report gives tokens only.
    [string]$EuroIn,
    [string]$EuroOut
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$envFile = [IO.Path]::Combine($root, $EnvFile)
if (-not (Test-Path $envFile)) { throw "Missing $envFile (KUPRO_VOICE_EVAL_ENDPOINT, _KEY, _MODEL); see tasks/048-voice-understanding.md." }
# A key left from an earlier run must not reach this file's endpoint.
'ENDPOINT', 'KEY', 'MODEL', 'EURO_IN', 'EURO_OUT' | ForEach-Object { Remove-Item "env:KUPRO_VOICE_EVAL_$_" -ErrorAction Ignore }
foreach ($line in Get-Content $envFile) {
    if ($line -match '^\s*([A-Z_]+)=(.*)$') { Set-Item "env:$($Matches[1])" $Matches[2] }
}
if ($Model) { $env:KUPRO_VOICE_EVAL_MODEL = $Model }
$env:KUPRO_VOICE_EVAL_REASONING = $Reasoning
$env:KUPRO_VOICE_EVAL_SAMPLE = if ($Sample -gt 0) { "$Sample" } else { '' }
$env:KUPRO_VOICE_EVAL_TAG = $Tag
$env:KUPRO_VOICE_EVAL_EURO_IN = $EuroIn
$env:KUPRO_VOICE_EVAL_EURO_OUT = $EuroOut

$project = Join-Path $root 'tests/Kupro.Tests/Kupro.Tests.csproj'
dotnet build $project -v q -nologo | Out-Null
if ($LASTEXITCODE) { throw 'Build failed.' }

$reports = Join-Path $root 'artifacts/voice-eval'
$rows = foreach ($reader in $Readers) {
    $env:KUPRO_VOICE_EVAL_READER = $reader
    $started = Get-Date
    Write-Host "Running $reader..."
    dotnet test $project --no-build -v q -nologo --filter 'FullyQualifiedName~VoiceModelEvalTests' | Out-Null
    $report = Get-ChildItem $reports -Filter *.md | Where-Object LastWriteTime -GE $started | Sort-Object LastWriteTime | Select-Object -Last 1
    if (-not $report) { throw "$reader wrote no report: run the test by hand to see why." }
    $text = Get-Content $report.FullName -Raw
    $cell = { param($name) if ($text -match "\| $name \| ([^|]+) \|") { $Matches[1].Trim() } else { '–' } }
    [pscustomobject]@{
        Reader    = $reader
        All       = & $cell 'All'
        Clear     = & $cell 'Clear'
        Danish    = & $cell 'da'
        English   = & $cell 'en'
        Negatives = & $cell 'Negatives with no change'
        'p50 ms'  = if ($text -match 'p50 (\d+) ms') { $Matches[1] } else { '–' }
        'p95 ms'  = if ($text -match 'p95 (\d+) ms') { $Matches[1] } else { '–' }
        'Out/cmd' = if ($text -match '([\d,]+) out per command') { $Matches[1] } else { '–' }
        '€/1000'  = if ($text -match 'Cost: €([\d.]+)') { $Matches[1] } elseif ($reader -eq 'Offline') { '0' } else { '–' }
        'Model used' = if ($text -match 'used for (\d+ of \d+)') { $Matches[1] } else { '–' }
        Report    = $report.Name
    }
}
$rows | Format-Table -AutoSize
