param(
    [string]$RepositoryRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
)

$ErrorActionPreference = 'Stop'
$ffmpeg = Join-Path $RepositoryRoot 'third_party/ffmpeg/ffmpeg-n9.0.2-33-g4cf298e66a-win64-lgpl-shared-9.0/bin/ffmpeg.exe'
$source = Join-Path $RepositoryRoot 'Artwork/01MERCEN'
$output = Join-Path $RepositoryRoot 'Assets/Interface/Artwork/01MERCEN'
$manifest = Get-Content -LiteralPath (Join-Path $output 'manifest.json') -Raw | ConvertFrom-Json

# The approved atlases include the rail occlusion and the matched edges of the scenery.
function Convert-ArtworkBitmap([string]$InputImage, [string]$Name, [string]$Filter, [string]$Format) {
    & $ffmpeg -hide_banner -loglevel error -i (Join-Path $source $InputImage) -vf $Filter -frames:v 1 -pix_fmt $Format -y (Join-Path $output $Name)
    if ($LASTEXITCODE -ne 0) { throw "Conversion failed for $InputImage." }
}

Convert-ArtworkBitmap 'Morning-3840x2160.png' $manifest.background 'null' 'bgr24'
foreach ($layer in $manifest.layers) {
    $image = $layer.name + '.png'
    Convert-ArtworkBitmap $image $layer.color 'null' 'bgr24'
    Convert-ArtworkBitmap $image $layer.opacity 'alphaextract' 'gray'
}
