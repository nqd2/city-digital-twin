<#
.SYNOPSIS
    Strict baseline-aware NUnit3 XML test gate for Clean Refactor Phase 2 (P0 -> P8).

.DESCRIPTION
    Verifies both EditMode and PlayMode NUnit3 XML result files against a checked-in
    baseline manifest (scripts/test-baseline-known-failures.json):
      1. Both XML files exist, are valid NUnit3 XML with <test-run start-time=...>,
         and satisfy freshness (>= -MinTimestampUtc when provided).
      2. Every baseline 'passed' test still exists and has result == "Passed".
      3. Every baseline 'skipped' (Explicit) test still exists with result == "Skipped"
         (and matching label when recorded).
      4. Every baseline 'known_failure' test still exists; if Failed, its normalized
         failure message signature MUST match the recorded baseline signature (fails
         on any different error!). If it unexpectedly passes, emits [DRIFT WARNING]
         and fails unless -AllowKnownFailureFix is explicitly passed.
      5. Any NEW test not in the baseline MUST have result == "Passed" (0 new failures).
      6. Total executed test counts (per suite and combined) MUST be >= baseline counts
         (prevents restrictive -TestFilter bypasses).

.PARAMETER EditModeXml
    Path to the EditMode NUnit3 XML results file.

.PARAMETER PlayModeXml
    Path to the PlayMode NUnit3 XML results file.

.PARAMETER BaselineJson
    Path to the baseline JSON manifest (e.g. scripts/test-baseline-known-failures.json).

.PARAMETER MinTimestampUtc
    Optional ISO-8601 UTC timestamp string (e.g. "2026-12-26T14:30:00Z").
    Both XML files must have LastWriteTimeUtc >= MinTimestampUtc and
    <test-run start-time> >= MinTimestampUtc (with 2s granularity margin for whole-second XML formatting).

.PARAMETER AllowKnownFailureFix
    When set, a baseline known_failure test that unexpectedly passes logs a [DRIFT WARNING]
    without failing the gate. By default (unset), unexpected passes FAIL the gate so pure
    extraction commits cannot silently alter behavior.

.PARAMETER GenerateBaseline
    Helper mode: parses EditModeXml and PlayModeXml and writes a freshly normalized baseline
    manifest to -BaselineJson (recording -BaselineCommit) instead of verifying against it.

