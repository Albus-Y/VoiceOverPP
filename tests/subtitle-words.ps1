$ErrorActionPreference='Stop'
$readerRoot=Split-Path -Parent $PSScriptRoot
$readerCompiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
. (Join-Path $readerRoot 'ocr-references.ps1')
$readerOutput=Join-Path $PSScriptRoot 'SubtitleWordBoundaryTests.exe'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 @readerOcrReferenceArgs "/out:$readerOutput" (Join-Path $readerRoot 'src\SubtitleWordBoundary.cs') (Join-Path $PSScriptRoot 'SubtitleWordBoundaryTests.cs')
if($LASTEXITCODE -ne 0){throw '系统分词测试编译失败'}
& $readerOutput
if($LASTEXITCODE -ne 0){throw '系统分词测试失败'}
