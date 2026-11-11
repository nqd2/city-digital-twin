<#
.SYNOPSIS
    Unity Batchmode Test Runner and CI Harness.
    Executes Unity EditMode and/or PlayMode tests in batchmode and parses NUnit XML results.

.DESCRIPTION
    Runs Unity Test Framework tests via batchmode command line, tracks execution time,
    enforces timeouts, parses NUnit3 XML test results, displays test failure details,
    and returns appropriate exit codes (0 for success, non-zero for failure).

.PARAMETER ProjectPath
    Path to the Unity project root (contains Assets, Packages, ProjectSettings).
    Defaults to './UnityProject' relative to repository root.

.PARAMETER TestPlatform
    The test platform to run: 'EditMode', 'PlayMode', or 'Both'. Default is 'EditMode'.

.PARAMETER UnityPath
    Path to Unity.exe. If omitted, auto-discovers Unity 6000.3.x or Unity 2022.3.x.

.PARAMETER TestCategory
    Optional category names to filter tests by (e.g. 'Smoke', 'Regression').

.PARAMETER TestFilter
    Optional test names or regex patterns to filter tests by.

.PARAMETER ResultsDir
    Directory where XML test result files will be saved. Default is 'TestResults'.

.PARAMETER LogDir
    Directory where Unity execution log files will be saved. Default is 'TestResults/Logs'.

.PARAMETER TimeoutSeconds
    Maximum duration in seconds before terminating Unity process. Default is 600s.

.PARAMETER FailFast
    Stop immediately after the first failed test platform when running 'Both'.

.PARAMETER DryRun
    Validates configuration and prints the command line without launching Unity.

.PARAMETER NoExit
    Do not terminate the host PowerShell session with exit code (returns PSObject instead).

.EXAMPLE
    .\scripts\run-tests.ps1 -TestPlatform EditMode

.EXAMPLE
    .\scripts\run-tests.ps1 -TestPlatform Both -ResultsDir "artifacts/test-results"
#>

[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string]$ProjectPath,

    [Parameter(Position = 1)]
    [ValidateSet("EditMode", "PlayMode", "Both")]
    [string]$TestPlatform = "EditMode",

    [Parameter()]
    [string]$UnityPath,

    [Parameter()]
    [string[]]$TestCategory,

    [Parameter()]
    [string[]]$TestFilter,

    [Parameter()]
    [string]$ResultsDir = "TestResults",

    [Parameter()]
    [string]$LogDir = "TestResults/Logs",

    [Parameter()]
    [int]$TimeoutSeconds = 600,

    [Parameter()]
    [switch]$FailFast,

    [Parameter()]
    [switch]$DryRun,

    [Parameter()]
    [switch]$NoExit
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Write-HostColor([string]$text, [string]$color = "White") {
    Write-Host $text -ForegroundColor $color
}

function Find-UnityEditor {
    [CmdletBinding()]
    param([string]$RequestedPath)

    if ($RequestedPath -and (Test-Path $RequestedPath)) {
        return (Resolve-Path $RequestedPath).Path
    }

    if ($env:UNITY_PATH -and (Test-Path $env:UNITY_PATH)) {
        Write-Verbose "Using UNITY_PATH environment variable: $env:UNITY_PATH"
        return (Resolve-Path $env:UNITY_PATH).Path
    }

    # Search common Unity Hub paths, prioritizing target Unity 6 (6000.3.x), then 2022.3 LTS
    $searchRoots = @(
        "C:\Program Files\Unity\Hub\Editor",
        "C:\Program Files\Unity\Editor",
        "${env:ProgramFiles}\Unity\Hub\Editor",
        "${env:LOCALAPPDATA}\Programs\Unity\Hub\Editor"
    )

    $candidates = @()
    foreach ($root in $searchRoots) {
        if (Test-Path $root) {
            $found = Get-ChildItem -Path $root -Filter "Unity.exe" -Recurse -Depth 3 -ErrorAction SilentlyContinue |
                Select-Object -ExpandProperty FullName
            if ($found) {
                $candidates += $found
            }
        }
    }

    if ($candidates.Count -eq 0) {
        throw "Unity.exe was not found. Please install Unity Hub / Unity Editor or specify -UnityPath / `$env:UNITY_PATH."
    }

    # Prioritize 6000.3.x, then other 6000.x, then 2022.3.x
    $preferred = $candidates | Where-Object { $_ -match "6000\.3\." } | Select-Object -First 1
    if (-not $preferred) {
        $preferred = $candidates | Where-Object { $_ -match "6000\." } | Select-Object -First 1
    }
    if (-not $preferred) {
        $preferred = $candidates | Where-Object { $_ -match "2022\.3\." } | Select-Object -First 1
    }
    if (-not $preferred) {
        $preferred = $candidates | Select-Object -First 1
    }

    return $preferred
}

