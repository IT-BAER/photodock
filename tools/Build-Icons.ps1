# Renders src/Photodock.App/Assets/Photodock.svg to PNG sizes and a multi-size Photodock.ico.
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
}
finally {
    Remove-Item -Recurse -Force $tmp
}
