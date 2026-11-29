<#
    package-agent.ps1 - build the Homelab Control agent: its Windows setup and its QNAP NAS bundle.

      powershell -File package-agent.ps1                   the version in VERSION
      powershell -File package-agent.ps1 -Version 1.2.0    another one (publish.ps1 passes it)
      ... -OutDir <dir>                                    somewhere other than Releases\
      ... -SkipTests                                       not the tests first (a quick local try)
      ... -Only windows|qnap                               one of the two
      ... -AllowOutdatedRuntime                            package with an SDK whose runtime has a known
                                                           vulnerability (a local try only: see tools\runtime-check.ps1)

    Writes under OutDir (Releases\ by default, gitignored):

      HomelabCtl-Agent-X.Y.Z-setup.exe        Windows: a self-contained HomelabCtl.Agent.exe (no .NET to install:
                                              it runs as a service at boot, and must not depend on a runtime
                                              someone might remove), compiled into a setup by Inno Setup 6 from
                                              installer\HomelabCtl.Agent.iss.
      HomelabCtl-Agent-X.Y.Z-qnap-arm64.tar.gz
                                              QNAP NAS (QTS, ARM64): the agent for linux-musl-arm64, its loader
                                              set to /tmp/.hlc/ld (tools\set-interpreter.cs), Alpine's musl loader,
                                              C++ runtime and OpenSSL in lib\ (QTS's glibc 2.23 is too old for
                                              .NET 10), and agent\qnap's scripts. On the NAS:
                                                tar -xzf HomelabCtl-Agent-X.Y.Z-qnap-arm64.tar.gz
                                                sudo sh homelab-ctl-agent/install.sh

    ALPINE'S PACKAGES are pinned below by version and SHA-256, downloaded once into .cache\alpine (gitignored).
    Alpine's mirrors keep only the latest revision of each package: when one is gone, the script says so; take
    the new version from https://dl-cdn.alpinelinux.org/alpine/v3.22/main/aarch64/ and its SHA-256, and try the
    bundle on the NAS before releasing it.

    NEEDS the .NET SDK and Inno Setup 6 (winget install JRSoftware.InnoSetup) for Windows; tar.exe (Windows 10
    and later have it) for the NAS bundle.

    This file is read by Windows PowerShell 5.1 in the ANSI codepage: keep it ASCII.
#>
[CmdletBinding()]
param(
    [string] $Version = '',
    [string] $OutDir  = 'Releases',
    [switch] $SkipTests,
    [ValidateSet('', 'windows', 'qnap')] [string] $Only = '',
    [switch] $AllowOutdatedRuntime
)

$ErrorActionPreference = 'Stop'
$RepoRoot = (Resolve-Path -LiteralPath $PSScriptRoot).Path
$Agent    = Join-Path $RepoRoot 'src\HomelabCtl.Agent\HomelabCtl.Agent.csproj'

$AlpineMirror = 'https://dl-cdn.alpinelinux.org/alpine/v3.22/main/aarch64'
$AlpinePackages = [ordered]@{
    'musl-1.2.5-r13.apk'       = 'd616c430bcbe0bf452b7f6ea2669f2cad14e85644a7599f4f495115d021742ef'
    'libgcc-14.2.0-r6.apk'     = 'ba1835eec3ad8a120efd3d5020e561d53553a0513763a08f509e3ce6d4baa9ca'
    'libstdc++-14.2.0-r6.apk'  = '0d2f054057a4f932e985a129eccb79908b40964185139a0a609aed3032aba064'
    'libssl3-3.5.9-r2.apk'     = '7c8f76f087ef0cd74c15c1f64d575fd4e28e05c5db3a6343859b9d098676cb2d'
    'libcrypto3-3.5.9-r2.apk'  = '36392036421de3d71fc815ed771e9c2291bc45c7a336e9651e9dd87d408dee99'
}
# What the agent needs of them: the file in the package -> its name in lib\.
$AlpineLibraries = [ordered]@{
    'lib/ld-musl-aarch64.so.1'   = 'ld-musl-aarch64.so.1'
    'usr/lib/libgcc_s.so.1'      = 'libgcc_s.so.1'
    'usr/lib/libstdc++.so.6.0.33' = 'libstdc++.so.6'
    'usr/lib/libssl.so.3'        = 'libssl.so.3'
    'usr/lib/libcrypto.so.3'     = 'libcrypto.so.3'
}
$Loader = '/tmp/.hlc/ld'

