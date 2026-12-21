# Writes THIRD-PARTY-NOTICES.txt from the restored NuGet packages and the .NET SDK. Run it after a dependency changes.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$packages = Join-Path $env:USERPROFILE '.nuget\packages'
$assets = Get-Content (Join-Path $root 'src\Photodock.App\obj\project.assets.json') -Raw | ConvertFrom-Json -AsHashtable
function Get-Version($id) { ($assets.libraries.Keys | Where-Object { $_ -like "$id/*" } | Select-Object -First 1).Split('/')[1] }
$skia = Get-Version 'SkiaSharp'
$mit = (Get-Content (Join-Path $root 'LICENSE') -Raw) -replace 'Copyright \(c\).*', 'Copyright (c) .NET Foundation and Contributors'
$sections = @(
    , @("SkiaSharp $skia, Copyright (c) Xamarin, Inc. and Microsoft Corporation - MIT", (Get-Content "$packages\skiasharp\$skia\LICENSE.txt" -Raw))
    , @("Skia and the libraries inside libSkiaSharp", (Get-Content "$packages\skiasharp.nativeassets.win32\$skia\THIRD-PARTY-NOTICES.txt" -Raw))
    , @(".NET and Windows Forms, Copyright (c) .NET Foundation and Contributors - MIT; Microsoft.Data.Sqlite $(Get-Version 'Microsoft.Data.Sqlite') - MIT", ($mit + (Get-Content (Join-Path (Split-Path (Get-Command dotnet).Source) 'ThirdPartyNotices.txt') -Raw)))
    , @("SQLitePCLRaw $(Get-Version 'SQLitePCLRaw.core'), Copyright 2014-2025 SourceGear, LLC - Apache License 2.0", (Invoke-RestMethod 'https://www.apache.org/licenses/LICENSE-2.0.txt'))
    , @("SQLite $(Get-Version 'SQLite')", 'SQLite is in the public domain. See https://www.sqlite.org/copyright.html')
    , @("Windows App SDK $(Get-Version 'Microsoft.WindowsAppSDK.Base'), Copyright (c) Microsoft Corporation", (Get-Content "$packages\microsoft.windowsappsdk.base\$(Get-Version 'Microsoft.WindowsAppSDK.Base')\license.txt" -Raw))
)
$text = "Photodock uses the software below. Photodock itself is under the MIT license.`n"
foreach ($section in $sections) { $text += "`n$('=' * 100)`n$($section[0])`n$('=' * 100)`n`n$($section[1].Trim())`n" }
[IO.File]::WriteAllText((Join-Path $root 'THIRD-PARTY-NOTICES.txt'), $text.Replace("`r`n", "`n"))