.PARAMETER BaselineCommit
    Optional commit SHA recorded in generated baseline manifests (used with -GenerateBaseline).
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$EditModeXml,

    [Parameter(Mandatory = $true)]
    [string]$PlayModeXml,

    [Parameter(Mandatory = $true)]
    [string]$BaselineJson,

    [Parameter()]
    [string]$MinTimestampUtc,

    [Parameter()]
    [switch]$AllowKnownFailureFix,

    [Parameter()]
    [switch]$GenerateBaseline,

    [Parameter()]
    [string]$BaselineCommit = "2e58a23"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Normalize-FailureMessageSignature {
    param([string]$Message)

    if ([string]::IsNullOrWhiteSpace($Message)) {
        return "<EMPTY_FAILURE_MESSAGE>"
    }

    $text = $Message -replace "`r`n", "`n" -replace "`r", "`n"

    # Strip ISO timestamps (2026-12-26T14:39:01Z or 2026-12-26 14:39:01.123Z)
    $text = [System.Text.RegularExpressions.Regex]::Replace(
        $text,
        '\b\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}(?:\.\d+)?Z?\b',
        '<TIMESTAMP>'
    )

    # Strip Windows absolute paths with either slash direction.
    $text = [System.Text.RegularExpressions.Regex]::Replace(
        $text,
        '[A-Za-z]:[\\/][^\s:"''<>|\r\n]+',
        '<PATH>'
    )

    # Strip Unix absolute paths ending with common source/artifact extensions
    $text = [System.Text.RegularExpressions.Regex]::Replace(
        $text,
        '(?<=[\s(])/(?:[^\s:"''<>|\r\n]+/)+[^\s:"''<>|\r\n]+\.(?:cs|xml|osm|unity|asset|dll|json)\b',
        '<PATH>'
    )

    # Strip line number references (.cs:123, :line 123, [0x00125])
    $text = [System.Text.RegularExpressions.Regex]::Replace($text, '\.cs:\d+\b', '.cs:<LINE>')
    $text = [System.Text.RegularExpressions.Regex]::Replace($text, ':line \d+\b', ':line <LINE>')
    $text = [System.Text.RegularExpressions.Regex]::Replace($text, '\[0x[0-9a-fA-F]+\]', '[0x<IL>]')

    # Round high-precision floating-point noise (>= 4 fractional digits) to 3 decimal places
    # while keeping assertion values, ints, and short decimals intact.
    $text = [System.Text.RegularExpressions.Regex]::Replace(
        $text,
        '-?\d+\.\d{4,}',
        {
            param($m)
            $val = [double]::Parse($m.Value, [System.Globalization.CultureInfo]::InvariantCulture)
            return $val.ToString("0.000", [System.Globalization.CultureInfo]::InvariantCulture)
        }
    )

    # Trim each line, collapse internal horizontal whitespace, drop empty lines
    $normalizedLines = New-Object System.Collections.Generic.List[string]
    foreach ($rawLine in ($text -split "`n")) {
        $line = ($rawLine.Trim() -replace '[ \t]+', ' ')
        if ($line.Length -gt 0) {
            $normalizedLines.Add($line)
        }
    }

    if ($normalizedLines.Count -eq 0) {
        return "<EMPTY_FAILURE_MESSAGE>"
    }

    return ($normalizedLines -join "`n")
}

function Parse-NUnitTimestampUtc {
    param([string]$Value)

    if ([string]::IsNullOrWhiteSpace($Value)) {
        return $null
    }

    $styles = [System.Globalization.DateTimeStyles]::AssumeUniversal -bor [System.Globalization.DateTimeStyles]::AdjustToUniversal
    $parsed = [DateTime]::MinValue
    if ([DateTime]::TryParse($Value, [System.Globalization.CultureInfo]::InvariantCulture, $styles, [ref]$parsed)) {
        return $parsed.ToUniversalTime()
    }

    return $null
}

