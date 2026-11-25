$ErrorActionPreference='Stop'
$readerRoot=Split-Path -Parent $PSScriptRoot
$readerCompiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$readerSources=@('Vocalizer.cs','Audio.cs','Settings.cs','Speech.cs' | ForEach-Object {Join-Path (Join-Path $readerRoot 'src') $_})
$readerTest=Join-Path $PSScriptRoot 'StreamingSpeechTests.exe'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Runtime.Serialization.dll "/out:$readerTest" @readerSources (Join-Path $PSScriptRoot 'StreamingSpeechTests.cs')
if($LASTEXITCODE -ne 0) {throw '增量语音队列测试编译失败'}
& $readerTest
if($LASTEXITCODE -ne 0) {throw '增量语音队列测试失败'}
