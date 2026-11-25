$ErrorActionPreference='Stop'
$readerRoot=Split-Path -Parent $PSScriptRoot
$readerCompiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$readerOutput=Join-Path $PSScriptRoot 'SubtitleTrackerTests.exe'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 "/out:$readerOutput" (Join-Path $readerRoot 'src\SubtitleTracker.cs') (Join-Path $PSScriptRoot 'SubtitleTrackerTests.cs')
if($LASTEXITCODE -ne 0){throw '字幕跟踪测试编译失败'}
& $readerOutput
if($LASTEXITCODE -ne 0){throw '字幕跟踪测试失败'}
