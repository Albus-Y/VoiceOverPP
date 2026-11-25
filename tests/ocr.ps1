$ErrorActionPreference='Stop'
$readerRoot=Split-Path -Parent $PSScriptRoot
$readerCompiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
. (Join-Path $readerRoot 'ocr-references.ps1')
$readerOcrTest=Join-Path $PSScriptRoot 'OcrEngineTests.exe'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Drawing.dll @readerOcrReferenceArgs "/out:$readerOcrTest" (Join-Path $readerRoot 'src\ScreenOcr.cs') (Join-Path $PSScriptRoot 'OcrEngineTests.cs')
if($LASTEXITCODE -ne 0){throw 'OCR 引擎测试编译失败'}
& $readerOcrTest
if($LASTEXITCODE -ne 0){throw 'OCR 引擎测试失败；需要本机已有中文 OCR 语言'}
$readerWorkflowTest=Join-Path $PSScriptRoot 'OcrWorkflowTests.exe'
$readerWorkflowSources=@('OcrReadingWorkflow.cs','RegionCaptureForm.cs','DesktopCapture.cs','OcrRegion.cs','Native.cs','Settings.cs' | ForEach-Object {Join-Path $readerRoot "src\$_"})
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Runtime.Serialization.dll @readerOcrReferenceArgs "/out:$readerWorkflowTest" @readerWorkflowSources (Join-Path $PSScriptRoot 'OcrWorkflowTests.cs')
if($LASTEXITCODE -ne 0){throw 'OCR 工作流测试编译失败'}
& $readerWorkflowTest
if($LASTEXITCODE -ne 0){throw 'OCR 工作流测试失败'}
Write-Output 'OCR 引擎与工作流测试通过；测试图片仅在内存中生成。'