function Invoke-Checked([string]$what, [scriptblock]$command) {
    & $command
    if ($LASTEXITCODE -ne 0) { throw "$what failed ($LASTEXITCODE)" }
}

# ---- the version -----------------------------------------------------------
if (-not $Version) { $Version = (Get-Content -LiteralPath (Join-Path $RepoRoot 'VERSION') -TotalCount 1).Trim() }
$Version = $Version -replace '^v', ''
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "version '$Version' is not X.Y.Z" }
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'the .NET SDK (dotnet) is not installed' }
. (Join-Path $RepoRoot 'tools\runtime-check.ps1')
Assert-PatchedRuntime $Agent -allowOutdated:$AllowOutdatedRuntime

if (-not [IO.Path]::IsPathRooted($OutDir)) { $OutDir = Join-Path $RepoRoot $OutDir }
$OutDir = [IO.Path]::GetFullPath($OutDir)
if ($OutDir.TrimEnd('\') -eq $RepoRoot.TrimEnd('\')) { throw 'OutDir must not be the repository root' }
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null

$dirty = @(git -C $RepoRoot status --porcelain)
if ($dirty) { Write-Warning "packaging what is not committed:`n$($dirty -join "`n")" }

# ---- does it work ----------------------------------------------------------
if (-not $SkipTests) {
    Write-Host '--- Testing the agent and Core ---'
    Invoke-Checked 'dotnet test' {
        dotnet test (Join-Path $RepoRoot 'tests\HomelabCtl.Tests') --configuration Release --nologo -p:Version=$Version
    }
}

# ---- Windows ---------------------------------------------------------------
if ($Only -ne 'qnap') {
    . (Join-Path $RepoRoot 'tools\inno.ps1')
    $Iscc = Find-Iscc

    $publish = Join-Path $OutDir ".publish-agent-win-$Version"
    if (Test-Path -LiteralPath $publish) { Remove-Item -LiteralPath $publish -Recurse -Force }
    Write-Host "--- Building HomelabCtl.Agent.exe $Version (win-x64) ---"
    Invoke-Checked 'dotnet publish (win-x64)' {
        dotnet publish $Agent --configuration Release --runtime win-x64 --self-contained true -p:PublishSingleFile=true `
            -p:PublishTrimmed=true -p:DebugType=None -p:Version=$Version --output $publish --nologo
    }
    $exe = Join-Path $publish 'HomelabCtl.Agent.exe'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'dotnet publish did not produce HomelabCtl.Agent.exe' }
    $extra = @(Get-ChildItem -LiteralPath $publish -File | Where-Object { $_.Name -ne 'HomelabCtl.Agent.exe' })
    if ($extra) { throw "dotnet publish produced more than the single exe ($($extra.Name -join ', '))" }

    $name  = "HomelabCtl-Agent-$Version-setup"
    $setup = Join-Path $OutDir "$name.exe"
    Write-Host "--- Compiling $name.exe ---"
    if (Test-Path -LiteralPath $setup) { Remove-Item -LiteralPath $setup -Force }
    Invoke-Checked 'ISCC (agent)' {
        & $Iscc /Q "/DVersion=$Version" "/DAgentExe=$exe" "/O$OutDir" (Join-Path $RepoRoot 'installer\HomelabCtl.Agent.iss')
    }
    Remove-Item -LiteralPath $publish -Recurse -Force
    if (-not (Test-Path -LiteralPath $setup -PathType Leaf)) { throw "ISCC did not write $setup" }
    Write-Host "  $setup"
    Write-Host "  sha256 $((Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant())"
}