function Load-NUnitSuiteXml {
    param(
        [Parameter(Mandatory = $true)][string]$SuiteName,
        [Parameter(Mandatory = $true)][string]$XmlPath,
        [object]$MinUtc
    )

    $errors = New-Object System.Collections.Generic.List[string]

    if (-not (Test-Path -LiteralPath $XmlPath)) {
        $errors.Add("[$SuiteName] XML file not found: $XmlPath")
        return [PSCustomObject]@{ SuiteName = $SuiteName; Valid = $false; Errors = $errors; Cases = @{}; CaseCount = 0; StartTimeUtc = $null }
    }

    $item = Get-Item -LiteralPath $XmlPath
    if ($item.Length -eq 0) {
        $errors.Add("[$SuiteName] XML file is empty: $XmlPath")
        return [PSCustomObject]@{ SuiteName = $SuiteName; Valid = $false; Errors = $errors; Cases = @{}; CaseCount = 0; StartTimeUtc = $null }
    }

    if ($null -ne $MinUtc) {
        if ($item.LastWriteTimeUtc -lt $MinUtc) {
            $errors.Add("[$SuiteName] Stale XML file: LastWriteTimeUtc=$($item.LastWriteTimeUtc.ToString('o')) < MinTimestampUtc=$($MinUtc.ToString('o')) ($XmlPath)")
        }
    }

    try {
        [xml]$doc = Get-Content -LiteralPath $XmlPath -Raw -Encoding UTF8
    } catch {
        $errors.Add("[$SuiteName] Failed to parse XML '$XmlPath': $($_.Exception.Message)")
        return [PSCustomObject]@{ SuiteName = $SuiteName; Valid = $false; Errors = $errors; Cases = @{}; CaseCount = 0; StartTimeUtc = $null }
    }

    $testRun = $doc.SelectSingleNode("//test-run")
    if ($null -eq $testRun) {
        $errors.Add("[$SuiteName] Missing <test-run> root element in '$XmlPath'.")
        return [PSCustomObject]@{ SuiteName = $SuiteName; Valid = $false; Errors = $errors; Cases = @{}; CaseCount = 0; StartTimeUtc = $null }
    }

    $startTimeAttr = $testRun.GetAttribute("start-time")
    if ([string]::IsNullOrWhiteSpace($startTimeAttr)) {
        $errors.Add("[$SuiteName] Missing required <test-run start-time=...> attribute in '$XmlPath'.")
        $startTimeUtc = $null
    } else {
        $startTimeUtc = Parse-NUnitTimestampUtc -Value $startTimeAttr
        if ($null -eq $startTimeUtc) {
            $errors.Add("[$SuiteName] Unparseable <test-run start-time='$startTimeAttr'> in '$XmlPath'.")
        } elseif ($null -ne $MinUtc) {
            # Allow 2s granularity tolerance because NUnit formats start-time to whole seconds.
            $minStartUtc = $MinUtc.AddSeconds(-2)
            if ($startTimeUtc -lt $minStartUtc) {
                $errors.Add("[$SuiteName] Stale <test-run start-time='$startTimeAttr'> ($($startTimeUtc.ToString('o')) < MinTimestampUtc $($MinUtc.ToString('o'))).")
            }
        }
    }

    $cases = @{}
    $caseNodes = $doc.SelectNodes("//test-case")
    if ($null -ne $caseNodes) {
        foreach ($node in $caseNodes) {
            $fullname = $node.GetAttribute("fullname")
            if ([string]::IsNullOrWhiteSpace($fullname)) {
                $errors.Add("[$SuiteName] Encountered <test-case> with empty fullname.")
                continue
            }

            if ($cases.ContainsKey($fullname)) {
                $errors.Add("[$SuiteName] Duplicate <test-case fullname='$fullname'> found in XML.")
                continue
            }

            $result = $node.GetAttribute("result")
            $label = $node.GetAttribute("label")
            $msgNode = $node.SelectSingleNode("./failure/message")
            if ($null -eq $msgNode) {
                $msgNode = $node.SelectSingleNode(".//failure/message")
            }
            $failureMessage = if ($null -ne $msgNode) { $msgNode.InnerText } else { "" }

            $cases[$fullname] = [PSCustomObject]@{
                FullName                   = $fullname
                Result                     = $result
                Label                      = if ($null -ne $label) { $label } else { "" }
                FailureMessage             = $failureMessage
                NormalizedFailureSignature = if ($result -eq "Failed") { Normalize-FailureMessageSignature $failureMessage } else { "" }
            }
        }
    }

    return [PSCustomObject]@{
        SuiteName    = $SuiteName
        Valid        = ($errors.Count -eq 0)
        Errors       = $errors
        Cases        = $cases
        CaseCount    = $cases.Count
        StartTimeUtc = $startTimeUtc
    }
}

