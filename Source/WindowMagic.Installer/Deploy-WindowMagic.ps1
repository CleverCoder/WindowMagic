#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Deploys WindowMagic MSI installer to local or remote computers.

.DESCRIPTION
    This script provides various deployment options for the WindowMagic MSI installer:
    - Local installation
    - Remote installation via PowerShell remoting
    - Silent/interactive installation modes
    - Logging and error handling
    - Verification of installation success

.PARAMETER MsiPath
    Path to the WindowMagicSetup.msi file. Can be local path or UNC path.

.PARAMETER ComputerName
    Computer name(s) to deploy to. If not specified, deploys locally.
    Accepts array of computer names for bulk deployment.

.PARAMETER Silent
    Perform silent installation (no user interaction).

.PARAMETER LogPath
    Directory to store installation logs. Defaults to current directory.

.PARAMETER Uninstall
    Uninstall WindowMagic instead of installing.

.PARAMETER Force
    Force installation/uninstallation even if errors occur.

.PARAMETER Verify
    Verify installation after deployment.

.EXAMPLE
    .\Deploy-WindowMagic.ps1 -MsiPath ".\WindowMagicSetup.msi" -Silent
    Install WindowMagic silently on the local computer.

.EXAMPLE
    .\Deploy-WindowMagic.ps1 -MsiPath "\\server\share\WindowMagicSetup.msi" -ComputerName "PC1","PC2" -Silent -Verify
    Deploy to multiple remote computers with verification.

.EXAMPLE
    .\Deploy-WindowMagic.ps1 -MsiPath ".\WindowMagicSetup.msi" -Uninstall -Silent
    Silently uninstall WindowMagic from the local computer.

.NOTES
    Requires Administrator privileges for installation.
    For remote deployment, ensure PowerShell remoting is enabled on target computers.
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$MsiPath,
    
    [string[]]$ComputerName = @($env:COMPUTERNAME),
    
    [switch]$Silent,
    
    [string]$LogPath = ".",
    
    [switch]$Uninstall,
    
    [switch]$Force,
    
    [switch]$Verify
)

