param([string]$Destination = "C:\MyProgram")

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination).TrimEnd("\")
$exeName = "DocVersion.Client.exe"
$target = Join-Path $Destination $exeName
$publishDir = Join-Path $PSScriptRoot "bin\Release\publish"

if (Get-Process "DocVersion.Client" -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $target }) {
    Write-Host "DocVersion.Client is running. Stop sync with Ctrl+C and run the script again." -ForegroundColor Red
    exit 1
}

Write-Host "Building client..." -ForegroundColor Cyan
dotnet publish "$PSScriptRoot\DocVersion.Client.csproj" -c Release --self-contained true -p:PublishSingleFile=true -o $publishDir
if ($LASTEXITCODE -ne 0) {
    Write-Host "Build failed. $target was not changed." -ForegroundColor Red
    exit 1
}

New-Item -ItemType Directory -Path $Destination -Force | Out-Null
Copy-Item (Join-Path $publishDir $exeName) $target -Force
Write-Host "Updated $target" -ForegroundColor Green

$environmentKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("Environment", $true)
try {
    # Read unexpanded, so entries such as %USERPROFILE% are not replaced by fixed paths.
    $userPath = [string]$environmentKey.GetValue("Path", "", "DoNotExpandEnvironmentNames")
    $machinePath = [Environment]::GetEnvironmentVariable("Path", "Machine")
    $entries = "$userPath;$machinePath" -split ";" |
        ForEach-Object { [Environment]::ExpandEnvironmentVariables($_).Trim().TrimEnd("\") }

    if ($entries -contains $Destination) {
        Write-Host "$Destination is already in PATH" -ForegroundColor Cyan
    }
    else {
        $newPath = (@($userPath.TrimEnd(";"), $Destination) | Where-Object { $_ }) -join ";"
        $environmentKey.SetValue("Path", $newPath, "ExpandString")

        # Changing a variable this way tells Windows to reload PATH for new terminals.
        [Environment]::SetEnvironmentVariable("DocVersionPathRefresh", $null, "User")
        Write-Host "Added $Destination to PATH. Open a new terminal to use DocVersion.Client" -ForegroundColor Green
    }
}
finally {
    $environmentKey.Dispose()
}
