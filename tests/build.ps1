param(
    [string]$Source = (Join-Path $PSScriptRoot 'isolated'),
    [switch]$TestShim,
    [string]$ShimSource
)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$refs = @('/nologo', '/codepage:65001', '/optimize+', '/platform:anycpu', '/warn:4', '/r:System.Xaml.dll')
foreach ($lib in 'WindowsBase', 'PresentationCore', 'PresentationFramework') {
    $refs += "/r:$framework\WPF\$lib.dll"
}
$out = Join-Path $PSScriptRoot 'ClipTests.exe'
$test = Join-Path $PSScriptRoot 'ClipTests.cs'
$common = @('/win32icon:Picture.ico', '/win32manifest:app.manifest', '/resource:Main.xaml,Main.xaml', '/resource:Logo.xaml,Logo.xaml', '/resource:Picture.ico,Picture.ico', 'App.cs', 'ImageFormats.cs', 'Batch.cs', 'Shell.cs', 'Display.cs', 'ImageClipboard.cs')
if (!$TestShim -or !$ShimSource) {throw "This suite requires the in-memory clipboard shim."}
if ($TestShim) {
    $out = Join-Path $PSScriptRoot 'ShimTests.exe'
    $common += '/define:TEST_SHIM'
    if ($ShimSource) { $common += (Resolve-Path -LiteralPath $ShimSource).Path }
    if ((Get-Content -LiteralPath (Join-Path $Source 'ImageClipboard.cs') -Raw) -match 'extern\s+\w+\s+(OpenClipboard|EmptyClipboard|SetClipboardData|GetClipboardData)\s*\(') {
        throw 'Use -Source with the in-memory implementation of ImageClipboard.cs'
    }
}
Push-Location -LiteralPath $Source
try {
    & $compiler @refs '/target:exe' '/main:ImageCopy.ClipTests' "/out:$out" @common $test
    if ($LASTEXITCODE -ne 0) {throw 'Clipboard test build failed'}
} finally { Pop-Location }