function Parse-NUnitResults {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$XmlPath
    )

    if (-not (Test-Path $XmlPath)) {
        return @{
            Success = $false
            Error = "Results XML file not found at: $XmlPath"
            Total = 0; Passed = 0; Failed = 0; Inconclusive = 0; Skipped = 0; Duration = 0
            Failures = @()
            PassedTests = @()
        }
    }

    try {
        [xml]$doc = Get-Content -Path $XmlPath -Raw -Encoding UTF8
    } catch {
        return @{
            Success = $false
            Error = "Failed to parse XML: $($_.Exception.Message)"
            Total = 0; Passed = 0; Failed = 0; Inconclusive = 0; Skipped = 0; Duration = 0
            Failures = @()
            PassedTests = @()
        }
    }

    $testRun = $doc.SelectSingleNode("//test-run")
    if (-not $testRun) {
        return @{
            Success = $false
            Error = "No <test-run> root element in XML."
            Total = 0; Passed = 0; Failed = 0; Inconclusive = 0; Skipped = 0; Duration = 0
            Failures = @()
            PassedTests = @()
        }
    }

    $total = [int]($testRun.GetAttribute("total") -as [int])
    $passed = [int]($testRun.GetAttribute("passed") -as [int])
    $failed = [int]($testRun.GetAttribute("failed") -as [int])
    $inconclusive = [int]($testRun.GetAttribute("inconclusive") -as [int])
    $skipped = [int]($testRun.GetAttribute("skipped") -as [int])
    $duration = [double]($testRun.GetAttribute("duration") -as [double])

    $failures = @()
    $failedNodes = $doc.SelectNodes("//test-case[@result='Failed']")
    if ($failedNodes) {
        foreach ($node in $failedNodes) {
            $msgNode = $node.SelectSingleNode(".//failure/message")
            $stackNode = $node.SelectSingleNode(".//failure/stack-trace")
            $failures += [PSCustomObject]@{
                TestName   = $node.GetAttribute("fullname")
                MethodName = $node.GetAttribute("name")
                Duration   = $node.GetAttribute("duration")
                Message    = if ($msgNode) { $msgNode.InnerText.Trim() } else { "No failure message" }
                StackTrace = if ($stackNode) { $stackNode.InnerText.Trim() } else { "" }
            }
        }
    }

    $passedTests = @()
    $passedNodes = $doc.SelectNodes("//test-case[@result='Passed']")
    if ($passedNodes) {
        foreach ($node in $passedNodes) {
            $passedTests += [PSCustomObject]@{
                TestName = $node.GetAttribute("fullname")
                Duration = $node.GetAttribute("duration")
            }
        }
    }

    return @{
        Success      = ($failed -eq 0 -and $total -gt 0)
        Total        = $total
        Passed       = $passed
        Failed       = $failed
        Inconclusive = $inconclusive
        Skipped      = $skipped
        Duration     = $duration
        Failures     = $failures
        PassedTests  = $passedTests
        RawRun       = $testRun
    }
}

# ----------------- MAIN SCRIPT EXECUTION -----------------

$repoRoot = (Resolve-Path "$PSScriptRoot/..").Path

# Resolve project path
if (-not $ProjectPath) {
    $ProjectPath = Join-Path $repoRoot "UnityProject"
}
if (-not [System.IO.Path]::IsPathRooted($ProjectPath)) {
    $ProjectPath = Join-Path $repoRoot $ProjectPath
}

