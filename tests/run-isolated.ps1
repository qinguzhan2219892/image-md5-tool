$ErrorActionPreference='Stop'
$src=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\src')).Path
$mock=(New-Item -Path (Join-Path $PSScriptRoot 'isolated') -ItemType Directory -Force).FullName
foreach($n in ('App.cs','Batch.cs','ImageFormats.cs','Shell.cs','Display.cs','Picture.ico','app.manifest','Main.xaml','Logo.xaml')){Copy-Item -LiteralPath "$src\$n" -Destination $mock -Force}
$body=Get-Content -LiteralPath "$src\ImageClipboard.cs" -Raw -Encoding UTF8
$body=[regex]::Replace($body,'(?m)^.*\[DllImport\("user32.dll".*\r?\n','')
$body=[regex]::Replace($body,'\b(OpenClipboard|CloseClipboard|EmptyClipboard|GetClipboardData|SetClipboardData|RegisterClipboardFormat|IsClipboardFormatAvailable|GetClipboardSequenceNumber)\(','TestClipboard.$1(')
Set-Content -LiteralPath "$mock\ImageClipboard.cs" -Value $body -Encoding utf8
$body=Get-Content -LiteralPath "$mock\App.cs" -Raw -Encoding UTF8
$body=$body.Replace("ImageClipboard.GetClipboardSequenceNumber()","TestClipboard.GetClipboardSequenceNumber()").Replace("Clipboard.SetText(value)","TestClipboard.SetText(value)")
Set-Content -LiteralPath "$mock\App.cs" -Value $body -Encoding utf8
& "$PSScriptRoot\build.ps1" -Source $mock -TestShim -ShimSource "$PSScriptRoot\Mock.cs"
& "$PSScriptRoot\ShimTests.exe"
exit $LASTEXITCODE


