$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$framework=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$dir=New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot ("scratch-"+[Guid]::NewGuid().ToString("N")))
$exe=Join-Path $dir.FullName 'Smoke.exe'
$files=Get-ChildItem -LiteralPath $root -Filter '*.cs' -File | Select-Object -ExpandProperty FullName
& "$framework\csc.exe" /nologo /target:exe /main:Smoke /platform:x64 /optimize+ /unsafe "/out:$exe" "/resource:$root\Main.xaml,Main.xaml" "/reference:$framework\WPF\PresentationFramework.dll" "/reference:$framework\WPF\WindowsBase.dll" "/reference:$framework\WPF\PresentationCore.dll" /reference:System.Xaml.dll $files "$PSScriptRoot\Smoke.cs"
if ($LASTEXITCODE -ne 0) {throw 'Smoke test compilation failed'}
& $exe $dir.FullName
if ($LASTEXITCODE -ne 0) {throw 'Smoke test failed'}
Write-Output "Synthetic test data saved in $($dir.FullName)"