# ---- QNAP NAS --------------------------------------------------------------
if ($Only -ne 'windows') {
    $tar = Join-Path $env:SystemRoot 'System32\tar.exe'
    if (-not (Test-Path -LiteralPath $tar)) { throw "tar.exe is missing ($tar)" }

    # Alpine's runtime, checked against the pins.
    $cache = Join-Path $RepoRoot '.cache\alpine'
    New-Item -ItemType Directory -Path $cache -Force | Out-Null
    $unpacked = Join-Path $cache 'root'
    if (Test-Path -LiteralPath $unpacked) { Remove-Item -LiteralPath $unpacked -Recurse -Force }
    New-Item -ItemType Directory -Path $unpacked -Force | Out-Null
    foreach ($package in $AlpinePackages.Keys) {
        $file = Join-Path $cache $package
        if (-not (Test-Path -LiteralPath $file)) {
            Write-Host "--- Downloading $package ---"
            try {
                [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
                Invoke-WebRequest -Uri "$AlpineMirror/$package" -OutFile $file -UseBasicParsing
            } catch {
                if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force }
                throw "Can't download $package from $AlpineMirror (Alpine keeps only the latest revision: update the pins at the top of this script): $($_.Exception.Message)"
            }
        }
        $sha = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($sha -ne $AlpinePackages[$package]) {
            Remove-Item -LiteralPath $file -Force
            throw "$package has SHA-256 $sha, not the pinned $($AlpinePackages[$package])"
        }
        # An .apk is gzip members in a row (signature, control, data): tar reads them as one archive.
        Invoke-Checked "tar ($package)" { & $tar -xzf $file -C $unpacked 2>$null }
    }

    $publish = Join-Path $OutDir ".publish-agent-qnap-$Version"
    if (Test-Path -LiteralPath $publish) { Remove-Item -LiteralPath $publish -Recurse -Force }
    Write-Host "--- Building HomelabCtl.Agent $Version (linux-musl-arm64) ---"
    Invoke-Checked 'dotnet publish (linux-musl-arm64)' {
        dotnet publish $Agent --configuration Release --runtime linux-musl-arm64 --self-contained true -p:PublishSingleFile=true `
            -p:PublishTrimmed=true -p:DebugType=None -p:Version=$Version --output $publish --nologo
    }
    $elf = Join-Path $publish 'HomelabCtl.Agent'
    if (-not (Test-Path -LiteralPath $elf -PathType Leaf)) { throw 'dotnet publish did not produce HomelabCtl.Agent' }
    $extra = @(Get-ChildItem -LiteralPath $publish -File | Where-Object { $_.Name -ne 'HomelabCtl.Agent' })
    if ($extra) { throw "dotnet publish produced more than the single executable ($($extra.Name -join ', '))" }
    Invoke-Checked 'set-interpreter' { dotnet run (Join-Path $RepoRoot 'tools\set-interpreter.cs') -- $elf $Loader }

    $stage = Join-Path $OutDir ".stage-agent-qnap-$Version"
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
    $bundle = Join-Path $stage 'homelab-ctl-agent'
    New-Item -ItemType Directory -Path (Join-Path $bundle 'lib') -Force | Out-Null
    Copy-Item -LiteralPath $elf -Destination $bundle
    foreach ($script in 'hlc-agent.sh', 'install.sh', 'uninstall.sh') {
        $text = [IO.File]::ReadAllText((Join-Path $RepoRoot "agent\qnap\$script")) -replace "`r`n", "`n"
        [IO.File]::WriteAllText((Join-Path $bundle $script), $text, (New-Object Text.UTF8Encoding $false))
    }
    foreach ($library in $AlpineLibraries.Keys) {
        $from = Join-Path $unpacked $library
        if (-not (Test-Path -LiteralPath $from -PathType Leaf)) { throw "Alpine's packages have no $library" }
        Copy-Item -LiteralPath $from -Destination (Join-Path $bundle "lib\$($AlpineLibraries[$library])")
    }
    Copy-Item -LiteralPath (Join-Path $RepoRoot 'agent\qnap\THIRD-PARTY.txt') -Destination $bundle
    Set-Content -LiteralPath (Join-Path $bundle 'VERSION') -Value $Version -Encoding ASCII

    $archive = Join-Path $OutDir "HomelabCtl-Agent-$Version-qnap-arm64.tar.gz"
    if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force }
    Write-Host "--- Packing $(Split-Path $archive -Leaf) ---"
    Invoke-Checked 'tar (bundle)' { & $tar -czf $archive -C $stage 'homelab-ctl-agent' }
    Remove-Item -LiteralPath $stage, $publish -Recurse -Force
    Write-Host "  $archive"
    Write-Host "  sha256 $((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant())"
}

Write-Host "`nPackaged the Homelab Control agent $Version"