Write-HostColor "==========================================================" "Cyan"
Write-HostColor "           OSM2Unity x OSMTrafficSim Test Harness         " "Cyan"
Write-HostColor "==========================================================" "Cyan"
Write-HostColor "Repository Root : $repoRoot" "Gray"
Write-HostColor "Unity Project   : $ProjectPath" "Gray"
Write-HostColor "Target Platform : $TestPlatform" "Gray"

# Check project directory existence
if (-not (Test-Path $ProjectPath)) {
    Write-HostColor "[WARN] Project directory not found at '$ProjectPath'." "Yellow"
    Write-HostColor "[WARN] If UnityProject skeleton is still being bootstrapped by Agent A, please wait or check path." "Yellow"
    if ($DryRun) {
        Write-HostColor "[INFO] Continuing in DryRun mode..." "Cyan"
    } else {
        if ($NoExit) {
            return [PSCustomObject]@{ ExitCode = 1; Error = "ProjectPath does not exist: $ProjectPath" }
        } else {
            exit 1
        }
    }
}

# Resolve Unity executable
try {
    $resolvedUnity = Find-UnityEditor -RequestedPath $UnityPath
    Write-HostColor "Unity Executable: $resolvedUnity" "Green"
} catch {
    Write-HostColor "[ERROR] $($_.Exception.Message)" "Red"
    if ($NoExit) {
        return [PSCustomObject]@{ ExitCode = 1; Error = $_.Exception.Message }
    } else {
        exit 1
    }
}

# Ensure result and log directories exist
$resolvedResultsDir = if ([System.IO.Path]::IsPathRooted($ResultsDir)) { $ResultsDir } else { Join-Path $repoRoot $ResultsDir }
$resolvedLogDir = if ([System.IO.Path]::IsPathRooted($LogDir)) { $LogDir } else { Join-Path $repoRoot $LogDir }

if (-not (Test-Path $resolvedResultsDir)) {
    New-Item -ItemType Directory -Path $resolvedResultsDir -Force | Out-Null
}
if (-not (Test-Path $resolvedLogDir)) {
    New-Item -ItemType Directory -Path $resolvedLogDir -Force | Out-Null
}

$platformsToRun = if ($TestPlatform -eq "Both") { @("EditMode", "PlayMode") } else { @($TestPlatform) }
$runResults = @()
$overallSuccess = $true