function Build-SuiteBaselineObject {
    param([PSCustomObject]$SuiteData)

    $passed = New-Object System.Collections.Generic.List[string]
    $skipped = New-Object System.Collections.Generic.List[object]
    $knownFailures = New-Object System.Collections.Generic.List[object]

    $sortedKeys = @($SuiteData.Cases.Keys | Sort-Object)
    foreach ($name in $sortedKeys) {
        $tc = $SuiteData.Cases[$name]
        switch ($tc.Result) {
            "Passed" {
                $passed.Add($name)
            }
            "Skipped" {
                $skipped.Add([ordered]@{
                    fullname = $name
                    label    = $tc.Label
                })
            }
            "Failed" {
                $knownFailures.Add([ordered]@{
                    fullname                   = $name
                    normalizedMessageSignature = $tc.NormalizedFailureSignature
                    reason                     = "Pre-existing baseline failure on $BaselineCommit (tracked under P0 gate)"
                })
            }
            default {
                throw "Unexpected test result '$($tc.Result)' for '$name' while generating baseline."
            }
        }
    }

    return [ordered]@{
        baselineTotalCount = $SuiteData.CaseCount
        passed             = $passed.ToArray()
        skipped            = $skipped.ToArray()
        known_failures     = $knownFailures.ToArray()
    }
}

# ----------------- MAIN -----------------

$parsedMinUtc = $null
if (-not [string]::IsNullOrWhiteSpace($MinTimestampUtc)) {
    $parsed = Parse-NUnitTimestampUtc -Value $MinTimestampUtc
    if ($null -eq $parsed) {
        Write-Host "[ERROR] Invalid -MinTimestampUtc value: '$MinTimestampUtc'" -ForegroundColor Red
        exit 2
    }
    $parsedMinUtc = $parsed
}

$editData = Load-NUnitSuiteXml -SuiteName "EditMode" -XmlPath $EditModeXml -MinUtc $parsedMinUtc
$playData = Load-NUnitSuiteXml -SuiteName "PlayMode" -XmlPath $PlayModeXml -MinUtc $parsedMinUtc

$allFailures = New-Object System.Collections.Generic.List[string]
$allWarnings = New-Object System.Collections.Generic.List[string]

foreach ($err in $editData.Errors) { $allFailures.Add($err) }
foreach ($err in $playData.Errors) { $allFailures.Add($err) }

