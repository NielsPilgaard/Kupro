<#
.SYNOPSIS
  Task 036: measure release to card, the 3 s p50 target, in a real browser on Scaleway's default models. Windows only.

.DESCRIPTION
  Speaks the commands below with Windows' own voices (Danish needs the "Microsoft Helle" voice), starts the E2E stack
  with the key in notes/voice-eval.env, plays each clip as the microphone, and times the release of Ctrl+Space to the
  painted card. Writes artifacts/voice-eval/<date>-latency.md and removes the stack. Costs a few cents.
  Needs the kupro-*:e2e images built from the code to measure (.github/workflows/e2e.yml has the commands).

.EXAMPLE
  pwsh scripts/voice-latency.ps1                # 20 commands, about a minute of measuring
  pwsh scripts/voice-latency.ps1 -Repeats 3     # steadier p95
#>
param([int]$Repeats = 1)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$envFile = Join-Path $root 'notes/voice-eval.env'
if (-not (Test-Path $envFile)) { throw "Missing $envFile (KUPRO_VOICE_EVAL_ENDPOINT, _KEY)." }
$clips = Join-Path ([IO.Path]::GetTempPath()) "kupro-voice-latency-$PID"
New-Item -ItemType Directory -Force $clips | Out-Null

$commands = @{
    en = 'Move kup 12 to next sprint', 'Mark kup 3 as done', 'Move kup 7 to in progress', 'Assign kup 4 to me',
         'kup 9 takes three hours', 'Move kup 12 to next sprint and assign it to me', 'Abandon kup 8',
         'Move the dark mode one to in progress', 'I just finished the login error', 'Could you push kup 5 out a sprint'
    da = 'Flyt kup 12 til næste sprint', 'Markér kup 3 som færdig', 'Sæt kup 7 i gang', 'Giv kup 4 til mig',
         'Kup 9 tager cirka tre timer', 'Flyt kup 12 til næste sprint og giv den til mig', 'Drop kup 8',
         'Sæt den om dark mode i gang', 'Jeg er lige blevet færdig med login error', 'Kan du skubbe kup 5 et sprint'
}
$list = foreach ($lang in 'en', 'da') {
    $n = 0
    foreach ($said in $commands[$lang]) { $n++; [pscustomobject]@{ file = "$lang-$n.wav"; lang = $lang; said = $said } }
}
ConvertTo-Json @($list) | Set-Content (Join-Path $clips 'clips.json') -Encoding utf8

