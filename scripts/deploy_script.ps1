# 1. Admin Check
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Warning "Please run this script as Administrator."
    break
}

# --- Configuration ---
$ServiceName        = "ImageDealer"
$ServiceDisplayName = "ImageDealer Service"
$ServiceDescription = "Processes and routes images for the TriVision pipeline."
$InstallDir         = "C:\TriVision\ImageDealer\Service"
$ExePath            = Join-Path $InstallDir "ImageDealer.exe"
$DownloadUrl        = "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.3/windowsdesktop-runtime-10.0.3-win-x64.exe"
$LocalInstaller     = "$env:TEMP\dotnet-desktop-10-installer.exe"
$DotNetRuntimeVersion = "10.0.3"
$DotNetRuntimePath  = "C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App\$DotNetRuntimeVersion"
$LogFile            = "$env:TEMP\ImageDealer-Deploy-$(Get-Date -Format 'yyyyMMdd-HHmmss').log"

# --- Start Logging ---
Start-Transcript -Path $LogFile -Append | Out-Null
Write-Host "Transcript logging to: $LogFile" -ForegroundColor DarkGray

# --- Functions ---
function Test-Internet {
    Write-Host "Checking internet connection..." -NoNewline
    # Prefer Microsoft's own servers since that's where we're downloading from
    $targets = @("download.microsoft.com", "8.8.8.8")
    foreach ($target in $targets) {
        if (Test-Connection -ComputerName $target -Count 1 -Quiet) {
            Write-Host " [ONLINE]" -ForegroundColor Green
            return $true
        }
    }
    Write-Host " [OFFLINE]" -ForegroundColor Red
    return $false
}

function Test-DotNetRuntime {
    Write-Host "Checking for .NET $DotNetRuntimeVersion Desktop Runtime..." -NoNewline

    # Primary: check known install path (fast, no CLI needed)
    if (Test-Path $DotNetRuntimePath) {
        Write-Host " [FOUND]" -ForegroundColor Green
        return $true
    }

    # Fallback: query dotnet CLI
    $dotnetExe = (Get-Command dotnet -ErrorAction SilentlyContinue)?.Source
    if ($dotnetExe) {
        $installedRuntimes = & $dotnetExe --list-runtimes 2>$null
        if ($installedRuntimes -match "Microsoft\.WindowsDesktop\.App $DotNetRuntimeVersion") {
            Write-Host " [FOUND]" -ForegroundColor Green
            return $true
        }
    }

    Write-Host " [NOT FOUND]" -ForegroundColor Yellow
    return $false
}

function Test-FolderPermission {
    param([string]$Path, [string]$Identity)
    $acl = Get-Acl $Path
    return $acl.Access | Where-Object {
        $_.IdentityReference -like "*$Identity*" -and
        $_.FileSystemRights -band [System.Security.AccessControl.FileSystemRights]::FullControl
    }
}

function Invoke-Sc {
    param([string[]]$Args, [string]$SuccessMessage)
    $result = sc.exe @Args 2>&1
    if ($LASTEXITCODE -eq 0) {
        Write-Host $SuccessMessage -ForegroundColor Green
    } else {
        Write-Warning "sc.exe exited with code $LASTEXITCODE`: $result"
    }
}

# --- Execution ---

# Step 0: Pre-Flight Check
Write-Host "`n--- Step 0: Pre-Flight Check ---" -ForegroundColor Cyan
if (-not (Test-Path $ExePath)) {
    Write-Error "CRITICAL: ImageDealer.exe not found at $ExePath."
    Write-Host "Please move your service files to the Service folder before running." -ForegroundColor Yellow
    Stop-Transcript | Out-Null
    exit
}
Write-Host "ImageDealer.exe found." -ForegroundColor Green

# Step 1: .NET 10 Desktop Runtime
Write-Host "`n--- Step 1: .NET 10 Desktop Runtime ---" -ForegroundColor Cyan
$rebootRequired = $false

