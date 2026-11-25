$ErrorActionPreference='Stop'
$readerRoot=Split-Path -Parent $PSScriptRoot
$readerCompiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$readerPortableTest=Join-Path $PSScriptRoot 'PortableOcrTests.exe'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Drawing.dll /reference:System.Runtime.Serialization.dll "/out:$readerPortableTest" (Join-Path $readerRoot 'src\PortableOcr.cs') (Join-Path $readerRoot 'src\Settings.cs') (Join-Path $PSScriptRoot 'PortableOcrTests.cs')
if($LASTEXITCODE -ne 0) {throw '便携 OCR 测试编译失败'}
& $readerPortableTest $readerRoot
if($LASTEXITCODE -ne 0) {throw '便携 OCR 测试失败'}
$readerFaultRoot=Join-Path $env:TEMP ('持续朗读 OCR 故障验证 '+[Guid]::NewGuid().ToString('N'))
$readerFaultRuntime=Join-Path $readerFaultRoot 'ocr\runtime'
New-Item -ItemType Directory -Path $readerFaultRuntime -Force | Out-Null
& $readerCompiler /nologo /target:exe /utf8output /codepage:65001 "/out:$(Join-Path $readerFaultRuntime 'OcrWorker.exe')" (Join-Path $PSScriptRoot 'OcrWorkerStub.cs')
if($LASTEXITCODE -ne 0) {throw '故障组件编译失败'}
$readerFaultTest=Join-Path $PSScriptRoot 'OcrFaultTests.exe'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Drawing.dll "/out:$readerFaultTest" (Join-Path $readerRoot 'src\PortableOcr.cs') (Join-Path $PSScriptRoot 'OcrFaultTests.cs')
if($LASTEXITCODE -ne 0) {throw '故障测试编译失败'}
& $readerFaultTest $readerFaultRoot
if($LASTEXITCODE -ne 0) {throw 'OCR 故障处理测试失败'}
Write-Output "故障测试目录保留：$readerFaultRoot"
