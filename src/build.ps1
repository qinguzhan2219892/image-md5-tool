param([switch]$IconOnly,[switch]$NoLogo,[switch]$MakeTests,[string]$Target="ImageCopy.exe")
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$refs = @('/nologo','/codepage:65001','/optimize+','/platform:anycpu','/warn:4','/r:System.Xaml.dll')
foreach ($lib in 'WindowsBase','PresentationCore','PresentationFramework') {
    $refs += "/r:$framework\WPF\$lib.dll"
}
if (-not $NoLogo) {
    & $compiler @refs /target:exe /out:MakeIcon.exe MakeIcon.cs
    if ($LASTEXITCODE -ne 0) {throw "Icon build failed"}
    & .\MakeIcon.exe
    if ($LASTEXITCODE -ne 0) {throw "Icon render failed"}
}
if ($IconOnly) {return}
$common = @('/win32icon:Picture.ico','/win32manifest:app.manifest','/resource:Main.xaml,Main.xaml','/resource:Logo.xaml,Logo.xaml','/resource:Picture.ico,Picture.ico','App.cs','ImageFormats.cs','Batch.cs','Shell.cs','Display.cs','ImageClipboard.cs')
& $compiler @refs /target:winexe "/out:$Target" @common
if ($LASTEXITCODE -ne 0) {throw "Program build failed"}
if ($MakeTests) {
    & $compiler @refs /target:exe /out:InterfaceCheck.exe /main:ImageCopy.InterfaceCheck /define:UITEST @common InterfaceCheck.cs
    if ($LASTEXITCODE -ne 0) {throw "Interface build failed"}
}