foreach ($platform in $platformsToRun) {
    $timestamp = Get-Date -Format "yyyyMMdd-HHmmss"
    $xmlResultFile = Join-Path $resolvedResultsDir "results-$platform.xml"
    $logFile = Join-Path $resolvedLogDir "unity-$platform-$timestamp.log"

    Write-HostColor "`n----------------------------------------------------------" "Magenta"
    Write-HostColor " Executing $platform Tests" "Magenta"
    Write-HostColor " Results XML: $xmlResultFile" "Gray"
    Write-HostColor " Log File   : $logFile" "Gray"
    Write-HostColor "----------------------------------------------------------" "Magenta"

    # Build argument list
    $argList = @(
        "-batchmode",
        "-runTests",
        "-projectPath", "`"$ProjectPath`"",
        "-testPlatform", $platform,
        "-testResults", "`"$xmlResultFile`"",
        "-logfile", "`"$logFile`""
    )

    if ($TestCategory -and $TestCategory.Count -gt 0) {
        $argList += "-testCategory"
        $argList += ($TestCategory -join ";")
    }

    if ($TestFilter -and $TestFilter.Count -gt 0) {
        $argList += "-testFilter"
        $argList += ($TestFilter -join ";")
    }

    $cmdString = "& `"$resolvedUnity`" " + ($argList -join " ")
    Write-HostColor "Command: $cmdString" "DarkGray"

    if ($DryRun) {
        Write-HostColor "[DryRun] Skipped execution." "Yellow"
        $runResults += [PSCustomObject]@{
            Platform = $platform
            ExitCode = 0
            Success  = $true
            Duration = 0
            Result   = "DryRun"
            Parsed   = $null
        }
        continue
    }

    # Delete previous result file to prevent reading stale output
    if (Test-Path $xmlResultFile) {
        Remove-Item -Path $xmlResultFile -Force
    }

    # Launch Unity Process
    $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
    $pinfo = New-Object System.Diagnostics.ProcessStartInfo
    $pinfo.FileName = $resolvedUnity
    $pinfo.Arguments = $argList -join " "
    $pinfo.UseShellExecute = $false
    $pinfo.CreateNoWindow = $true

    $proc = [System.Diagnostics.Process]::Start($pinfo)
    $completed = $proc.WaitForExit($TimeoutSeconds * 1000)

    $stopwatch.Stop()
    $elapsedSeconds = [math]::Round($stopwatch.Elapsed.TotalSeconds, 2)

    if (-not $completed) {
        Write-HostColor "[ERROR] Unity test run timed out after $TimeoutSeconds seconds! Terminating process..." "Red"
        try { $proc.Kill() } catch {}
        $overallSuccess = $false
        $runResults += [PSCustomObject]@{
            Platform = $platform
            ExitCode = -1
            Result   = "TimedOut"
            Duration = $elapsedSeconds
            Parsed   = $null
        }
        if ($FailFast) { break }
        continue
    }

    $unityExitCode = $proc.ExitCode
    Write-HostColor "Process completed in ${elapsedSeconds}s with exit code: $unityExitCode" "Gray"

    # Parse XML results
    $parsed = Parse-NUnitResults -XmlPath $xmlResultFile

    if ($parsed.Total -eq 0 -and (-not $parsed.Success)) {
        Write-HostColor "[WARN] No tests found or test execution failed before completing test suite." "Yellow"
        if ($parsed.Error) {
            Write-HostColor "Parser Note: $($parsed.Error)" "Yellow"
        }
        # If exit code was non-zero, it indicates compilation failure or crash
        if ($unityExitCode -ne 0) {
            Write-HostColor "[ERROR] Unity exited with non-zero code ($unityExitCode). Check log file for compiler or runtime errors:" "Red"
            Write-HostColor "Log path: $logFile" "Red"
            $overallSuccess = $false
        }
    } else {
        # Format summary
        Write-Host ""
        Write-HostColor "=== $platform Test Results Summary ===" "Cyan"
        Write-Host "Total Tests: $($parsed.Total)  |  Passed: $($parsed.Passed)  |  Failed: $($parsed.Failed)  |  Skipped: $($parsed.Skipped)  |  Duration: $($parsed.Duration)s"

        if ($parsed.Passed -gt 0) {
            Write-HostColor "[PASS] $($parsed.Passed) test(s) succeeded." "Green"
        }

        if ($parsed.Failed -gt 0) {
            $overallSuccess = $false
            Write-HostColor "[FAIL] $($parsed.Failed) test(s) FAILED:" "Red"
            foreach ($fail in $parsed.Failures) {
                Write-HostColor "  - $($fail.TestName) ($($fail.Duration)s)" "Red"
                Write-HostColor "    Message: $($fail.Message)" "DarkRed"
                if ($fail.StackTrace) {
                    Write-HostColor "    Stack: $($fail.StackTrace.Split("`n")[0])" "DarkGray"
                }
            }
        }
    }

    $runResults += [PSCustomObject]@{
        Platform = $platform
        ExitCode = $unityExitCode
        Success  = ($parsed.Success -and $unityExitCode -eq 0)
        Duration = $elapsedSeconds
        Parsed   = $parsed
    }

    if ($FailFast -and (-not $overallSuccess)) {
        Write-HostColor "[FailFast] Stopping further test execution due to failure." "Yellow"
        break
    }
}

Write-HostColor "`n==========================================================" "Cyan"
Write-HostColor "                  Final Test Run Summary                  " "Cyan"
Write-HostColor "==========================================================" "Cyan"

foreach ($res in $runResults) {
    $statusColor = if ($res.Success) { "Green" } else { "Red" }
    $statusText = if ($res.Success) { "PASSED" } else { "FAILED" }
    Write-HostColor "[$statusText] $($res.Platform): ExitCode $($res.ExitCode), Time: $($res.Duration)s" $statusColor
}

$finalExitCode = if ($overallSuccess) { 0 } else { 1 }
Write-HostColor "`nExit Code: $finalExitCode" $(if ($overallSuccess) { "Green" } else { "Red" })

if ($NoExit) {
    return [PSCustomObject]@{
        Success    = $overallSuccess
        ExitCode   = $finalExitCode
        RunResults = $runResults
    }
} else {
    exit $finalExitCode
}
