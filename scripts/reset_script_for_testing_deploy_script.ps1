Write-Host "Uninstalling .NET 10 components..." -ForegroundColor Cyan

# --- Method 1: Registry-based uninstall (replaces Win32_Product) ---
# Win32_Product is notoriously slow (~minutes) and triggers an MSI consistency
# check on EVERY installed product as a side effect. Registry is instant.
$uninstallRoots = @(
    "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
    "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
)

$found = $false
foreach ($root in $uninstallRoots) {
    Get-ChildItem $root -ErrorAction SilentlyContinue |
    Get-ItemProperty -ErrorAction SilentlyContinue |
    Where-Object { $_.DisplayName -match "\.NET.*10\." -or $_.DisplayName -match "ASP\.NET.*10\." } |
    ForEach-Object {
        $found = $true
        Write-Host "Uninstalling: $($_.DisplayName) ($($_.DisplayVersion))" -ForegroundColor Yellow
        if ($_.UninstallString) {
            # Normalise the uninstall string and inject /quiet /norestart
            $cmd = $_.UninstallString -replace '/I', '/X'  # MSI install → remove
            Start-Process "msiexec.exe" -ArgumentList ($cmd -replace 'msiexec.exe','').Trim(), "/quiet", "/norestart" -Wait -ErrorAction SilentlyContinue
        }
    }
}

if (-not $found) {
    Write-Host "No .NET 10 registry entries found — may have been installed as loose files." -ForegroundColor DarkYellow
}

# --- Method 2: Manual folder cleanup (catches loose-file installs) ---
$pathsToClean = @(
    "C:\Program Files\dotnet\sdk\10.0.103",
    "C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.3",
    "C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App\10.0.3",
    "C:\Program Files\dotnet\shared\Microsoft.AspNetCore.App\10.0.3"
)

foreach ($path in $pathsToClean) {
    if (Test-Path $path) {
        Write-Host "Removing: $path" -ForegroundColor Cyan
        Remove-Item -Path $path -Recurse -Force -ErrorAction SilentlyContinue
        if (-not (Test-Path $path)) {
            Write-Host "  Removed." -ForegroundColor Green
        } else {
            Write-Warning "  Could not fully remove $path — check for locked files."
        }
    }
}

# --- Verification ---
Write-Host "`n--- Verification ---" -ForegroundColor Yellow
$dotnetExe = (Get-Command dotnet -ErrorAction SilentlyContinue)?.Source
if ($dotnetExe) {
    Write-Host "Installed SDKs:" -ForegroundColor Gray
    & $dotnetExe --list-sdks 2>$null | Where-Object { $_ } | ForEach-Object {
        $color = if ($_ -match "^10\.") { "Red" } else { "Gray" }
        Write-Host "  $_" -ForegroundColor $color
    }
    Write-Host "Installed Runtimes:" -ForegroundColor Gray
    & $dotnetExe --list-runtimes 2>$null | Where-Object { $_ } | ForEach-Object {
        $color = if ($_ -match " 10\.") { "Red" } else { "Gray" }
        Write-Host "  $_" -ForegroundColor $color
    }
    Write-Host "(Any remaining 10.x entries above are highlighted red)" -ForegroundColor DarkYellow
} else {
    Write-Host "dotnet CLI not found — skipping runtime verification." -ForegroundColor DarkGray
}

Write-Host "`nDone. If 10.x entries still appear, check Apps & Features in Windows Settings." -ForegroundColor Magenta
Write-Host "Press any key to close..."
$Host.UI.RawUI.ReadKey("NoEcho,IncludeKeyDown") | Out-Null