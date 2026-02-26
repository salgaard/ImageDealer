# 1. Admin Check
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Warning "Please run this script as Administrator."
    break
}

# --- Configuration ---
$ServiceName = "ImageDealer"
$ServiceDisplayName = "ImageDealer Service"
$InstallDir = "C:\TriVision\ImageDealer\Service"
$ExePath = Join-Path $InstallDir "ImageDealer.exe"

$DownloadUrl = "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.3/windowsdesktop-runtime-10.0.3-win-x64.exe"
$LocalInstaller = "$env:TEMP\dotnet-desktop-10-installer.exe"

function Test-Internet {
    Write-Host "Checking internet connection..." -NoNewline
    $ping = Test-Connection -ComputerName 8.8.8.8 -Count 1 -Quiet
    if ($ping) {
        Write-Host " [ONLINE]" -ForegroundColor Green
        return $true
    } else {
        Write-Host " [OFFLINE]" -ForegroundColor Red
        return $false
    }
}

# --- Execution ---

# Step 0: Pre-Flight Checks
if (-not (Test-Path $ExePath)) {
    Write-Error "CRITICAL: ImageDealer.exe not found at $ExePath."
    Write-Host "Please move your service files to the Service folder before running." -ForegroundColor Yellow
    exit
}

# Step 1: Install .NET 10 (Only if online)
Write-Host "--- Step 1: Installing .NET 10 Desktop Runtime ---" -ForegroundColor Cyan
if (Test-Internet) {
    if (Test-Path $LocalInstaller) { Remove-Item $LocalInstaller -Force }
    try {
        Write-Host "Downloading installer..."
        Invoke-WebRequest -Uri $DownloadUrl -OutFile $LocalInstaller -UseBasicParsing
        Write-Host "Running silent installation..." -ForegroundColor Yellow
        $process = Start-Process -FilePath $LocalInstaller -ArgumentList "/quiet", "/norestart" -Wait -PassThru
        if ($process.ExitCode -eq 0 -or $process.ExitCode -eq 3010) {
            Write-Host "Runtime installed successfully." -ForegroundColor Green
        }
    } catch {
        Write-Error "Failed to download the runtime."
        exit
    } finally {
        if (Test-Path $LocalInstaller) { Remove-Item $LocalInstaller -Force }
    }
}

# Step 2: Permissions
Write-Host "--- Step 2: Setting Folder Permissions ---" -ForegroundColor Cyan
$Acl = Get-Acl $InstallDir
$AccessRule = New-Object System.Security.AccessControl.FileSystemAccessRule("SYSTEM", "FullControl", "ContainerInherit,ObjectInherit", "None", "Allow")
$Acl.SetAccessRule($AccessRule)
Set-Acl $InstallDir $Acl
Write-Host "Permissions granted to SYSTEM account for Service folder." -ForegroundColor Green

# Step 3: Register Service
Write-Host "--- Step 3: Registering Windows Service ---" -ForegroundColor Cyan
if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
    Write-Host "Updating existing service..." -ForegroundColor Yellow
    sc.exe config $ServiceName binPath= "`"$ExePath`"" start= auto
} else {
    sc.exe create $ServiceName binPath= "`"$ExePath`"" start= auto DisplayName= "$ServiceDisplayName"
    Write-Host "Service created successfully!" -ForegroundColor Green
}

# Step 4: Start Service
Write-Host "--- Step 4: Starting Service ---" -ForegroundColor Cyan
Start-Service -Name $ServiceName -ErrorAction SilentlyContinue

# Compatible Status Check
$status = Get-Service $ServiceName -ErrorAction SilentlyContinue
if ($status.Status -eq "Running") {
    $statusColor = "Green"
} else {
    $statusColor = "Red"
}

Write-Host "Service Status: $($status.Status)" -ForegroundColor $statusColor
Write-Host "`nDeployment Complete!" -ForegroundColor Cyan

Write-Host "`n--------------------------------------------------"
Write-Host "Press any key to close..."
$Host.UI.RawUI.ReadKey("NoEcho,IncludeKeyDown") | Out-Null