if ($GenerateBaseline) {
    if ($allFailures.Count -gt 0) {
        foreach ($f in $allFailures) { Write-Host "[FAIL] $f" -ForegroundColor Red }
        exit 1
    }

    $manifest = [ordered]@{
        schemaVersion      = 1
        baselineCommit     = $BaselineCommit
        capturedAtUtc      = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
        baselineTotalCount = ($editData.CaseCount + $playData.CaseCount)
        suites             = [ordered]@{
            EditMode = Build-SuiteBaselineObject -SuiteData $editData
            PlayMode = Build-SuiteBaselineObject -SuiteData $playData
        }
    }

    $jsonText = $manifest | ConvertTo-Json -Depth 10
    $resolvedBaselineJson = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($BaselineJson)
    $parentDir = Split-Path -Parent $resolvedBaselineJson
    if ($parentDir -and (-not (Test-Path -LiteralPath $parentDir))) {
        New-Item -ItemType Directory -Path $parentDir -Force | Out-Null
    }
    [System.IO.File]::WriteAllText($resolvedBaselineJson, $jsonText + "`n", (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "[OK] Wrote baseline manifest to '$resolvedBaselineJson' (EditMode=$($editData.CaseCount), PlayMode=$($playData.CaseCount), Total=$($editData.CaseCount + $playData.CaseCount))." -ForegroundColor Green
    exit 0
}

if (-not (Test-Path -LiteralPath $BaselineJson)) {
    Write-Host "[FAIL] Baseline JSON manifest not found: $BaselineJson" -ForegroundColor Red
    exit 1
}

try {
    $baseline = Get-Content -LiteralPath $BaselineJson -Raw -Encoding UTF8 | ConvertFrom-Json
} catch {
    Write-Host "[FAIL] Failed to parse Baseline JSON '$BaselineJson': $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}

if ($allFailures.Count -gt 0) {
    Write-Host "=== Baseline Verification FAILED (XML / Freshness Gate) ===" -ForegroundColor Red
    foreach ($f in $allFailures) {
        Write-Host "  [FAIL] $f" -ForegroundColor Red
    }
    exit 1
}

$combinedExecuted = $editData.CaseCount + $playData.CaseCount
$expectedCombinedMin = [int]$baseline.baselineTotalCount
if ($combinedExecuted -lt $expectedCombinedMin) {
    $allFailures.Add("[TOTAL COUNT DROP] Combined executed tests ($combinedExecuted) < baselineTotalCount ($expectedCombinedMin). Restrictive -TestFilter or missing tests detected.")
}

$suitePairs = @(
    @{ Name = "EditMode"; Actual = $editData; Expected = $baseline.suites.EditMode },
    @{ Name = "PlayMode"; Actual = $playData; Expected = $baseline.suites.PlayMode }
)

$summaryStats = @{}

foreach ($pair in $suitePairs) {
    $suiteName = $pair.Name
    $actual = $pair.Actual
    $exp = $pair.Expected

    $expMin = [int]$exp.baselineTotalCount
    if ($actual.CaseCount -lt $expMin) {
        $allFailures.Add("[$suiteName][COUNT DROP] Executed tests ($($actual.CaseCount)) < baseline ($expMin).")
    }

    $knownSet = New-Object 'System.Collections.Generic.HashSet[string]'
    $matchedPassed = 0
    $matchedSkipped = 0
    $matchedKnownFailures = 0
    $newPassed = 0

    # 1. Every baseline passed test MUST exist and Pass
    foreach ($testName in @($exp.passed)) {
        if ([string]::IsNullOrWhiteSpace($testName)) { continue }
        [void]$knownSet.Add($testName)

        if (-not $actual.Cases.ContainsKey($testName)) {
            $allFailures.Add("[$suiteName][MISSING PASSED TEST] Baseline passed test is missing from XML: $testName")
            continue
        }

        $tc = $actual.Cases[$testName]
        if ($tc.Result -ne "Passed") {
            $msgPreview = if ($tc.Result -eq "Failed") { " | sig: $($tc.NormalizedFailureSignature)" } else { "" }
            $allFailures.Add("[$suiteName][REGRESSION] Baseline passed test did not pass (result=$($tc.Result)): $testName$msgPreview")
        } else {
            $matchedPassed++
        }
    }

    # 2. Every baseline skipped (Explicit) test MUST exist and remain Skipped
    foreach ($skipEntry in @($exp.skipped)) {
        if ($null -eq $skipEntry) { continue }
        $testName = [string]$skipEntry.fullname
        if ([string]::IsNullOrWhiteSpace($testName)) { continue }
        [void]$knownSet.Add($testName)

        if (-not $actual.Cases.ContainsKey($testName)) {
            $allFailures.Add("[$suiteName][MISSING SKIPPED TEST] Baseline skipped test is missing from XML: $testName")
            continue
        }

        $tc = $actual.Cases[$testName]
        $expLabel = if ($null -ne $skipEntry.label) { [string]$skipEntry.label } else { "" }
        if ($tc.Result -ne "Skipped") {
            $allFailures.Add("[$suiteName][SKIPPED STATUS CHANGED] Expected Skipped, got '$($tc.Result)' for: $testName")
        } elseif ($expLabel.Length -gt 0 -and $tc.Label -ne $expLabel) {
            $allFailures.Add("[$suiteName][SKIPPED LABEL CHANGED] Expected label='$expLabel', got '$($tc.Label)' for: $testName")
        } else {
            $matchedSkipped++
        }
    }

    # 3. Every baseline known_failure MUST exist; if Failed, normalized signature MUST match;
    #    if Passed, emit [DRIFT WARNING] (and fail unless -AllowKnownFailureFix is passed).
    foreach ($kfEntry in @($exp.known_failures)) {
        if ($null -eq $kfEntry) { continue }
        $testName = [string]$kfEntry.fullname
        if ([string]::IsNullOrWhiteSpace($testName)) { continue }
        [void]$knownSet.Add($testName)

        if (-not $actual.Cases.ContainsKey($testName)) {
            $allFailures.Add("[$suiteName][MISSING KNOWN FAILURE] Baseline known_failure test is missing from XML: $testName")
            continue
        }

        $tc = $actual.Cases[$testName]
        if ($tc.Result -eq "Failed") {
            $expectedSig = [string]$kfEntry.normalizedMessageSignature
            $actualSig = $tc.NormalizedFailureSignature
            if ($actualSig -cne $expectedSig) {
                $allFailures.Add("[$suiteName][KNOWN FAILURE SIGNATURE MISMATCH] $testName`n  Expected Signature:`n    $($expectedSig -replace "`n", "`n    ")`n  Actual Signature:`n    $($actualSig -replace "`n", "`n    ")")
            } else {
                $matchedKnownFailures++
            }
        } elseif ($tc.Result -eq "Passed") {
            $driftMsg = "[$suiteName][DRIFT WARNING] Baseline known_failure unexpectedly PASSED: $testName"
            $allWarnings.Add($driftMsg)
            if (-not $AllowKnownFailureFix) {
                $allFailures.Add("$driftMsg (pass -AllowKnownFailureFix only when an intentional behavior fix is authorized)")
            }
        } else {
            $allFailures.Add("[$suiteName][KNOWN FAILURE STATUS CHANGED] Expected Failed, got '$($tc.Result)' for: $testName")
        }
    }

    # 4. Any NEW test not in baseline MUST Pass (0 new failures, 0 unexpected skips)
    foreach ($testName in ($actual.Cases.Keys | Sort-Object)) {
        if ($knownSet.Contains($testName)) { continue }
        $tc = $actual.Cases[$testName]
        if ($tc.Result -eq "Passed") {
            $newPassed++
        } else {
            $msgPreview = if ($tc.Result -eq "Failed") { " | sig: $($tc.NormalizedFailureSignature)" } else { "" }
            $allFailures.Add("[$suiteName][NEW TEST FAILED] New test did not pass (result=$($tc.Result)): $testName$msgPreview")
        }
    }

    $summaryStats[$suiteName] = [PSCustomObject]@{
        Executed             = $actual.CaseCount
        BaselineMin          = $expMin
        MatchedPassed        = $matchedPassed
        MatchedSkipped       = $matchedSkipped
        MatchedKnownFailures = $matchedKnownFailures
        NewPassed            = $newPassed
    }
}

Write-Host "==========================================================" -ForegroundColor Cyan
Write-Host "       Phase 2 Strict Baseline-Aware Test Gate Report     " -ForegroundColor Cyan
Write-Host "==========================================================" -ForegroundColor Cyan
foreach ($sName in @("EditMode", "PlayMode")) {
    $st = $summaryStats[$sName]
    Write-Host ("{0,-8} | Executed: {1} (min {2}) | BaselinePassed: {3} | Skipped: {4} | KnownFailMatched: {5} | NewPassed: {6}" -f `
        $sName, $st.Executed, $st.BaselineMin, $st.MatchedPassed, $st.MatchedSkipped, $st.MatchedKnownFailures, $st.NewPassed)
}
Write-Host ("Combined | Executed: {0} (min {1})" -f $combinedExecuted, $expectedCombinedMin)

foreach ($w in $allWarnings) {
    Write-Host "  $w" -ForegroundColor Yellow
}

if ($allFailures.Count -gt 0) {
    Write-Host "`n[FAIL] Baseline gate FAILED with $($allFailures.Count) violation(s):" -ForegroundColor Red
    foreach ($f in $allFailures) {
        Write-Host "  - $f" -ForegroundColor Red
    }
    exit 1
}

Write-Host "`n[PASS] Strict baseline-aware test gate PASSED (0 regressions, 0 new failures)." -ForegroundColor Green
exit 0
