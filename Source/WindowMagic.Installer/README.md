# WindowMagic Installer

This directory contains the modern WiX v5 installer project for WindowMagic, replacing the legacy Visual Studio setup project (.vdproj).

## Prerequisites

To build the installer, you need:

1. **.NET 8.0 SDK** - The WiX v5 toolset is installed automatically as a NuGet package
2. **No additional tools required** - WiX v5 uses the modern SDK-style project format

## Building the Installer

### Automated Build

Use the VS Code tasks:

1. **Build and Package**: Press `Ctrl+Shift+P`, type "Tasks: Run Task", and select "build-and-package"
2. This will:
   - Publish the application to `publish/win-x64-fd/` (framework-dependent)
   - Include all necessary application and dependency files
   - Create the MSI installer in `WindowMagic.Installer/bin/Release/`

### Manual Build Steps

1. **Publish the application first**:
   ```powershell
   dotnet publish WindowMagic.SystrayShell --configuration Release --runtime win-x64 --self-contained false --output ./publish/win-x64-fd
   ```

2. **Build the installer**:
   ```powershell
   dotnet build WindowMagic.Installer\WindowMagic.Installer.wixproj --configuration Release
   ```

## Project Structure

- **WindowMagic.Installer.wixproj**: Modern SDK-style project file with explicit file inclusion
- **Product.wxs**: Main installer definition using WiX v5 syntax with comprehensive component listing

## Installer Features

- **Modern WiX v5** with SDK-style project format
- **Comprehensive file inclusion** covering all application dependencies
- **NuGet-based tooling** (no separate tool installation required)
- **Framework-dependent deployment** for smaller installer size
- **Start Menu and Desktop shortcuts**
- **Proper upgrades/uninstall** support
- **Add/Remove Programs** integration
- **Preserves user configuration** during upgrades

## Included Files

The installer includes:

### Core Application Files
- WindowMagic.exe (main application)
- WindowMagic.dll, WindowMagic.Common.dll, WindowMagic.WpfShell.dll
- Configuration files (appsettings.json, *.config, runtime config)
- Debug symbols (*.pdb files)

### Dependencies
- **Microsoft Extensions**: Configuration, DI, Logging, Hosting, Options
- **Third-party libraries**: NLog, Prism, Microsoft.Xaml.Behaviors, Validation
- **P/Invoke libraries**: PInvoke.Kernel32, PInvoke.User32, PInvoke.Windows.*
- **System libraries**: Configuration Manager, Event Log

## Key Differences from Legacy Setup

| Feature | Legacy (.vdproj) | Modern (WiX v5) |
|---------|------------------|-----------------|
| Tool | Visual Studio Setup Projects | WiX Toolset v5 (NuGet) |
| Project Format | Proprietary .vdproj | SDK-style .wixproj |
| File Management | Manual file selection | Explicit file inclusion |
| Build Integration | VS only | .NET CLI / any CI |
| Dependencies | VS installation | NuGet packages only |
| Maintainability | Proprietary format | Standard XML, version controlled |
| Syntax | WiX v3.x | Modern WiX v5 |

## WiX v5 Modern Features

- **Package element** instead of Product/Fragment structure
- **StandardDirectory** for common Windows folders
- **Explicit component definition** for all application files
- **Simplified syntax** with reduced boilerplate
- **Better .NET integration** with SDK-style projects

## Output

The installer is created as:
- `WindowMagic.Installer/bin/Release/WindowMagicSetup.msi`

## Deployment and Installation

### Interactive Installation

Double-click `WindowMagicSetup.msi` to run the installer with the standard Windows Installer UI.

### Command-Line Installation

The MSI package supports standard Windows Installer command-line options via `msiexec`:

#### Silent Installation
```powershell
# Install silently
msiexec /i WindowMagicSetup.msi /quiet

# Install silently with basic UI (progress bar only)
msiexec /i WindowMagicSetup.msi /qb

# Install with full UI
msiexec /i WindowMagicSetup.msi /qf
```

