param(
    [Parameter(Mandatory)][string]$MakeAppx,
    [Parameter(Mandatory)][string]$Staging,
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][string]$PackageName,
    [Parameter(Mandatory)][string]$Publisher,
    [Parameter(Mandatory)][string]$PublisherDisplayName,
    [Parameter(Mandatory)][version]$Version,
    [switch]$Validation
)
$ErrorActionPreference = 'Stop'
if ($Version.Revision -ne 0) { throw 'La version du package doit avoir quatre composantes et se terminer par .0.' }
if (-not (Test-Path (Join-Path $Staging 'SCOLIA.exe'))) { throw 'SCOLIA.exe est absent.' }
if (Test-Path (Join-Path $Staging 'SCOLIA-Serveur.exe')) { throw 'Le package Store client ne doit jamais embarquer le serveur.' }

$assets = New-Item -ItemType Directory -Force (Join-Path $Staging 'StoreAssets')
Add-Type -AssemblyName System.Drawing
$source = [Drawing.Image]::FromFile((Resolve-Path "$PSScriptRoot/../../../src/Scolia.Bureau/Assets/scolia.png").Path)
try {
    foreach ($size in 50, 44, 150) {
        $bitmap = [Drawing.Bitmap]::new($size, $size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
        try {
            $graphics = [Drawing.Graphics]::FromImage($bitmap)
            try {
                $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $scale = [Math]::Min($size / $source.Width, $size / $source.Height)
                $width = [int]($source.Width * $scale)
                $height = [int]($source.Height * $scale)
                $graphics.DrawImage($source, [int](($size - $width) / 2), [int](($size - $height) / 2), $width, $height)
            } finally { $graphics.Dispose() }
            $bitmap.Save((Join-Path $assets.FullName "Logo$size.png"), [Drawing.Imaging.ImageFormat]::Png)
        } finally { $bitmap.Dispose() }
    }
} finally { $source.Dispose() }

[xml]$manifest = Get-Content -Raw "$PSScriptRoot/AppxManifest.xml"
$manifest.Package.Identity.Name = $PackageName
$manifest.Package.Identity.Publisher = $Publisher
$manifest.Package.Identity.Version = $Version.ToString()
$displayName = if ($Validation) { 'SCOLIA Pro Client - Validation' } else { 'SCOLIA Pro' }
$manifest.Package.Properties.DisplayName = $displayName
$manifest.Package.Properties.PublisherDisplayName = $PublisherDisplayName
$manifest.Package.Applications.Application.VisualElements.DisplayName = $displayName
$manifest.Save((Join-Path (Resolve-Path $Staging).Path 'AppxManifest.xml'))

& $MakeAppx pack /d $Staging /p $Output /o
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $Output)) { throw 'Échec de la création du package MSIX.' }
