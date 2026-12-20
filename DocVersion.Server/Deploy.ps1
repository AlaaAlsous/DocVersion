$RESOURCE_GROUP = "DocVersion-RG"
$APPNAME = "DocVersion-App"
$RELEASE_DIR = Join-Path $PSScriptRoot "bin\Release"
$PUBLISH_DIR = Join-Path $RELEASE_DIR "net10.0\publish"
$ZIP_FILE = Join-Path $PSScriptRoot "deploy.zip"

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

function Assert-Success([string]$Step) {
    if ($LASTEXITCODE -ne 0) {
        throw "$Step failed (exit code $LASTEXITCODE). The deployment was stopped."
    }
}

Write-Host "🧹 Cleaning..."
if (Test-Path $RELEASE_DIR) { Remove-Item $RELEASE_DIR -Recurse -Force }

Write-Host "🎨 Building frontend (SCSS + JS + Monaco)..."
npm --prefix (Split-Path $PSScriptRoot) run build
Assert-Success "Frontend build"

Write-Host "📦 Publishing..."
dotnet publish (Join-Path $PSScriptRoot "DocVersion.Server.csproj") -c Release -o $PUBLISH_DIR
Assert-Success "Publish"

Write-Host "🧹 Cleaning PDB files..."
Remove-Item "$PUBLISH_DIR\*.pdb" -Force

try {
    Write-Host "🗜 Creating ZIP..."
    Compress-Archive -Path "$PUBLISH_DIR\*" -DestinationPath $ZIP_FILE -Force

    Write-Host "☁ Deploying to Azure..."
    az webapp deployment source config-zip `
      --resource-group $RESOURCE_GROUP `
      --name $APPNAME `
      --src $ZIP_FILE
    Assert-Success "Azure deployment"
}
finally {
    Remove-Item $ZIP_FILE -Force -ErrorAction SilentlyContinue
}

Write-Host "✅ Done!"
