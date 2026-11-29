<#
    inno.ps1 - Find-Iscc: the Inno Setup 6 compiler, on PATH or where its installer put it (per user or for
    everyone). Dot-sourced by package.ps1 and package-agent.ps1.

    This file is read by Windows PowerShell 5.1 in the ANSI codepage: keep it ASCII.
#>

function Find-Iscc() {
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $keys = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1',
            'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1',
            'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1'
    foreach ($key in $keys) {
        $dir = (Get-ItemProperty -Path $key -ErrorAction SilentlyContinue).InstallLocation
        if ($dir -and (Test-Path -LiteralPath (Join-Path $dir 'ISCC.exe'))) { return (Join-Path $dir 'ISCC.exe') }
    }
    throw 'Inno Setup 6 is not installed - winget install JRSoftware.InnoSetup'
}
