[CmdletBinding()]
param([string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (!(Test-Path (Join-Path $framework 'csc.exe'))) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
}
$compiler = Join-Path $framework 'csc.exe'
$src = Join-Path $PSScriptRoot 'src'
$dist = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $PSScriptRoot 'dist' }
$null = New-Item -ItemType Directory -Force -Path $dist
$output = Join-Path $dist 'SoundDesk.exe'
$theme = Join-Path $src 'Theme.xaml'
$manifest = Join-Path $src 'app.manifest'
$icon = Join-Path $src 'SoundDesk.ico'
$wpf = 'WindowsBase', 'PresentationCore', 'PresentationFramework', 'UIAutomationTypes' | ForEach-Object {
    '/reference:' + (Join-Path $framework "WPF\$_.dll")
}
$sources = (Get-ChildItem -LiteralPath $src -Filter '*.cs' -File).FullName
& $compiler /nologo /utf8output /target:winexe /platform:anycpu /optimize+ /codepage:65001 /langversion:5 "/out:$output" "/win32manifest:$manifest" "/win32icon:$icon" "/resource:$theme,SoundDesk.Theme.xaml" /r:System.Xaml.dll /r:System.Drawing.dll $wpf $sources
if ($LASTEXITCODE) { throw "Compilation failed (exit $LASTEXITCODE)." }
Write-Output $output
