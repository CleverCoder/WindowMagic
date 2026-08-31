<#
.SYNOPSIS
    Builds WindowMagic from this repo and installs it over the copy that runs at login.

.DESCRIPTION
    Three modes, matching three different iteration speeds:

      Xcopy      Fast dev loop. Publishes, stops the running WindowMagic, copies the
                 published files over the existing install folder, restarts it.
                 Leaves the MSI and the Run key alone. Needs elevation because the
                 install folder lives under Program Files.

      Msi        Full path. Publishes, builds the WiX MSI, then installs it with
                 msiexec. Use this when you want the installed product version and
                 Add/Remove Programs entry to match the build.

      DevRunKey  Points the HKCU Run key at a build directory inside this repo instead
                 of the Program Files copy, so login starts your dev build directly.
                 No elevation needed. Use -Revert to put the old value back.

    The script never guesses the install location - it reads it from the HKCU Run key,
    falling back to the Uninstall registry entry.

.PARAMETER Mode
    Xcopy, Msi, or DevRunKey. Default Xcopy.

.PARAMETER Configuration
    Debug or Release. Default Release. Debug is only meaningful with DevRunKey or Xcopy.

.PARAMETER Revert
    DevRunKey mode only. Restores the Run key value saved by a previous DevRunKey run.

.PARAMETER NoBuild
    Skip the build/publish step and use whatever is already in Source\publish\win-x64-fd.

.PARAMETER Force
    Stop the running WindowMagic process without prompting.

.EXAMPLE
    # Fast loop: rebuild and drop it over the installed copy (run elevated)
    .\Scripts\Install-LocalBuild.ps1 -Mode Xcopy -Force

.EXAMPLE
    # Rebuild the MSI and install it (run elevated)
    .\Scripts\Install-LocalBuild.ps1 -Mode Msi

.EXAMPLE
    # Start a Debug build at login instead of the installed one
    .\Scripts\Install-LocalBuild.ps1 -Mode DevRunKey -Configuration Debug

.EXAMPLE
    # Put the Run key back the way it was
    .\Scripts\Install-LocalBuild.ps1 -Mode DevRunKey -Revert
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [ValidateSet('Xcopy', 'Msi', 'DevRunKey')]
    [string] $Mode = 'Xcopy',

    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release',

    [switch] $Revert,
    [switch] $NoBuild,
    [switch] $Force
)

$ErrorActionPreference = 'Stop'

# ---------------------------------------------------------------- paths & consts

$RepoRoot   = Split-Path -Parent $PSScriptRoot
$SourceDir  = Join-Path $RepoRoot 'Source'
$Solution   = Join-Path $SourceDir 'WindowMagic.sln'
$ShellProj  = Join-Path $SourceDir 'WindowMagic.SystrayShell\WindowMagic.SystrayShell.csproj'
$WixProj    = Join-Path $SourceDir 'WindowMagic.Installer\WindowMagic.Installer.wixproj'
$PublishDir = Join-Path $SourceDir 'publish\win-x64-fd'
$MsiPath    = Join-Path $SourceDir 'WindowMagic.Installer\bin\Release\WindowMagicSetup.msi'

$RunKeyPath   = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$RunKeyName   = 'WindowMagic'
$BackupKey    = 'HKCU:\Software\WindowMagic'
$BackupName   = 'RunKeyBackup'
$ProcessName  = 'WindowMagic'

function Write-Step   { param([string] $m) Write-Host "==> $m" -ForegroundColor Cyan }
function Write-Note   { param([string] $m) Write-Host "    $m" -ForegroundColor DarkGray }
function Write-Ok     { param([string] $m) Write-Host "    $m" -ForegroundColor Green }
function Write-Warn2  { param([string] $m) Write-Host "    $m" -ForegroundColor Yellow }

