$ErrorActionPreference='Stop'
$readerRoot=Split-Path -Parent $PSScriptRoot
$readerCompiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
. (Join-Path $readerRoot 'ocr-references.ps1')
$readerSources=@('OcrReadingWorkflow.cs','RegionCaptureForm.cs','DesktopCapture.cs','OcrRegion.cs','Native.cs','Settings.cs' | ForEach-Object {Join-Path $readerRoot "src\$_"})
$readerOutput=Join-Path $PSScriptRoot 'OcrRegionTests.exe'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Runtime.Serialization.dll @readerOcrReferenceArgs "/out:$readerOutput" @readerSources (Join-Path $PSScriptRoot 'OcrRegionTests.cs')
if($LASTEXITCODE -ne 0){throw '固定区域测试编译失败'}
& $readerOutput
if($LASTEXITCODE -ne 0){throw '固定区域测试失败'}
