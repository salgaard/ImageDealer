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
$LogFile            = "$env:TEMP\ImageDealer-Deploy-$(Get-Date -Format 'yyyyMMdd-HHmmss').log"

# --- Start Logging ---
Start-Transcript -Path $LogFile -Append | Out-Null
Write-Host "Transcript logging to: $LogFile" -ForegroundColor DarkGray

# --- Functions ---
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

# Step 1: Folder Permissions
Write-Host "`n--- Step 1: Setting Folder Permissions ---" -ForegroundColor Cyan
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

# Step 2: Register / Update Service
Write-Host "`n--- Step 2: Registering Windows Service ---" -ForegroundColor Cyan
$existingService = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existingService) {
    if ($existingService.Status -eq "Running") {
        Write-Host "Stopping service so binPath update can take effect..." -ForegroundColor Yellow
        Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
    }
    Write-Host "Existing service found — updating binPath..." -ForegroundColor Yellow
    Invoke-Sc -Args @("config", $ServiceName, "binPath=", "`"$ExePath`"", "start=", "auto") `
              -SuccessMessage "Service binary path updated."
} else {
    Invoke-Sc -Args @("create", $ServiceName, "binPath=", "`"$ExePath`"", "start=", "auto", "DisplayName=", "$ServiceDisplayName") `
              -SuccessMessage "Service created successfully."
}

# Set service description (safe to run on both new and existing services)
Invoke-Sc -Args @("description", $ServiceName, $ServiceDescription) `
          -SuccessMessage "Service description set."

# Step 3: Start Service
Write-Host "`n--- Step 3: Starting Service ---" -ForegroundColor Cyan
try {
    Start-Service -Name $ServiceName -ErrorAction Stop
} catch {
    Write-Warning "Service failed to start: $_"
}

$status = Get-Service $ServiceName -ErrorAction SilentlyContinue
Write-Host "Service Status: $($status.Status)" -ForegroundColor $(if ($status.Status -eq "Running") { "Green" } else { "Red" })

Write-Host "`nDeployment Complete! Log saved to: $LogFile" -ForegroundColor Cyan

# --- Stop Logging ---
Stop-Transcript | Out-Null

Write-Host "`n--------------------------------------------------"
Write-Host "Press any key to close..."
$Host.UI.RawUI.ReadKey("NoEcho,IncludeKeyDown") | Out-Null
