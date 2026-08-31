# WindowMagic Installer - Quick Reference

## Build the Installer

```powershell
# 1. Publish the application
dotnet publish WindowMagic.SystrayShell --configuration Release --runtime win-x64 --self-contained false --output ./publish/win-x64-fd

# 2. Build the installer
dotnet build WindowMagic.Installer\WindowMagic.Installer.wixproj --configuration Release
```

## Installation Commands

### Interactive Installation
```powershell
# Run with Windows Installer UI
.\WindowMagicSetup.msi
```

### Silent Installation
```powershell
# Install silently
msiexec /i WindowMagicSetup.msi /quiet

# Install with progress bar only
msiexec /i WindowMagicSetup.msi /qb

# Install with logging
msiexec /i WindowMagicSetup.msi /quiet /l*v install.log
```

### Custom Installation Directory
```powershell
msiexec /i WindowMagicSetup.msi INSTALLFOLDER="C:\MyPrograms\WindowMagic" /quiet
```

### Uninstallation
```powershell
# Uninstall silently
msiexec /x WindowMagicSetup.msi /quiet

# Uninstall with logging  
msiexec /x WindowMagicSetup.msi /quiet /l*v uninstall.log
```

### Repair Installation
```powershell
# Repair installation
msiexec /f WindowMagicSetup.msi /quiet
```

## Enterprise Deployment

### Using PowerShell Script
```powershell
# Single computer silent install with verification
.\Deploy-WindowMagic.ps1 -MsiPath ".\WindowMagicSetup.msi" -Silent -Verify

# Multiple computers from network share
.\Deploy-WindowMagic.ps1 -MsiPath "\\server\share\WindowMagicSetup.msi" -ComputerName "PC1","PC2","PC3" -Silent -Verify

# Bulk uninstall
.\Deploy-WindowMagic.ps1 -MsiPath ".\WindowMagicSetup.msi" -ComputerName "PC1","PC2","PC3" -Uninstall -Silent
```

### Group Policy Deployment
1. Copy MSI to a network share accessible by all computers
2. Open Group Policy Management Console
3. Navigate to Computer Configuration > Software Settings > Software Installation
4. Right-click > New > Package
5. Select the MSI file and choose deployment method

### SCCM Deployment
1. Copy MSI to SCCM content location
2. Create new Application in SCCM Console
3. Set deployment type to Windows Installer
4. Configure detection rules and deployment settings
5. Deploy to target collection

## Common Exit Codes

| Code | Meaning |
|------|---------|
| 0 | Success |
| 1603 | Fatal error during installation |
| 1605 | Product not found (for uninstall) |
| 1618 | Another installation in progress |
| 1633 | Platform not supported |
| 3010 | Restart required |

## Troubleshooting

### Installation Fails
```powershell
# Check detailed logs
msiexec /i WindowMagicSetup.msi /l*v detailed.log

# Check Windows Event Log
Get-WinEvent -LogName Application | Where-Object {$_.Source -eq "MsiInstaller"}
```

### Verify Installation
```powershell
# Check if files exist
Test-Path "$env:ProgramFiles\WindowMagic\WindowMagic.exe"

# Check Add/Remove Programs
Get-ItemProperty HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\* | Where-Object {$_.DisplayName -like "*WindowMagic*"}
```

### Clean Failed Installation
```powershell
# Clear Windows Installer cache
Remove-Item "$env:WINDIR\Installer\*.msi" -Force -ErrorAction SilentlyContinue

# Manual cleanup (if needed)
Remove-Item "$env:ProgramFiles\WindowMagic" -Recurse -Force -ErrorAction SilentlyContinue
```

## System Requirements

- **OS**: Windows 10 or later (x64)
- **.NET**: .NET 8.0 Runtime
- **Privileges**: Administrator for installation
- **Space**: ~50MB

## File Locations

- **Installer Output**: `WindowMagic.Installer\bin\Release\WindowMagicSetup.msi`
- **Install Location**: `%ProgramFiles%\WindowMagic\`
- **Shortcuts**: Start Menu and Desktop
- **Logs**: User-specified location or temp directory
