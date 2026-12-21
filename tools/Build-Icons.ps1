# Renders src/Photodock.App/Assets/Photodock.svg to PNG sizes, a multi-size Photodock.ico and the MSIX tile images.
# Needs resvg on PATH (cargo install resvg).
$ErrorActionPreference = 'Stop'
$assets = Join-Path $PSScriptRoot '..\src\Photodock.App\Assets' | Resolve-Path
$svg = Join-Path $assets 'Photodock.svg'
$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$tmp = New-Item -ItemType Directory -Force (Join-Path ([IO.Path]::GetTempPath()) "photodock-icons-$PID")
try {
    $images = foreach ($s in $sizes) {
        $png = Join-Path $tmp "$s.png"
        resvg -w $s -h $s $svg $png
        if ($LASTEXITCODE -ne 0) { throw "resvg failed for $s px" }
        , [IO.File]::ReadAllBytes($png)
    }
    Copy-Item (Join-Path $tmp '256.png') (Join-Path $assets 'Photodock-256.png') -Force

    # ICO with PNG-compressed entries: 6-byte header, 16-byte directory entry per image, then the PNG data.
    $out = [IO.MemoryStream]::new(); $w = [IO.BinaryWriter]::new($out)
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $s = $sizes[$i]; $len = $images[$i].Length
        $w.Write([byte]($s % 256)); $w.Write([byte]($s % 256)); $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$len); $w.Write([uint32]$offset)
        $offset += $len
    }
    foreach ($img in $images) { $w.Write($img) }
    [IO.File]::WriteAllBytes((Join-Path $assets 'Photodock.ico'), $out.ToArray())

    # MSIX images: name, width, height, logo size. The logo is centered on a transparent canvas.
    $tiles = New-Item -ItemType Directory -Force (Join-Path $assets 'Tiles')
    $logo = [xml](Get-Content $svg -Raw)
    $images = @(
        , @('StoreLogo.scale-100', 50, 50, 50)
        , @('StoreLogo.scale-200', 100, 100, 100)
        , @('Square44x44Logo.scale-100', 44, 44, 44)
        , @('Square44x44Logo.scale-200', 88, 88, 88)
        , @('Square150x150Logo.scale-100', 150, 150, 96)
        , @('Square150x150Logo.scale-200', 300, 300, 192)
        , @('Wide310x150Logo.scale-200', 620, 300, 192)
        , @('SplashScreen.scale-200', 1240, 600, 256)
    )
    foreach ($s in 16, 24, 32, 48, 256) {
        foreach ($form in '', '_altform-unplated', '_altform-lightunplated') { $images += , @("Square44x44Logo.targetsize-$s$form", $s, $s, $s) }
    }
    foreach ($image in $images) {
        $name, $width, $height, $size = $image
        $root = $logo.DocumentElement
        $root.SetAttribute('x', ($width - $size) / 2); $root.SetAttribute('y', ($height - $size) / 2)
        $root.SetAttribute('width', $size); $root.SetAttribute('height', $size)
        $canvas = Join-Path $tmp 'canvas.svg'
        [IO.File]::WriteAllText($canvas, "<svg xmlns=`"http://www.w3.org/2000/svg`" width=`"$width`" height=`"$height`">$($root.OuterXml)</svg>")
        resvg $canvas (Join-Path $tiles "$name.png")
        if ($LASTEXITCODE -ne 0) { throw "resvg failed for $name" }
    }
}
finally {
    Remove-Item -Recurse -Force $tmp
}
