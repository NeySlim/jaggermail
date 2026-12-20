<#
.SYNOPSIS
Regenere les images de Jaggermail a partir de logo/*.svg.
.DESCRIPTION
Pour chaque image de marque de Wino, dessine notre icone au meme endroit et a la meme taille, puis
l'enregistre sous Assets/. La compilation remplace les images de Wino par celles-ci ; les originaux
ne sont jamais modifies. A relancer si un logo change ou si Wino ajoute de nouvelles tailles.

powershell -NoProfile -ExecutionPolicy Bypass -File branding/jaggermail/build-artwork.ps1
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$source = Join-Path $root 'src\Wino.Mail.WinUI\Assets'
$output = Join-Path $PSScriptRoot 'Assets'
$inv = [Globalization.CultureInfo]::InvariantCulture

function ConvertTo-Brush([string]$Color) {
    $brush = New-Object Windows.Media.SolidColorBrush ([Windows.Media.ColorConverter]::ConvertFromString($Color))
    $brush.Freeze(); $brush
}

function ConvertTo-Number([string]$Text) { if ($Text) { [double]::Parse($Text, $inv) } else { 0.0 } }

# Les logos n'utilisent que rect, circle et path, avec des couleurs unies.
function Read-Logo([string]$Name) {
    $svg = New-Object xml
    $svg.Load((Join-Path $PSScriptRoot "logo\$Name.svg"))
    $group = New-Object Windows.Media.DrawingGroup
    foreach ($node in $svg.DocumentElement.ChildNodes) {
        switch ($node.LocalName) {
            'rect' {
                $box = New-Object Windows.Rect (ConvertTo-Number $node.GetAttribute('x')), (ConvertTo-Number $node.GetAttribute('y')), (ConvertTo-Number $node.GetAttribute('width')), (ConvertTo-Number $node.GetAttribute('height'))
                $radius = ConvertTo-Number $node.GetAttribute('rx')
                $shape = New-Object Windows.Media.RectangleGeometry $box, $radius, $radius
            }
            'circle' {
                $radius = ConvertTo-Number $node.GetAttribute('r')
                $center = New-Object Windows.Point (ConvertTo-Number $node.GetAttribute('cx')), (ConvertTo-Number $node.GetAttribute('cy'))
                $shape = New-Object Windows.Media.EllipseGeometry $center, $radius, $radius
            }
            'path' { $shape = [Windows.Media.Geometry]::Parse($node.GetAttribute('d')) }
            default { throw "Element SVG non gere dans ${Name}: $($node.LocalName)" }
        }
        $fill = $null; $pen = $null
        if ($node.GetAttribute('fill') -ne 'none') { $fill = ConvertTo-Brush $node.GetAttribute('fill') }
        if ($node.GetAttribute('stroke')) {
            $pen = New-Object Windows.Media.Pen (ConvertTo-Brush $node.GetAttribute('stroke')), (ConvertTo-Number $node.GetAttribute('stroke-width'))
            $pen.StartLineCap = $pen.EndLineCap = 'Round'; $pen.LineJoin = 'Round'
        }
        $group.Children.Add((New-Object Windows.Media.GeometryDrawing $fill, $pen, $shape))
    }
    $group.Freeze(); $group
}

function New-Image([Windows.Media.DrawingGroup]$Logo, [int]$Width, [int]$Height, [double]$Size, [switch]$Unread) {
    $visual = New-Object Windows.Media.DrawingVisual
    $context = $visual.RenderOpen()
    $matrix = New-Object Windows.Media.Matrix ($Size / 96), 0, 0, ($Size / 96), (($Width - $Size) / 2), (($Height - $Size) / 2)
    $context.PushTransform((New-Object Windows.Media.MatrixTransform $matrix))
    $context.DrawDrawing($Logo)
    if ($Unread) {
        $center = New-Object Windows.Point 68, 68
        $context.DrawEllipse((ConvertTo-Brush '#FFFFFF'), $null, $center, 25, 25)
        $context.DrawEllipse((ConvertTo-Brush '#E5432D'), $null, $center, 19, 19)
    }
    $context.Pop(); $context.Close()
    $bitmap = New-Object Windows.Media.Imaging.RenderTargetBitmap $Width, $Height, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = New-Object IO.MemoryStream
    $encoder.Save($stream)
    , $stream.ToArray()
}

# Taille de l'image et cote du logo d'origine (partie opaque), pour garder les marges prevues par Windows.
function Measure-Original([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try { $frame = [Windows.Media.Imaging.BitmapDecoder]::Create($stream, 'None', 'OnLoad').Frames[0] } finally { $stream.Dispose() }
    $image = New-Object Windows.Media.Imaging.FormatConvertedBitmap $frame, ([Windows.Media.PixelFormats]::Bgra32), $null, 0
    $w = $image.PixelWidth; $h = $image.PixelHeight
    $pixels = New-Object byte[] ($w * $h * 4)
    $image.CopyPixels($pixels, $w * 4, 0)
    # Le logo est centre : la ligne et la colonne du milieu suffisent.
    $middle = [int][Math]::Floor($h / 2); $left = 0
    while ($left -lt $w / 2 -and $pixels[($middle * $w + $left) * 4 + 3] -le 127) { $left++ }
    if ($left -ge $w / 2) { throw "Logo introuvable dans $Path" }
    [pscustomobject]@{ Width = $w; Height = $h; Size = $w - 2 * $left }
}

function Save-File([string]$Relative, [byte[]]$Bytes) {
    $path = Join-Path $output $Relative
    [void][IO.Directory]::CreateDirectory((Split-Path $path))
    [IO.File]::WriteAllBytes($path, $Bytes)
}

function New-Icon([Windows.Media.DrawingGroup]$Logo, [switch]$Unread) {
    $sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
    $frames = foreach ($size in $sizes) { , (New-Image $Logo $size $size $size -Unread:$Unread) }
    $stream = New-Object IO.MemoryStream
    $writer = New-Object IO.BinaryWriter $stream
    $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $side = [byte]($sizes[$i] % 256)
        $writer.Write($side); $writer.Write($side); $writer.Write([uint16]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32)
        $writer.Write([uint32]$frames[$i].Length); $writer.Write([uint32]$offset)
        $offset += $frames[$i].Length
    }
    foreach ($frame in $frames) { $writer.Write([byte[]]$frame) }
    , $stream.ToArray()
}

$logos = @{}
foreach ($name in 'Mail', 'Calendar', 'People', 'ToDo') { $logos[$name] = Read-Logo $name }

if (Test-Path $output) { Remove-Item -LiteralPath $output -Recurse -Force }
$count = 0
foreach ($name in $logos.Keys) {
    foreach ($file in Get-ChildItem (Join-Path $source "AppEntries\${name}Assets") -Filter *.png) {
        $m = Measure-Original $file.FullName
        Save-File "AppEntries\${name}Assets\$($file.Name)" (New-Image $logos[$name] $m.Width $m.Height $m.Size); $count++
    }
    Save-File "AppEntries\$name.svg" ([IO.File]::ReadAllBytes((Join-Path $PSScriptRoot "logo\$name.svg"))); $count++
}
foreach ($file in @(Get-ChildItem $source -Filter 'StoreLogo*.png') + @(Get-Item (Join-Path $source 'WinoLogo.png'))) {
    $m = Measure-Original $file.FullName
    Save-File $file.Name (New-Image $logos.Mail $m.Width $m.Height $m.Size); $count++
}
# Linux reprend les marges des icones macOS de Wino.
foreach ($size in 16, 32, 64, 128, 256, 512) {
    $original = if ($size -eq 64) { "icon_32x32@2x.png" } else { "icon_${size}x${size}.png" }
    $m = Measure-Original (Join-Path $root "src\Wino.Mail.MacOS\Assets.xcassets\AppIcon.appiconset\$original")
    $path = Join-Path $PSScriptRoot "linux\icons\icon_${size}x${size}.png"
    [void][IO.Directory]::CreateDirectory((Split-Path $path))
    [IO.File]::WriteAllBytes($path, (New-Image $logos.Mail $m.Width $m.Height $m.Size)); $count++
    "Linux $size : logo de $($m.Size)"
}
Save-File 'AppEntries\Wino.svg' ([IO.File]::ReadAllBytes((Join-Path $PSScriptRoot 'logo\Mail.svg'))); $count++
Save-File 'Wino_Icon.ico' (New-Icon $logos.Mail); $count++
Save-File 'Wino_Icon_Unread.ico' (New-Icon $logos.Mail -Unread); $count++
"$count fichiers dans $output"