# Ensure we're running as Administrator (for local installation)
function Test-Administrator {
    $currentUser = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($currentUser)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# Install or uninstall WindowMagic
function Invoke-WindowMagicMsi {
    param(
        [string]$Computer,
        [string]$MsiFile,
        [string]$LogFile,
        [bool]$SilentMode,
        [bool]$UninstallMode,
        [bool]$ForceMode
    )
    
    $scriptBlock = {
        param($msi, $log, $silent, $uninstall, $force)
        
        # Build msiexec arguments
        $msiArgs = @()
        
        if ($uninstall) {
            $msiArgs += "/x"
        } else {
            $msiArgs += "/i"
        }
        
        $msiArgs += $msi
        
        if ($silent) {
            $msiArgs += "/quiet"
        } else {
            $msiArgs += "/qb"  # Basic UI with progress
        }
        
        $msiArgs += "/l*v"
        $msiArgs += $log
        
        if ($force) {
            $msiArgs += "/norestart"
        }
        
        # Execute msiexec
        Write-Host "Executing: msiexec $($msiArgs -join ' ')"
        $process = Start-Process -FilePath "msiexec.exe" -ArgumentList $msiArgs -Wait -PassThru
        
        return @{
            ExitCode = $process.ExitCode
            LogFile = $log
        }
    }
    
    if ($Computer -eq $env:COMPUTERNAME) {
        # Local execution
        $result = & $scriptBlock $MsiFile $LogFile $SilentMode $UninstallMode $ForceMode
    } else {
        # Remote execution
        try {
            $result = Invoke-Command -ComputerName $Computer -ScriptBlock $scriptBlock -ArgumentList $MsiFile, $LogFile, $SilentMode, $UninstallMode, $ForceMode
        } catch {
            Write-Error "Failed to connect to $Computer : $($_.Exception.Message)"
            return $null
        }
    }
    
    return $result
}

# Verify WindowMagic installation
function Test-WindowMagicInstalled {
    param([string]$Computer)
    
    $scriptBlock = {
        $programFiles = "${env:ProgramFiles}\WindowMagic\WindowMagic.exe"
        $programFilesX86 = "${env:ProgramFiles(x86)}\WindowMagic\WindowMagic.exe"
        
        return (Test-Path $programFiles) -or (Test-Path $programFilesX86)
    }
    
    if ($Computer -eq $env:COMPUTERNAME) {
        return & $scriptBlock
    } else {
        try {
            return Invoke-Command -ComputerName $Computer -ScriptBlock $scriptBlock
        } catch {
            Write-Warning "Could not verify installation on $Computer : $($_.Exception.Message)"
            return $false
        }
    }
}

# Main execution
Write-Host "WindowMagic Deployment Script" -ForegroundColor Green
Write-Host "=============================" -ForegroundColor Green

# Validate MSI file exists
if (-not (Test-Path $MsiPath)) {
    Write-Error "MSI file not found: $MsiPath"
    exit 1
}

# Check for admin privileges for local installation
if ($ComputerName -contains $env:COMPUTERNAME -and -not (Test-Administrator)) {
    Write-Warning "Administrator privileges required for local installation. Please run as Administrator."
    if (-not $Force) {
        exit 1
    }
}

# Create log directory if it doesn't exist
if (-not (Test-Path $LogPath)) {
    New-Item -ItemType Directory -Path $LogPath -Force | Out-Null
}

$results = @()

foreach ($computer in $ComputerName) {
    Write-Host "`nProcessing computer: $computer" -ForegroundColor Yellow
    
    # Generate log file name
    $timestamp = Get-Date -Format "yyyyMMdd-HHmmss"
    $operation = if ($Uninstall) { "uninstall" } else { "install" }
    $logFile = Join-Path $LogPath "WindowMagic-$operation-$computer-$timestamp.log"
    
    # Check current installation status
    if ($Verify -or $Uninstall) {
        Write-Host "Checking current installation status..."
        $isInstalled = Test-WindowMagicInstalled -Computer $computer
        Write-Host "WindowMagic installed: $isInstalled"
        
        if ($Uninstall -and -not $isInstalled) {
            Write-Warning "WindowMagic is not installed on $computer. Skipping uninstall."
            continue
        }
        
        if (-not $Uninstall -and $isInstalled -and -not $Force) {
            Write-Warning "WindowMagic is already installed on $computer. Use -Force to reinstall."
            continue
        }
    }
    
    # Perform installation/uninstallation
    $action = if ($Uninstall) { "Uninstalling" } else { "Installing" }
    Write-Host "$action WindowMagic on $computer..."
    
    $result = Invoke-WindowMagicMsi -Computer $computer -MsiFile $MsiPath -LogFile $logFile -SilentMode $Silent -UninstallMode $Uninstall -ForceMode $Force
    
    if ($result) {
        $results += [PSCustomObject]@{
            Computer = $computer
            Operation = $operation
            ExitCode = $result.ExitCode
            Success = $result.ExitCode -eq 0
            LogFile = $result.LogFile
        }
        
        if ($result.ExitCode -eq 0) {
            Write-Host "✓ $action completed successfully on $computer" -ForegroundColor Green
        } else {
            Write-Host "✗ $action failed on $computer (Exit Code: $($result.ExitCode))" -ForegroundColor Red
            Write-Host "  Log file: $($result.LogFile)"
        }
        
        # Verify installation if requested
        if ($Verify -and $result.ExitCode -eq 0) {
            Write-Host "Verifying installation..."
            Start-Sleep 2  # Wait for installation to complete
            $verified = Test-WindowMagicInstalled -Computer $computer
            
            if ($Uninstall) {
                $success = -not $verified
                $status = if ($success) { "✓ Uninstallation verified" } else { "✗ Files still present" }
            } else {
                $success = $verified
                $status = if ($success) { "✓ Installation verified" } else { "✗ Installation not detected" }
            }
            
            Write-Host "  $status" -ForegroundColor $(if ($success) { "Green" } else { "Red" })
        }
    } else {
        Write-Host "✗ Failed to execute $operation on $computer" -ForegroundColor Red
    }
}

# Summary
Write-Host "`nDeployment Summary:" -ForegroundColor Green
Write-Host "==================" -ForegroundColor Green

$successful = ($results | Where-Object { $_.Success }).Count
$total = $results.Count

Write-Host "Successful: $successful / $total"

if ($results) {
    $results | Format-Table -AutoSize
    
    # Show failed deployments
    $failures = $results | Where-Object { -not $_.Success }
    if ($failures) {
        Write-Host "`nFailed Deployments:" -ForegroundColor Red
        foreach ($failure in $failures) {
            Write-Host "  $($failure.Computer): Exit Code $($failure.ExitCode) - Check log: $($failure.LogFile)" -ForegroundColor Red
        }
    }
}

Write-Host "`nDeployment complete!" -ForegroundColor Green
