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

function Show-ServiceFailureReason {
    param([string]$ServiceName)
    Write-Host "`n--- Diagnosing Failure ---" -ForegroundColor Magenta

    # Check Event Log for service errors (last 5 entries)
    Write-Host "Checking Windows Event Log for errors..." -ForegroundColor Yellow
    $events = Get-EventLog -LogName System -Source "Service Control Manager" -EntryType Error,Warning -Newest 10 -ErrorAction SilentlyContinue |
              Where-Object { $_.Message -like "*$ServiceName*" } |
              Select-Object -First 3
    if ($events) {
        foreach ($e in $events) {
            Write-Host "  [$($e.TimeGenerated)] $($e.Message)" -ForegroundColor Red
        }
    } else {
        Write-Host "  No SCM events found for '$ServiceName'." -ForegroundColor DarkGray
    }

    # Also check Application log for the exe itself crashing
    $appEvents = Get-EventLog -LogName Application -EntryType Error -Newest 10 -ErrorAction SilentlyContinue |
                 Where-Object { $_.Message -like "*ImageDealer*" -or $_.Source -like "*ImageDealer*" } |
                 Select-Object -First 3
    if ($appEvents) {
        Write-Host "`n  Application log errors:" -ForegroundColor Yellow
        foreach ($e in $appEvents) {
            Write-Host "  [$($e.TimeGenerated)] [$($e.Source)] $($e.Message)" -ForegroundColor Red
        }
    }

    # Try running the exe directly to capture immediate crash output
    Write-Host "`nAttempting to run ImageDealer.exe directly to check for startup errors..." -ForegroundColor Yellow
    try {
        $proc = Start-Process -FilePath $ExePath -PassThru -WindowStyle Hidden -ErrorAction Stop
        Start-Sleep -Seconds 3
        if ($proc.HasExited) {
            Write-Host "  Process exited immediately with code: $($proc.ExitCode)" -ForegroundColor Red
            Write-Host "  This usually means a missing dependency (.dll), wrong .NET runtime, or the exe is not a Windows Service." -ForegroundColor Yellow
        } else {
            Write-Host "  Process is still running as a normal exe (PID $($proc.Id)) - it may not be built as a Windows Service." -ForegroundColor Yellow
            $proc | Stop-Process -Force
        }
    } catch {
        Write-Host "  Could not launch exe directly: $_" -ForegroundColor Red
    }

    # Check for missing DLLs using where.exe on known runtimes
    Write-Host "`nChecking .NET / runtime availability..." -ForegroundColor Yellow
    $dotnetVersions = & dotnet --list-runtimes 2>&1
    if ($LASTEXITCODE -eq 0) {
        Write-Host "  Installed .NET runtimes:" -ForegroundColor DarkGray
        $dotnetVersions | ForEach-Object { Write-Host "    $_" -ForegroundColor DarkGray }
    } else {
        Write-Host "  dotnet CLI not found - if ImageDealer.exe requires .NET, it may not be installed." -ForegroundColor Red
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
        Write-Host "Stopping existing service..." -ForegroundColor Yellow
        Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
    }
    Write-Host "Existing service found - updating configuration..." -ForegroundColor Yellow
    try {
        Set-Service -Name $ServiceName `
                    -DisplayName $ServiceDisplayName `
                    -Description $ServiceDescription `
                    -StartupType Automatic `
                    -ErrorAction Stop
        $regPath = "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName"
        Set-ItemProperty -Path $regPath -Name "ImagePath" -Value "`"$ExePath`""
        Write-Host "Service updated successfully." -ForegroundColor Green
    } catch {
        Write-Warning "Failed to update service: $_"
    }
} else {
    Write-Host "Creating new service..." -ForegroundColor Yellow
    try {
        New-Service -Name $ServiceName `
                    -DisplayName $ServiceDisplayName `
                    -Description $ServiceDescription `
                    -BinaryPathName "`"$ExePath`"" `
                    -StartupType Automatic `
                    -ErrorAction Stop | Out-Null
        Write-Host "Service created successfully." -ForegroundColor Green
    } catch {
        Write-Warning "Failed to create service: $_"
        Stop-Transcript | Out-Null
        exit
    }
}

# Step 3: Start Service
Write-Host "`n--- Step 3: Starting Service ---" -ForegroundColor Cyan
try {
    Start-Service -Name $ServiceName -ErrorAction Stop
    Write-Host "Service started successfully." -ForegroundColor Green
} catch {
    Write-Warning "Service failed to start: $_"
    Show-ServiceFailureReason -ServiceName $ServiceName
}

$status = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($status) {
    $color = if ($status.Status -eq "Running") { "Green" } else { "Red" }
    Write-Host "`nService Status: $($status.Status)" -ForegroundColor $color
} else {
    Write-Warning "Could not retrieve service status."
}

Write-Host "`nDeployment Complete! Log saved to: $LogFile" -ForegroundColor Cyan

# --- Stop Logging ---
Stop-Transcript | Out-Null

Write-Host "`n--------------------------------------------------"
Write-Host "Press any key to close..."
$Host.UI.RawUI.ReadKey("NoEcho,IncludeKeyDown") | Out-Null