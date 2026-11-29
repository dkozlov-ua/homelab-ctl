<#
    runtime-check.ps1 - Assert-PatchedRuntime: refuse to package with a .NET SDK whose runtime has a known
    vulnerability. Dot-sourced by the package scripts.

    The agent's setup and NAS bundle and the Android APK carry the runtime the SDK that builds them ships
    (BundledNETCoreAppPackageVersion), so a release built on an outdated SDK ships an outdated runtime. Raise
    $MinimumRuntime with each .NET security release; update the SDK with
      winget upgrade Microsoft.DotNet.SDK.10
    and the Android workload with
      dotnet workload update

    This file is read by Windows PowerShell 5.1 in the ANSI codepage: keep it ASCII.
#>

# 10.0.14 fixed CVE-2026-111497 (.NET Brotli decoder out-of-bounds write).
$MinimumRuntime = [version] '10.0.14'

function Assert-PatchedRuntime([string] $project, [switch] $allowOutdated) {
    $bundled = (dotnet msbuild $project -getProperty:BundledNETCoreAppPackageVersion).Trim()
    if ([version] $bundled -ge $MinimumRuntime) { return }
    $message = "the .NET SDK ($(dotnet --version)) ships runtime $bundled, older than $MinimumRuntime, which fixed a security " +
        "vulnerability: update it (winget upgrade Microsoft.DotNet.SDK.10; for Android also dotnet workload update)"
    if ($allowOutdated) { Write-Warning "$message - packaging anyway (-AllowOutdatedRuntime): don't release this" }
    else { throw $message }
}
