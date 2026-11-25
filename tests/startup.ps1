$ErrorActionPreference='Stop'
$readerRoot=Split-Path -Parent $PSScriptRoot
$readerCompiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$readerStartupExe=Join-Path $PSScriptRoot 'StartupTests.exe'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Xml.dll "/out:$readerStartupExe" (Join-Path $readerRoot 'src\Startup.cs') (Join-Path $PSScriptRoot 'StartupTests.cs')
if($LASTEXITCODE -ne 0){throw '启动测试编译失败'}
& $readerStartupExe $readerRoot
if($LASTEXITCODE -ne 0){throw '启动测试失败'}