# The WinRT voices (the Danish one among them) are only reachable from Windows PowerShell.
$speak = @'
param([string]$dir)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Runtime.WindowsRuntime
[void][Windows.Media.SpeechSynthesis.SpeechSynthesizer, Windows.Media, ContentType = WindowsRuntime]
$asTask = [WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' }
$synth = New-Object Windows.Media.SpeechSynthesis.SpeechSynthesizer
$voices = [Windows.Media.SpeechSynthesis.SpeechSynthesizer]::AllVoices
foreach ($clip in (Get-Content (Join-Path $dir 'clips.json') -Raw -Encoding UTF8 | ConvertFrom-Json)) {
    $voice = $voices | Where-Object { $_.Language -like "$($clip.lang)-*" } | Select-Object -First 1
    if (-not $voice) { throw "No Windows voice for '$($clip.lang)'." }
    $synth.Voice = $voice
    $task = $asTask.MakeGenericMethod([Windows.Media.SpeechSynthesis.SpeechSynthesisStream]).Invoke($null, @($synth.SynthesizeTextToStreamAsync($clip.said)))
    $in = [System.IO.WindowsRuntimeStreamExtensions]::AsStreamForRead($task.Result)
    $out = [IO.File]::Create((Join-Path $dir $clip.file))
    $in.CopyTo($out); $out.Dispose()
}
'@
$speakFile = Join-Path $clips 'speak.ps1'
Set-Content $speakFile $speak -Encoding utf8BOM
powershell.exe -NoProfile -ExecutionPolicy Bypass -File $speakFile $clips
if ($LASTEXITCODE) { throw 'Speech synthesis failed.' }

$compose = 'compose', '-p', 'kupro-voice', '-f', "$root/deploy/docker-compose.yaml", '-f', "$root/tests/e2e/compose.yaml",
    '-f', "$root/tests/e2e/compose.voice.yaml", '--env-file', "$root/tests/e2e/e2e.env", '--env-file', $envFile
Push-Location "$root/tests/e2e"
try {
    docker @compose up -d --quiet-pull web
    if ($LASTEXITCODE) { throw 'The stack did not start.' }
    $deadline = (Get-Date).AddMinutes(4)
    $up = { param($url) try { (Invoke-WebRequest $url -TimeoutSec 5).StatusCode -eq 200 } catch { $false } }
    while (-not ((& $up 'http://localhost:8180/realms/kupro') -and (& $up 'http://localhost:5180/api/v1/status'))) {
        if ((Get-Date) -gt $deadline) { throw 'The stack is not ready after 4 minutes.' }
        Start-Sleep 3
    }
    $env:KUPRO_VOICE_CLIPS = $clips
    $env:KUPRO_VOICE_REPEATS = "$Repeats"
    bunx playwright test -c voice-latency.config.ts
    if ($LASTEXITCODE) { throw 'The measurement failed.' }
}
finally {
    docker @compose down -v --remove-orphans
    Pop-Location
}

$runs = foreach ($lang in 'en', 'da') { Get-Content (Join-Path $clips "runs-$lang.json") -Raw | ConvertFrom-Json }
$percentile = { param($values, $p) $sorted = @($values | Sort-Object); $sorted[[Math]::Max(0, [Math]::Ceiling($p * $sorted.Count) - 1)] }
$groups = [ordered]@{
    'All'                    = $runs
    'en'                     = $runs | Where-Object lang -EQ 'en'
    'da'                     = $runs | Where-Object lang -EQ 'da'
    'Read offline, or fallback' = $runs | Where-Object extractor -EQ 'keyword'
    'Read by the model'      = $runs | Where-Object extractor -EQ 'model'
}
$report = @(
    "# Release to card, $(Get-Date -Format yyyy-MM-dd)", ''
    "``scripts/voice-latency.ps1 -Repeats $Repeats``: $($list.Count) spoken commands (Windows' voices), Chromium, the E2E stack on a laptop, Scaleway's default models."
    'Card = release of Ctrl+Space to the painted card with the change, in ms. API = the audio request alone. No card = no change proposed.', ''
    '| Runs | Commands | Card shown | Card p50 | Card p95 | Card max | Within 3 s | API p50 | API p95 |', '|---|---|---|---|---|---|---|---|---|'
    foreach ($name in $groups.Keys) {
        $all = @($groups[$name])
        if (-not $all) { continue }
        $cards = @($all | Where-Object { $null -ne $_.cardMs } | ForEach-Object cardMs)
        if (-not $cards) { "| $name | $($all.Count) | 0 | – | – | – | – | – | – |"; continue }
        $within = @($cards | Where-Object { $_ -le 3000 }).Count
        "| $name | $($all.Count) | $($cards.Count) | $(& $percentile $cards 0.5) | $(& $percentile $cards 0.95) | $(& $percentile $cards 1) | $within of $($cards.Count) | $(& $percentile $all.apiMs 0.5) | $(& $percentile $all.apiMs 0.95) |"
    }
    '', '## Runs', '', '| Said | Heard | Read | By | Card ms | API ms |', '|---|---|---|---|---|---|'
    $runs | ForEach-Object { "| $($_.said) | $($_.heard) | $($_.kind) | $($_.extractor) | $($_.cardMs ?? '–') | $($_.apiMs) |" }
)
$path = Join-Path $root "artifacts/voice-eval/$(Get-Date -Format yyyy-MM-dd)-latency.md"
Set-Content $path $report -Encoding utf8
$report[5..11]
Write-Host "Report: $path"
Remove-Item $clips -Recurse -Force
