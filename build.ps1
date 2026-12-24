param([string]$OutPath=(Join-Path $PSScriptRoot 'SlicePort.exe'))
$ErrorActionPreference='Stop'
$framework=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$compiler=Join-Path $framework 'csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { throw '需要 64 位 Windows 和 .NET Framework 4.8。' }
$files=Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File | Select-Object -ExpandProperty FullName
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /unsafe /checked- /warn:4 "/out:$OutPath" "/resource:$PSScriptRoot\Main.xaml,Main.xaml" "/win32icon:$PSScriptRoot\SlicePort.ico" "/reference:$framework\WPF\PresentationFramework.dll" "/reference:$framework\WPF\WindowsBase.dll" "/reference:$framework\WPF\PresentationCore.dll" /reference:System.Xaml.dll $files
if ($LASTEXITCODE -ne 0) {throw '编译失败。'}
Get-Item -LiteralPath $OutPath | Select-Object FullName,Length