#### Advanced Installation Options
```powershell
# Install to custom directory
msiexec /i WindowMagicSetup.msi INSTALLFOLDER="C:\MyPrograms\WindowMagic" /quiet

# Install with logging
msiexec /i WindowMagicSetup.msi /quiet /l*v install.log

# Install with automatic restart if needed
msiexec /i WindowMagicSetup.msi /quiet /qr
```

#### Uninstallation
```powershell
# Uninstall silently
msiexec /x WindowMagicSetup.msi /quiet

# Uninstall with logging
msiexec /x WindowMagicSetup.msi /quiet /l*v uninstall.log

# Uninstall by product code (from Add/Remove Programs)
msiexec /x {YourProductGUID} /quiet
```

#### Repair Installation
```powershell
# Repair installation
msiexec /f WindowMagicSetup.msi /quiet

# Repair all features
msiexec /fa WindowMagicSetup.msi /quiet
```

#### MSI Command Reference

For complete msiexec options, run: `msiexec /?`

Key options:
- `/i` - Install package
- `/x` - Uninstall package  
- `/f` - Repair installation
- `/quiet` - Silent mode (no UI)
- `/qb` - Basic UI (progress only)
- `/qf` - Full UI
- `/l*v <logfile>` - Verbose logging
- `/norestart` - Do not restart
- `/forcerestart` - Always restart

### Enterprise Deployment

For domain environments, you can deploy using:
- **Group Policy Software Installation**
- **System Center Configuration Manager (SCCM)**
- **Microsoft Intune**
- **PowerShell DSC**
- **Provided PowerShell deployment script**

#### Using the Deployment Script

The included `Deploy-WindowMagic.ps1` script provides enterprise-ready deployment options:

```powershell
# Local silent installation
.\Deploy-WindowMagic.ps1 -MsiPath ".\WindowMagicSetup.msi" -Silent -Verify

# Deploy to multiple computers
.\Deploy-WindowMagic.ps1 -MsiPath "\\server\share\WindowMagicSetup.msi" -ComputerName "PC1","PC2","PC3" -Silent -Verify

# Uninstall from multiple computers
.\Deploy-WindowMagic.ps1 -MsiPath ".\WindowMagicSetup.msi" -ComputerName "PC1","PC2" -Uninstall -Silent

# Deploy with custom logging
.\Deploy-WindowMagic.ps1 -MsiPath ".\WindowMagicSetup.msi" -LogPath "C:\Logs\WindowMagic" -Silent
```

#### Manual PowerShell Example

```powershell
# Deploy to multiple machines
$computers = @("PC1", "PC2", "PC3")
$msiPath = "\\server\share\WindowMagicSetup.msi"

foreach ($computer in $computers) {
    Invoke-Command -ComputerName $computer -ScriptBlock {
        Start-Process -FilePath "msiexec.exe" -ArgumentList "/i", $using:msiPath, "/quiet" -Wait
    }
}
```

## Version Information

- **Product Version**: 0.5.0.0 (update in Product.wxs)
- **Upgrade Code**: `1dc59cb4-d98c-4196-97b2-86fee30c06a2` (same as legacy for upgrade path)
- **Manufacturer**: Open Source Community
- **WiX Version**: 5.0.0 (via NuGet)

## System Requirements

- **Operating System**: Windows 10 or later (x64)
- **.NET Runtime**: .NET 8.0 Runtime (automatically detected/prompted for installation)
- **Privileges**: Administrator rights for installation
- **Disk Space**: ~50MB for application and dependencies

## Customization

To modify the installer:

1. **Product information**: Edit the `<Package>` element in `Product.wxs`
2. **Installation directory**: Modify `INSTALLFOLDER` in directory structure
3. **Shortcuts**: Add/remove components in the shortcuts section
4. **File inclusion**: Add/remove `<File>` elements in the MainExecutable component
5. **Advanced features**: Add WiX v5 elements as needed

