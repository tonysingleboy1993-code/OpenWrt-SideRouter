param(
    [string]$OpenWrtArchiveSource = "",
    [switch]$SkipInstaller
)

$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$SrcDir = Join-Path $Root 'src'
$AssetsDir = Join-Path $Root 'assets'
$BuildDir = Join-Path $Root 'build'
$BuildAssetsDir = Join-Path $BuildDir 'assets'
$DistDir = Join-Path $Root 'dist'
$IssPath = Join-Path $Root 'installer\OpenWrt-SideRouter.iss'

$ArchiveName = 'openwrt-24.10.8-x86-64-generic-ext4-combined.img.gz'
$ArchiveUrl = 'https://downloads.openwrt.org/releases/24.10.8/targets/x86/64/openwrt-24.10.8-x86-64-generic-ext4-combined.img.gz'
$ExpectedSha = '23872c64fdb66d0765e0d17f71453a66e7a91e9ecb10606d5f738e6d166e14ae'

New-Item -ItemType Directory -Path $BuildDir, $BuildAssetsDir, $DistDir -Force | Out-Null

# 1. Locate .NET Framework C# 5 compiler
$Csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $Csc)) {
    throw "csc.exe not found at $Csc"
}

# 2. Compile OpenWrtSideRouter.exe
$ExePath = Join-Path $BuildDir 'OpenWrtSideRouter.exe'
$Sources = Get-ChildItem -Path $SrcDir -Filter '*.cs' | Sort-Object Name | ForEach-Object { $_.FullName }
$IcoPath = Join-Path $AssetsDir 'app.ico'
$ManifestPath = Join-Path $SrcDir 'app.manifest'

$CscArgs = @(
    '/nologo',
    '/target:winexe',
    '/optimize+',
    '/platform:x64',
    "/out:$ExePath",
    "/win32icon:$IcoPath",
    "/win32manifest:$ManifestPath",
    '/reference:System.dll',
    '/reference:System.Core.dll',
    '/reference:System.Drawing.dll',
    '/reference:System.Windows.Forms.dll'
) + $Sources

Write-Host 'Compiling OpenWrtSideRouter.exe...' -ForegroundColor Cyan
& $Csc @CscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}
Write-Host "Built: $ExePath ($((Get-Item $ExePath).Length) bytes)" -ForegroundColor Green

# Copy UI assets into build\assets
Copy-Item (Join-Path $AssetsDir 'app-icon.png') (Join-Path $BuildAssetsDir 'app-icon.png') -Force
Copy-Item (Join-Path $AssetsDir 'app.ico') (Join-Path $BuildAssetsDir 'app.ico') -Force

# 3. Stage verified vanilla OpenWrt 24.10.8 image into build\assets
$TargetArchive = Join-Path $BuildAssetsDir $ArchiveName
$NeedDownload = $true

if ($OpenWrtArchiveSource -and (Test-Path $OpenWrtArchiveSource)) {
    $srcHash = (Get-FileHash -Path $OpenWrtArchiveSource -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($srcHash -eq $ExpectedSha) {
        Copy-Item -Path $OpenWrtArchiveSource -Destination $TargetArchive -Force
        Write-Host "Staged verified OpenWrt archive from local source." -ForegroundColor Green
        $NeedDownload = $false
    }
}

if ($NeedDownload -and (Test-Path $TargetArchive)) {
    $curHash = (Get-FileHash -Path $TargetArchive -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($curHash -eq $ExpectedSha) {
        Write-Host "Using existing verified OpenWrt archive in build\assets." -ForegroundColor Green
        $NeedDownload = $false
    }
}

if ($NeedDownload) {
    Write-Host "Downloading official OpenWrt 24.10.8 archive..." -ForegroundColor Cyan
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -Uri $ArchiveUrl -OutFile $TargetArchive -UseBasicParsing
    $dlHash = (Get-FileHash -Path $TargetArchive -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($dlHash -ne $ExpectedSha) {
        Remove-Item $TargetArchive -Force -ErrorAction SilentlyContinue
        throw "Downloaded OpenWrt archive failed SHA256 verification."
    }
    Write-Host "Downloaded and verified SHA256." -ForegroundColor Green
}

# 4. Run automated --self-test
Write-Host 'Running --self-test...' -ForegroundColor Cyan
$TestProc = Start-Process -FilePath $ExePath -ArgumentList '--self-test' -Wait -PassThru -NoNewWindow -RedirectStandardOutput (Join-Path $BuildDir 'selftest.out.txt') -RedirectStandardError (Join-Path $BuildDir 'selftest.err.txt')
Get-Content (Join-Path $BuildDir 'selftest.out.txt')
if (Test-Path (Join-Path $BuildDir 'selftest.err.txt')) {
    $errText = Get-Content (Join-Path $BuildDir 'selftest.err.txt') -Raw
    if ($errText) { Write-Host $errText -ForegroundColor Red }
}
if ($TestProc.ExitCode -ne 0) {
    throw "Self-test failed with exit code $($TestProc.ExitCode)"
}

# 5. Build Inno Setup installer
if (-not $SkipInstaller) {
    $IsccCandidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 7\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe'
    )
    $Iscc = $null
    $cmdIscc = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue
    if ($cmdIscc) { $Iscc = $cmdIscc.Source }
    if (-not $Iscc) {
        foreach ($cand in $IsccCandidates) {
            if ($cand -and (Test-Path $cand)) {
                $Iscc = $cand
                break
            }
        }
    }
    if (-not $Iscc) {
        throw "Inno Setup compiler (ISCC.exe) not found."
    }

    Write-Host "Compiling installer with $Iscc..." -ForegroundColor Cyan
    & $Iscc $IssPath
    if ($LASTEXITCODE -ne 0) {
        throw "Inno Setup compilation failed with exit code $LASTEXITCODE"
    }
    $SetupExe = Join-Path $DistDir 'OpenWrt-SideRouter-Setup.exe'
    if (Test-Path $SetupExe) {
        Write-Host "Built installer: $SetupExe ($((Get-Item $SetupExe).Length) bytes)" -ForegroundColor Green
    }
}

Write-Host 'Build completed successfully.' -ForegroundColor Green
