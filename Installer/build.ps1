# Makes Builds\Safehouse-VERSION-Setup.exe from the zip that the release build makes.
# Needs nothing installed: it uses the C# compiler that comes with Windows.
#   powershell -ExecutionPolicy Bypass -File Installer\build.ps1 [-Zip path] [-Out path]
param([string]$Zip, [string]$Out)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$settings = Get-Content (Join-Path $root 'ProjectSettings\ProjectSettings.asset')
$version = (($settings | Where-Object { $_ -match '^  bundleVersion:' }) -split ':')[1].Trim()
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "bundleVersion must look like 1.0.0, not $version" }
if (-not $Zip) { $Zip = Join-Path $root "Builds\Safehouse-$version-win64.zip" }
if (-not $Out) { $Out = Join-Path $root "Builds\Safehouse-$version-Setup.exe" }
if (-not (Test-Path -LiteralPath $Zip)) { throw "Build and zip the game first: $Zip is missing." }

$work = Join-Path ([IO.Path]::GetTempPath()) ('safehouse-setup-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
try {
    # the icon: an .ico that holds the 256x256 png as it is
    $png = [IO.File]::ReadAllBytes((Join-Path $root 'Assets\_Project\UI\AppIcon.png'))
    $head = [byte[]](0,0, 1,0, 1,0, 0,0,0,0, 1,0, 32,0) + [BitConverter]::GetBytes([int]$png.Length) + [BitConverter]::GetBytes([int]22)
    $icon = Join-Path $work 'app.ico'
    [IO.File]::WriteAllBytes($icon, [byte[]]($head + $png))

    $info = Join-Path $work 'Info.cs'
    "using System.Reflection;`n[assembly: AssemblyVersion(`"$version.0`")]`n[assembly: AssemblyFileVersion(`"$version.0`")]`n" +
        "[assembly: AssemblyProduct(`"Safehouse`")]`n[assembly: AssemblyTitle(`"Safehouse Setup`")]" | Out-File $info -Encoding utf8

    $csc = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $common = @('/nologo', '/target:winexe', '/platform:anycpu', '/optimize+', "/win32icon:$icon",
        "/win32manifest:$(Join-Path $PSScriptRoot 'app.manifest')", '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll',
        '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll', '/r:System.Core.dll')
    $source = Join-Path $PSScriptRoot 'Setup.cs'
    $uninstall = Join-Path $work 'uninstall.exe'
    & $csc $common '/define:UNINSTALLER' "/out:$uninstall" $source $info
    if ($LASTEXITCODE -ne 0) { throw 'The uninstaller did not compile.' }
    & $csc $common "/out:$Out" "/resource:$Zip,game.zip" "/resource:$uninstall,uninstall.exe" $source $info
    if ($LASTEXITCODE -ne 0) { throw 'The installer did not compile.' }
    Write-Output "Made $Out"
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force
}
