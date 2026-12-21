# Builds dist\StorageBuddy-<version>-win-portable.exe using the C# compiler that ships with Windows (.NET Framework 4.x).
# No SDK or downloads needed. The resulting exe is portable: copy it anywhere and run it.
param([string]$Out = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src  = Join-Path $root 'src'
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw 'C# compiler for .NET Framework 4.x not found.' }

# ---- generate the app icon (PNG-in-ICO) if it doesn't exist yet
$ico = Join-Path $src 'app.ico'
if (-not (Test-Path $ico)) {
    Add-Type -AssemblyName System.Drawing
    $sizes = 16, 32, 48, 256
    $pngs = @()
    foreach ($s in $sizes) {
        $bmp = New-Object System.Drawing.Bitmap $s, $s
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = 'AntiAlias'
        $g.Clear([System.Drawing.Color]::Transparent)
        $pad = [Math]::Max(1, [int]($s * 0.06))
        $rect = New-Object System.Drawing.RectangleF $pad, $pad, ($s - 2 * $pad), ($s - 2 * $pad)
        # pie: used (blue) vs free (light)
        $g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml('#dbe7f7'))), $rect)
        $g.FillPie((New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml('#257de0'))), $rect.X, $rect.Y, $rect.Width, $rect.Height, -90, 250)
        $g.FillPie((New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml('#f47230'))), $rect.X, $rect.Y, $rect.Width, $rect.Height, 160, 60)
        $hole = $s * 0.30
        $g.FillEllipse([System.Drawing.Brushes]::White, ($s - $hole) / 2, ($s - $hole) / 2, $hole, $hole)
        $g.Dispose()
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
        $pngs += , $ms.ToArray()
    }
    $out = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter $out
    $w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $s = $sizes[$i]; $dim = if ($s -ge 256) { 0 } else { $s }
        $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([UInt16]1); $w.Write([UInt16]32)
        $w.Write([UInt32]$pngs[$i].Length); $w.Write([UInt32]$offset)
        $offset += $pngs[$i].Length
    }
    foreach ($p in $pngs) { $w.Write($p) }
    $w.Flush()
    [System.IO.File]::WriteAllBytes($ico, $out.ToArray())
    Write-Host "Generated $ico"
}

$files = Get-ChildItem $src -Filter *.cs | ForEach-Object { $_.FullName }
# the version comes from src\Program.cs (AssemblyInformationalVersion), so the file name always matches the exe's version
$ver = [regex]::Match((Get-Content (Join-Path $src 'Program.cs') -Raw), 'AssemblyInformationalVersion\("([^"]+)"\)').Groups[1].Value
if (-not $ver) { throw 'Version not found in src\Program.cs' }
# one AnyCPU exe: runs on 64-bit, 32-bit and ARM Windows, so no architecture in the name
$exe = if ($Out) { $Out } else { Join-Path $dist "StorageBuddy-$ver-win-portable.exe" }
$cscArgs = @(
    '/nologo', '/target:winexe', '/optimize+', '/platform:anycpu', '/codepage:65001',
    "/out:$exe",
    "/win32icon:$ico",
    "/win32manifest:$(Join-Path $src 'app.manifest')",
    '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Management.dll', '/r:Microsoft.VisualBasic.dll'
) + $files

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "Build failed (exit $LASTEXITCODE)" }
$size = [Math]::Round((Get-Item $exe).Length / 1KB)
Write-Host "Built $exe ($size KB)"
