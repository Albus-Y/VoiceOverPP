$ErrorActionPreference='Stop'
$readerRoot=Split-Path -Parent $PSScriptRoot
$readerCompiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
. (Join-Path $readerRoot 'ocr-references.ps1')
$readerTest=Join-Path $PSScriptRoot 'DesktopCaptureTests.exe'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll @readerOcrReferenceArgs "/out:$readerTest" (Join-Path $readerRoot 'src\DesktopCapture.cs') (Join-Path $PSScriptRoot 'DesktopCaptureTests.cs')
if($LASTEXITCODE -ne 0){throw '桌面捕获测试编译失败'}
& $readerTest
if($LASTEXITCODE -ne 0){throw '桌面捕获测试失败；需已解锁的交互式 Windows 桌面'}
