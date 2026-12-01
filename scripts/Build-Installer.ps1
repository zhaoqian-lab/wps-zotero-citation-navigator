[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$addin = Join-Path $root 'src\addin'
$windows = Join-Path $root 'src\windows'
$config = Get-Content -LiteralPath (Join-Path $addin 'package.json') -Raw | ConvertFrom-Json
$version = [version]$config.version
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) {
    throw 'Windows .NET Framework 4.x compiler was not found.'
}

$output = Join-Path $root 'build'
$stage = Join-Path $output ('package-' + [guid]::NewGuid().ToString('N'))
$sourceBundle = Join-Path $stage '源码'
[void](New-Item -ItemType Directory -Path $sourceBundle -Force)
$bridge = Join-Path $output 'GestureBridge.exe'
$installer = Join-Path $stage '安装引文跳转.exe'
$combined = Join-Path $output 'main.js'
$assets = @('ribbon.xml','choose.html','index.html','images/jump-to-reference.png','images/return-to-citation.png')

& $compiler /nologo /target:winexe /platform:anycpu /optimize+ "/out:$bridge" (Join-Path $windows 'GestureBridge.cs')
if ($LASTEXITCODE -ne 0) { throw 'GestureBridge compilation failed.' }

$main = [IO.File]::ReadAllText((Join-Path $addin 'main.js')).TrimEnd()
$icons = [IO.File]::ReadAllText((Join-Path $addin 'ribbon-icons.js'))
[IO.File]::WriteAllText($combined, $main + "`n`n" + $icons)

$compilerArgs = @(
    '/nologo','/target:winexe','/platform:anycpu','/optimize+',
    '/reference:Microsoft.CSharp.dll','/reference:System.Windows.Forms.dll',
    ('/win32manifest:' + (Join-Path $windows 'Setup.manifest')),
    "/resource:$combined,payload/js/main.js",
    "/resource:$bridge,payload/GestureBridge.exe",
    "/out:$installer"
)
foreach ($file in $assets) {
    $compilerArgs += '/resource:' + (Join-Path $addin $file) + ',payload/' + $file
}
& $compiler @compilerArgs (Join-Path $windows 'NavigationSetup.cs')
if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }

Copy-Item -Path (Join-Path $windows '*') -Destination $sourceBundle
$guide = Join-Path $stage '安装教程.txt'
Copy-Item -LiteralPath (Join-Path $root 'docs\安装教程.txt') -Destination $guide
$archive = Join-Path $output "wps-zotero-citation-navigator-$version-windows.zip"
Compress-Archive -LiteralPath $installer,$guide,$sourceBundle -DestinationPath $archive -Force
Get-Item -LiteralPath $archive
