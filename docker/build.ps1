# Publish linux-x64, bake Fonts/Extensions/Filters, build the NAS image, optional tar.
# LibVLC is included by default. Smaller image without the VLC player: -SkipVlc
param(
    [switch]$Tar,
    [switch]$SkipVlc,
    [string]$Image = "verpixeld:nas"
)

$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$cmRoot = Join-Path (Split-Path $root -Parent) "CanvasManagement"
$projects = @("verpixeld.Wall", "verpixeld.Orchestrator") | ForEach-Object { Join-Path $root "$_\$_.csproj" }
$out = Join-Path $PSScriptRoot "publish"

Write-Host "Publishing linux-x64 (SkipNative=true, no GPIO .so)..."
if (Test-Path $out) { Remove-Item $out -Recurse -Force }   # nothing from an older layout gets into the image
foreach ($project in $projects) {
    # One after the other into one folder: verpixeld.dll starts verpixeld.Wall.dll next to it, once per wall.
    dotnet publish $project -c Release -r linux-x64 --self-contained false `
        -p:SkipNative=true -p:PublishReadyToRun=false `
        -o $out
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

$fontSrc = Join-Path $cmRoot "Fonts"
if (Test-Path $fontSrc) {
    $fontOut = Join-Path $out "Fonts"
    New-Item -ItemType Directory -Path $fontOut -Force | Out-Null
    $fonts = Get-ChildItem $fontSrc -Filter *.bdf
    foreach ($f in $fonts) { Copy-Item $f.FullName -Destination $fontOut -Force }
    Write-Host "Copied $($fonts.Count) BDF font(s) from $fontSrc"
    # Optional Material Design Icons for the Home Assistant tiles, as in deploy.ps1: kept next to the BDF
    # fonts on this machine only (not in git). Without them the tiles draw their own simpler icons.
    $mdi = @("materialdesignicons-webfont.ttf", "MaterialDesignIcons.ttf", "mdi.ttf", "mdi-meta.json", "meta.json", "materialdesignicons.json") |
        ForEach-Object { Join-Path $fontSrc $_ } | Where-Object { Test-Path $_ }
    foreach ($f in $mdi) { Copy-Item $f -Destination $fontOut -Force }
    if ($mdi) { Write-Host "Copied the Material Design Icons for the Home Assistant tiles" }
    else { Write-Host "No Material Design Icons in $fontSrc - Home Assistant tiles use their drawn icons" }
} else {
    Write-Warning "No BDF source at $fontSrc - LED text will have no fonts."
}

# Same layout as CanvasManagement/deploy.ps1: unique plugin DLLs under Extensions/<name>/ and Filters/.
$appDlls = New-Object System.Collections.Generic.HashSet[string]
Get-ChildItem $out -Filter *.dll | ForEach-Object { [void]$appDlls.Add($_.Name) }

function Publish-Plugin($projPath, $destRoot) {
    $name = [System.IO.Path]::GetFileNameWithoutExtension($projPath)
    Write-Host "  publishing $name"
    $tmp = Join-Path $destRoot ("_tmp_" + $name)
    if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }

    $log = dotnet publish $projPath -c Release -o $tmp --nologo
    if ($LASTEXITCODE -ne 0) {
        # An image without one of its plugins looks fine until somebody misses it.
        $log | Select-String "error" | Select-Object -First 5 | ForEach-Object { Write-Host $_ }
        throw "publish failed: $name - no image was built"
    }

    $dest = Join-Path $destRoot $name
    New-Item -ItemType Directory -Path $dest -Force | Out-Null
    $copied = 0
    Get-ChildItem $tmp -Filter *.dll | Where-Object { -not $appDlls.Contains($_.Name) } | ForEach-Object {
        Copy-Item $_.FullName -Destination $dest -Force
        $copied++
    }
    Remove-Item $tmp -Recurse -Force
    if ($copied -eq 0) {
        Remove-Item $dest -Recurse -Force
        Write-Host "    (no plugin output - skipped)"
    } else {
        Write-Host "    copied $copied dll(s)"
    }
}

$extDir = Join-Path $cmRoot "Extensions"
if (Test-Path $extDir) {
    Write-Host "Collecting extensions..."
    $extOut = Join-Path $out "Extensions"
    New-Item -ItemType Directory -Path $extOut -Force | Out-Null
    Get-ChildItem $extDir -Recurse -Filter *.csproj | ForEach-Object {
        Publish-Plugin $_.FullName $extOut
    }
}

$filterDir = Join-Path $cmRoot "Filters"
if (Test-Path $filterDir) {
    Write-Host "Collecting filters..."
    $filterOut = Join-Path $out "Filters"
    New-Item -ItemType Directory -Path $filterOut -Force | Out-Null
    Get-ChildItem $filterDir -Recurse -Filter *.csproj | ForEach-Object {
        Publish-Plugin $_.FullName $filterOut
    }
}

$vlc = if ($SkipVlc) { "0" } else { "1" }
Write-Host "Building $Image (VLC=$vlc)..."
$started = Get-Date
# --load: with a docker-container buildx builder active, a plain build stays in the build cache and the old
# image would be saved to the tar.
docker build --load --pull --build-arg "VLC=$vlc" --build-arg "YTDLP_REFRESH=$(Get-Date -Format yyyy-MM-dd)" -t $Image -f (Join-Path $PSScriptRoot "Dockerfile") $PSScriptRoot
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$created = [DateTime]::Parse((docker image inspect $Image --format "{{.Created}}"))
if ($created -lt (Get-ChildItem $out -Recurse -File | Measure-Object LastWriteTime -Maximum).Maximum) {
    Write-Error "The image $Image ($created) is older than the published files: the build did not reach the local image store."
    exit 1
}

if ($Tar) {
    $tarPath = Join-Path $PSScriptRoot "verpixeld-nas.tar"
    Write-Host "Saving $tarPath ..."
    docker save $Image -o $tarPath
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Write-Host "Portainer: Images -> Import -> $tarPath"
}

Write-Host "Done. Compose: docker/docker-compose.yml"
