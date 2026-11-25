$ErrorActionPreference='Stop'
$readerRoot=Split-Path -Parent $PSScriptRoot
$readerCompiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$readerOutput=Join-Path $PSScriptRoot 'AutoOcrWorkflowTests.exe'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Drawing.dll "/out:$readerOutput" (Join-Path $readerRoot 'src\AutoOcrWorkflow.cs') (Join-Path $PSScriptRoot 'AutoOcrWorkflowTests.cs')
if($LASTEXITCODE -ne 0){throw '自动 OCR 工作流测试编译失败'}
& $readerOutput
if($LASTEXITCODE -ne 0){throw '自动 OCR 工作流测试失败'}
