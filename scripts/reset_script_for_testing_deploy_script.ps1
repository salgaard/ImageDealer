Write-Host "Forcing uninstallation of ALL .NET 10 components via WMI..." -ForegroundColor Cyan

# 1. Target EVERYTHING with ".NET" and "10." in the title
$dotNetProducts = Get-WmiObject -Class Win32_Product | Where-Object { 
    $_.Name -like "*Microsoft .NET*10.*" -or $_.Name -like "*ASP.NET*10.*" 
}

if ($dotNetProducts) {
    foreach ($product in $dotNetProducts) {
        Write-Host "Force Uninstalling: $($product.Name) (Version: $($product.Version))..." -ForegroundColor Yellow
        $product.Uninstall() | Out-Null
    }
    Write-Host "Uninstallation attempts finished." -ForegroundColor Green
} else {
    Write-Host "WMI found no .NET 10 products. They might be installed as 'loose files'." -ForegroundColor Red
}

# 2. Manual Directory Cleanup (The 'Last Resort')
# If the uninstaller leaves the folders behind, 'dotnet' still thinks it's there.
$sdkPath = "C:\Program Files\dotnet\sdk\10.0.103"
if (Test-Path $sdkPath) {
    Write-Host "Manual cleanup: Removing SDK folder..." -ForegroundColor Cyan
    Remove-Item -Path $sdkPath -Recurse -Force -ErrorAction SilentlyContinue
}

$runtimePath = "C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.3"
if (Test-Path $runtimePath) {
    Write-Host "Manual cleanup: Removing Runtime folder..." -ForegroundColor Cyan
    Remove-Item -Path $runtimePath -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "`n--- Verification ---" -ForegroundColor Yellow
dotnet --list-sdks
dotnet --list-runtimes

Write-Host "`nIf it STILL says 10.0.103, check 'Apps & Features' in Windows Settings manually." -ForegroundColor Magenta
Write-Host "Press any key to close..."
$Host.UI.RawUI.ReadKey("NoEcho,IncludeKeyDown") | Out-Null