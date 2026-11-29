<#
    uncovered.ps1 - what the last test run's coverage report leaves uncovered.

      powershell -File tools\uncovered.ps1 tests\HomelabCtl.Tests\TestResults\coverage.cobertura.xml

    Lists each line that never ran, and each line with a branch that never went one of its ways, as
    file:line (with the branch counts), so that the 100 % coverage the tests require is easy to restore.

    This file is read by Windows PowerShell 5.1 in the ANSI codepage: keep it ASCII.
#>
param([Parameter(Mandatory)] [string] $Report)

[xml] $xml = Get-Content -LiteralPath $Report -Raw
$root = $xml.coverage.sources.source | Select-Object -First 1
$seen = @{}
foreach ($class in $xml.coverage.packages.package.classes.class) {
    foreach ($line in $class.lines.line) {
        $file = $class.filename
        $key = "$file`:$($line.number)"
        if ($seen.ContainsKey($key)) { continue }
        if ([int]$line.hits -eq 0) {
            $seen[$key] = 1
            "{0}:{1}  never ran" -f $file, $line.number
        } elseif ($line.branch -eq 'True' -and $line.'condition-coverage' -notmatch '^100%') {
            $seen[$key] = 1
            "{0}:{1}  branches {2}" -f $file, $line.number, $line.'condition-coverage'
        }
    }
}