## Troubleshooting

### Build Issues

1. **"Files not found during build"**: Run `publish-win-x64-framework-dependent` task first
2. **"Package restore failed"**: Ensure .NET 8.0 SDK is installed
3. **"WiX elements not recognized"**: Check that you're using WiX v5 syntax (Package, not Product)
4. **"Missing dependencies"**: Verify all required files are listed in the `<Component>` section

### Installation Issues

1. **"Installation failed with error 1603"**: 
   - Run as Administrator
   - Check Windows Event Log for detailed error messages
   - Ensure .NET 8.0 Runtime is available

2. **"Application won't start after installation"**:
   - Verify .NET 8.0 Runtime is installed: `dotnet --list-runtimes`
   - Check that all dependencies are included in the installer
   - Run with verbose logging: `msiexec /i WindowMagicSetup.msi /l*v install.log`

3. **"Upgrade issues from legacy version"**:
   - Uninstall previous version manually if automatic upgrade fails
   - Check that UpgradeCode matches between versions
   - Clear any cached installer files: `%WINDIR%\Installer\`

4. **"Permission denied during installation"**:
   - Ensure running with Administrator privileges
   - Check that target directory is writable
   - Disable antivirus temporarily if blocking installation

### Runtime Issues

1. **"Missing .NET Runtime"**: Install from https://dotnet.microsoft.com/download/dotnet/8.0
2. **"DLL not found errors"**: Reinstall with `/f` flag to repair: `msiexec /f WindowMagicSetup.msi`
3. **"Application crashes on startup"**: Check application logs in Event Viewer

## Testing the Installer

### Local Testing

1. **Build and test locally**:
   ```powershell
   # Build the installer
   dotnet build WindowMagic.Installer\WindowMagic.Installer.wixproj --configuration Release
   
   # Test installation with logging
   msiexec /i WindowMagic.Installer\bin\Release\WindowMagicSetup.msi /l*v test-install.log
   ```

2. **Verify installation**:
   - Check Start Menu shortcuts
   - Verify files in Program Files
   - Test application launch
   - Check Add/Remove Programs entry

3. **Test uninstallation**:
   ```powershell
   msiexec /x WindowMagicSetup.msi /l*v test-uninstall.log
   ```

### Clean Environment Testing

For thorough testing, use:
- **Virtual machines** with clean Windows installations
- **Windows Sandbox** for quick isolated testing
- **Docker containers** with Windows base images

### Automated Testing Script

```powershell
# Test installer in Windows Sandbox or VM
$msiPath = "WindowMagicSetup.msi"

# Install
Write-Host "Installing..."
Start-Process -FilePath "msiexec.exe" -ArgumentList "/i", $msiPath, "/quiet", "/l*v", "install.log" -Wait

# Verify installation
$installed = Test-Path "$env:ProgramFiles\WindowMagic\WindowMagic.exe"
Write-Host "Installation successful: $installed"

# Test application launch (basic)
if ($installed) {
    $process = Start-Process -FilePath "$env:ProgramFiles\WindowMagic\WindowMagic.exe" -PassThru
    Start-Sleep 5
    $process.CloseMainWindow()
}

# Uninstall
Write-Host "Uninstalling..."
Start-Process -FilePath "msiexec.exe" -ArgumentList "/x", $msiPath, "/quiet", "/l*v", "uninstall.log" -Wait

# Verify cleanup
$removed = -not (Test-Path "$env:ProgramFiles\WindowMagic")
Write-Host "Uninstallation successful: $removed"
```

## Maintenance Notes

- **Adding new dependencies**: When new NuGet packages are added to the application, update the `<Component>` section in Product.wxs with corresponding `<File>` elements
- **Framework updates**: Monitor .NET runtime updates that might introduce new required files
- **File paths**: All file paths are relative to the publish directory (`publish/win-x64-fd/`)

### Build Logs

Use `dotnet build -v detailed` for verbose build output showing file harvesting and compilation details.