if (Test-DotNetRuntime) {
    Write-Host ".NET $DotNetRuntimeVersion already installed. Skipping download." -ForegroundColor Green
} elseif (Test-Internet) {
    if (Test-Path $LocalInstaller) { Remove-Item $LocalInstaller -Force }
    try {
        Write-Host "Downloading installer..."
        Invoke-WebRequest -Uri $DownloadUrl -OutFile $LocalInstaller -UseBasicParsing

        Write-Host "Running silent installation..." -ForegroundColor Yellow
        $process = Start-Process -FilePath $LocalInstaller -ArgumentList "/quiet", "/norestart" -Wait -PassThru

        switch ($process.ExitCode) {
            0    { Write-Host "Runtime installed successfully." -ForegroundColor Green }
            3010 {
                Write-Host "Runtime installed — but a REBOOT IS REQUIRED to complete setup." -ForegroundColor Yellow
                Write-Warning "The service may fail to start until you reboot. Continue at your own risk."
                $rebootRequired = $true
            }
            default { Write-Warning "Installer exited with unexpected code $($process.ExitCode). Installation may have failed." }
        }
    } catch {
        Write-Error "Download failed: $_"
        Stop-Transcript | Out-Null
        exit
    } finally {
        if (Test-Path $LocalInstaller) { Remove-Item $LocalInstaller -Force }
    }
} else {
    Write-Warning "Runtime not found and machine is offline. Continuing — service may fail to start."
}

# Step 2: Folder Permissions
Write-Host "`n--- Step 2: Setting Folder Permissions ---" -ForegroundColor Cyan
if (Test-FolderPermission -Path $InstallDir -Identity "SYSTEM") {
    Write-Host "SYSTEM already has FullControl on the Service folder. Skipping." -ForegroundColor Green
} else {
    $Acl = Get-Acl $InstallDir
    $AccessRule = New-Object System.Security.AccessControl.FileSystemAccessRule(
        "SYSTEM", "FullControl", "ContainerInherit,ObjectInherit", "None", "Allow"
    )
    $Acl.SetAccessRule($AccessRule)
    Set-Acl $InstallDir $Acl
    Write-Host "FullControl granted to SYSTEM." -ForegroundColor Green
}

# Step 3: Register / Update Service
Write-Host "`n--- Step 3: Registering Windows Service ---" -ForegroundColor Cyan
if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
    Write-Host "Existing service found — updating..." -ForegroundColor Yellow
    Invoke-Sc -Args @("config", $ServiceName, "binPath=", "`"$ExePath`"", "start=", "auto") `
              -SuccessMessage "Service binary path updated."
} else {
    Invoke-Sc -Args @("create", $ServiceName, "binPath=", "`"$ExePath`"", "start=", "auto", "DisplayName=", "$ServiceDisplayName") `
              -SuccessMessage "Service created successfully."
}

# Set service description (safe to run on both new and existing services)
Invoke-Sc -Args @("description", $ServiceName, $ServiceDescription) `
          -SuccessMessage "Service description set."

# Step 4: Start Service
Write-Host "`n--- Step 4: Starting Service ---" -ForegroundColor Cyan
if ($rebootRequired) {
    Write-Warning "Skipping service start — reboot required first."
} else {
    try {
        Start-Service -Name $ServiceName -ErrorAction Stop
    } catch {
        Write-Warning "Service failed to start: $_"
    }
}

$status = Get-Service $ServiceName -ErrorAction SilentlyContinue
Write-Host "Service Status: $($status.Status)" -ForegroundColor $(if ($status.Status -eq "Running") { "Green" } else { "Red" })

Write-Host "`nDeployment Complete! Log saved to: $LogFile" -ForegroundColor Cyan

# --- Stop Logging ---
Stop-Transcript | Out-Null

Write-Host "`n--------------------------------------------------"
Write-Host "Press any key to close..."
$Host.UI.RawUI.ReadKey("NoEcho,IncludeKeyDown") | Out-Null