function Test-Elevated {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    return (New-Object Security.Principal.WindowsPrincipal $id).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-InstalledExePath {
    # Preferred source of truth: whatever actually starts at login.
    $run = Get-ItemProperty -Path $RunKeyPath -Name $RunKeyName -ErrorAction SilentlyContinue
    if ($run -and $run.$RunKeyName) {
        $candidate = $run.$RunKeyName.Trim('"')
        if ($candidate -and (Test-Path $candidate)) { return $candidate }
    }

    # Fallback: the MSI's Uninstall entry.
    $roots = @(
        'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall'
    )
    foreach ($root in $roots) {
        if (-not (Test-Path $root)) { continue }
        foreach ($sub in Get-ChildItem $root -ErrorAction SilentlyContinue) {
            $p = Get-ItemProperty $sub.PSPath -ErrorAction SilentlyContinue
            if ($p.DisplayName -like '*WindowMagic*' -and $p.InstallLocation) {
                $exe = Join-Path $p.InstallLocation 'WindowMagic.exe'
                if (Test-Path $exe) { return $exe }
            }
        }
    }
    return $null
}

function Stop-WindowMagic {
    $procs = @(Get-Process -Name $ProcessName -ErrorAction SilentlyContinue)
    if ($procs.Count -eq 0) {
        Write-Note 'WindowMagic is not running.'
        return $false
    }

    foreach ($p in $procs) {
        Write-Note ("Running: PID {0}  {1}" -f $p.Id, $p.Path)
    }

    if (-not $Force) {
        $answer = Read-Host 'Stop the running WindowMagic? [y/N]'
        if ($answer -notmatch '^[Yy]') {
            throw 'Aborted - WindowMagic is still running and its files are locked.'
        }
    }

    if ($PSCmdlet.ShouldProcess('WindowMagic', 'Stop process')) {
        $procs | Stop-Process -Force
        Start-Sleep -Milliseconds 700
        Write-Ok 'Stopped.'
    }
    return $true
}

function Invoke-Publish {
    if ($NoBuild) {
        Write-Step 'Skipping build (-NoBuild)'
        if (-not (Test-Path (Join-Path $PublishDir 'WindowMagic.exe'))) {
            throw "No existing publish output at $PublishDir"
        }
        return
    }

    Write-Step "Publishing ($Configuration, win-x64, framework-dependent)"
    & dotnet publish $ShellProj `
        --configuration $Configuration `
        --runtime win-x64 `
        --self-contained false `
        --output $PublishDir `
        --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
    Write-Ok "Published to $PublishDir"
}

# ---------------------------------------------------------------------- modes

switch ($Mode) {

    'DevRunKey' {
        if ($Revert) {
            Write-Step 'Reverting the Run key'
            $backup = Get-ItemProperty -Path $BackupKey -Name $BackupName -ErrorAction SilentlyContinue
            if (-not $backup -or -not $backup.$BackupName) {
                throw "No saved Run key value found at $BackupKey\$BackupName"
            }
            Set-ItemProperty -Path $RunKeyPath -Name $RunKeyName -Value $backup.$BackupName
            Write-Ok ("Run key restored to: {0}" -f $backup.$BackupName)
            Remove-ItemProperty -Path $BackupKey -Name $BackupName -ErrorAction SilentlyContinue
            break
        }

        # Point at the plain build output, not publish - keeps the edit/build/login loop short.
        $devExe = Join-Path $SourceDir ("WindowMagic.SystrayShell\bin\{0}\net8.0-windows\WindowMagic.exe" -f $Configuration)

        if (-not $NoBuild) {
            Write-Step "Building solution ($Configuration)"
            & dotnet build $Solution --configuration $Configuration --nologo
            if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }
        }
        if (-not (Test-Path $devExe)) { throw "Build output not found: $devExe" }

        $current = (Get-ItemProperty -Path $RunKeyPath -Name $RunKeyName -ErrorAction SilentlyContinue).$RunKeyName
        if ($current -and $current -notlike "*$SourceDir*") {
            if (-not (Test-Path $BackupKey)) { New-Item -Path $BackupKey -Force | Out-Null }
            Set-ItemProperty -Path $BackupKey -Name $BackupName -Value $current
            Write-Note "Saved previous Run key value: $current"
        }

        Set-ItemProperty -Path $RunKeyPath -Name $RunKeyName -Value ('"{0}"' -f $devExe)
        Write-Ok "Run key now points at: $devExe"
        Write-Warn2 'The Program Files copy is still installed and will NOT start at login.'
        Write-Warn2 'Undo with:  -Mode DevRunKey -Revert'
    }

    'Xcopy' {
        if (-not (Test-Elevated)) {
            throw 'Xcopy mode writes under Program Files - re-run this from an elevated shell.'
        }

        $installedExe = Get-InstalledExePath
        if (-not $installedExe) { throw 'Could not locate an installed WindowMagic.exe.' }
        $installDir = Split-Path -Parent $installedExe
        Write-Step "Target install folder: $installDir"

        Invoke-Publish
        $wasRunning = Stop-WindowMagic

        Write-Step 'Copying published files over the install folder'
        Copy-Item -Path (Join-Path $PublishDir '*') -Destination $installDir -Recurse -Force
        Write-Ok 'Files copied.'

        $v = (Get-Item $installedExe).VersionInfo.FileVersion
        Write-Note "Installed exe is now version $v"
        Write-Warn2 'Add/Remove Programs still shows the MSI version - use -Mode Msi to change that.'

        if ($wasRunning) {
            Write-Step 'Restarting WindowMagic'
            Start-Process -FilePath $installedExe
            Write-Ok 'Started.'
        } else {
            Write-Note "Not restarting - it was not running. Launch it with: `"$installedExe`""
        }
    }

    'Msi' {
        if (-not (Test-Elevated)) {
            throw 'Msi mode runs msiexec - re-run this from an elevated shell.'
        }

        # The WiX project reads from the Release publish output regardless of -Configuration.
        $Configuration = 'Release'
        Invoke-Publish

        Write-Step 'Building the MSI'
        & dotnet build $WixProj --configuration Release --nologo
        if ($LASTEXITCODE -ne 0) { throw "MSI build failed ($LASTEXITCODE)" }
        if (-not (Test-Path $MsiPath)) { throw "MSI not found at $MsiPath" }
        Write-Ok "Built $MsiPath"

        Stop-WindowMagic | Out-Null

        $log = Join-Path $env:TEMP 'WindowMagic-install.log'
        Write-Step 'Installing the MSI'
        Write-Note "Log: $log"
        $p = Start-Process msiexec.exe -Wait -PassThru -ArgumentList @(
            '/i', "`"$MsiPath`"", '/qb', '/l*v', "`"$log`""
        )
        if ($p.ExitCode -ne 0) {
            throw "msiexec failed with exit code $($p.ExitCode) - see $log"
        }
        Write-Ok 'Installed.'
        Write-Warn2 'If the version did not change, bump Version in Product.wxs - MSI will not'
        Write-Warn2 'downgrade or reinstall over an equal version without a REINSTALL flag.'
    }
}

Write-Host ''
Write-Step 'Done.'
