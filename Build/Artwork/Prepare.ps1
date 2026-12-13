# Build the optional Windows art pack from the lossless source plates.
param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
$project = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$art = Join-Path $project Artwork
$ffmpeg = (Get-ChildItem "$project/third_party/ffmpeg/*/bin/ffmpeg.exe" | Select-Object -First 1).FullName
if (!$ffmpeg) { throw 'Run Build/Windows/Video/Fetch-Codec.ps1 first.' }
$stamp = (Get-Item $PSCommandPath).LastWriteTimeUtc

function Export-Raster([string]$Source, [string]$Target, [string[]]$Options) {
    $inputFile = Get-Item -LiteralPath $Source
    if (Test-Path -LiteralPath $Target) {
        $outputTime = (Get-Item -LiteralPath $Target).LastWriteTimeUtc
        if ($outputTime -ge $inputFile.LastWriteTimeUtc -and $outputTime -ge $stamp) { return }
    }
    $folder = Split-Path -Parent $Target
    [void](New-Item -ItemType Directory -Force -Path $folder)
    $temporary = Join-Path $folder ('pending-' + [IO.Path]::GetFileName($Target))
    & $ffmpeg -nostdin -v error -y -i $Source -frames:v 1 @Options $temporary
    if ($LASTEXITCODE) { throw "Conversion failed for $Source" }
    Move-Item -LiteralPath $temporary -Destination $Target -Force
}

function Write-Metadata($Data, [string]$Path) {
    $json = ConvertTo-Json -InputObject $Data -Depth 8
    [IO.File]::WriteAllText($Path, $json)
}

$towns = Get-Content "$art/Locations/Towns.json" -Raw | ConvertFrom-Json
$plates = [ordered]@{}
foreach ($entry in $towns.PSObject.Properties) { $plates[$entry.Name] = $entry.Value.bg }
foreach ($file in Get-ChildItem "$art/Locations/*.png") {
    if ($file.BaseName -notmatch '^\d') { $plates[$file.BaseName] = $file.BaseName }
}
# Repeated ending frames use the same painting without the gameplay animation.
$endings = '18FORGOT','19REFUGE','25VALLEY','28DEVILS','29SIEGFR','31SWAMP','33CASTLE','40DEADLA','45ROOST','48OPPORT'
for ($i = 0; $i -lt $endings.Count; $i++) { $plates["END0$i"] = $endings[$i] }
$effects = @{}, @(106,81,10,20), @(57,88,7,21), @(29,44,11,11), @(84,79,7,7), @(29,40,11,11)
# Layout coordinates are expressed on the 480 x 270 review canvas.
$scale = 8
foreach ($id in $plates.Keys) {
    $dir = Join-Path $Destination $id
    $town = $towns.$id
    Export-Raster "$art/Locations/$($plates[$id]).png" "$dir/plate.bmp" @('-vf','scale=3840:2160:flags=lanczos','-pix_fmt','bgr24')
    $layers = @()
    if ($town) {
        $objects = @()
        foreach ($rect in $town.objects) {
            if ($rect.Count -notin 4, 6) { throw "Invalid town coordinates for $id, object $($objects.Count)" }
            $x, $y, $w, $h, $labelX, $labelY = $rect | ForEach-Object { $_ * $scale }
            if ($rect.Count -eq 4) {
                $labelX = $x + $w / 2
                $labelY = $y
            }
            $objects += [ordered]@{index=$objects.Count; x=$x; y=$y; width=$w; height=$h; labelX=$labelX; labelY=$labelY}
        }
        Write-Metadata @{version=1; resourceId=$id; objects=$objects} "$dir/town-layout.json"
    }
    # In the ending the two castle pennants appear in a single still pose.
    $bindings = if ($id -eq 'END06') { $towns.'33CASTLE' } else { $town }
    if ($bindings) {
        foreach ($effect in $bindings.effects) {
            $sequence, $x, $y, $w, $h = $effect
            $fw, $fh, $columns, $count = $effects[$sequence]
            Export-Raster "$art/Effects/$sequence.png" "$dir/$sequence.bmp" @('-pix_fmt','bgr24')
            Export-Raster "$art/Effects/$sequence.png" "$dir/$sequence-opacity.bmp" @('-vf','alphaextract','-pix_fmt','gray')
            $layers += [ordered]@{
                name="effect-$($layers.Count)"; color="$sequence.bmp"; opacity="$sequence-opacity.bmp"
                frameWidth=$fw; frameHeight=$fh; columns=$columns; frameCount=$count
                animationSlot=$(if ($town) { $layers.Count } else { -1 })
                x=$x*$scale; y=$y*$scale; width=$w*$scale; height=$h*$scale
            }
        }
    }
    Write-Metadata @{version=1; resourceId=$id; width=3840; height=2160; background='plate.bmp'; layers=$layers} "$dir/manifest.json"
}

foreach ($portrait in Get-ChildItem "$art/Portraits/*.png") {
    $id = $portrait.BaseName.Split('-')[0]
    Export-Raster $portrait.FullName "$Destination/Portraits/$id.bgra" @('-vf','scale=-1:960:flags=lanczos','-pix_fmt','bgra','-f','rawvideo')
}
$widths = Get-Content "$art/Battles/Widths.json" -Raw | ConvertFrom-Json
foreach ($battle in Get-ChildItem "$art/Battles/*.png") {
    $id = $battle.BaseName
    $width = [int]($widths.$id * 4.5)
    Export-Raster $battle.FullName "$Destination/Battles/$id.bgra" @('-vf',"scale=$width`:2160:flags=lanczos",'-pix_fmt','bgra','-f','rawvideo')
}
foreach ($sheet in Get-ChildItem "$art/Items/icons*.png") {
    $size = if ($sheet.BaseName -eq 'icons96') { '64:32' } else { '128:128' }
    Export-Raster $sheet.FullName "$Destination/Items/$($sheet.BaseName).bmp" @('-vf',"scale=$size`:flags=lanczos",'-pix_fmt','bgr24')
    $panelSize = if ($sheet.BaseName -eq 'icons96') { '192:96' } else { '384:384' }
    Export-Raster $sheet.FullName "$Destination/Panels/$($sheet.BaseName).bgra" @('-vf',"scale=$panelSize`:flags=lanczos",'-pix_fmt','bgra','-f','rawvideo')
}

# Dialogue face numbers and character-sheet indices are different. Pack by the latter.
$faces = @{ roland=1; mist=3; swallow=4; brian=5; emerald=2; tiger=8; eiren_wald=158 }
foreach ($hero in Get-Content "$project/Src/Core/Resources/Content/Atria2/Heroes.json" -Raw | ConvertFrom-Json) {
    if (!$faces.ContainsKey($hero.id)) { continue }
    $source = Get-Item "$art/Portraits/$($faces[$hero.id])-*.png"
    foreach ($size in '360:240','252:165') {
        $width = $size.Split(':')[0]
        $filter = "scale=$size`:force_original_aspect_ratio=decrease:flags=lanczos,format=rgba,pad=$size`:(ow-iw)/2:oh-ih:color=black@0"
        Export-Raster $source.FullName "$Destination/Panels/face$($hero.portrait)-$width.bgra" @('-vf',$filter,'-pix_fmt','bgra','-f','rawvideo')
    }
}
