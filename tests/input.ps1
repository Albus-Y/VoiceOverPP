$ErrorActionPreference='Stop'
$readerRoot=Split-Path -Parent $PSScriptRoot
$readerCompiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$readerInputExe=Join-Path $PSScriptRoot 'KeyboardInputTests.exe'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Runtime.Serialization.dll /reference:System.Windows.Forms.dll "/out:$readerInputExe" (Join-Path $readerRoot 'src\Native.cs') (Join-Path $readerRoot 'src\Settings.cs') (Join-Path $PSScriptRoot 'KeyboardInputTests.cs')
if($LASTEXITCODE -ne 0){throw '输入测试编译失败'}
& $readerInputExe
if($LASTEXITCODE -ne 0){throw '输入通道测试失败'}
