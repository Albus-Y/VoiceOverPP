param([Parameter(Mandatory=$true)][int]$X,[Parameter(Mandatory=$true)][int]$Y,[Parameter(Mandatory=$true)][int]$Width,[Parameter(Mandatory=$true)][int]$Height)
$ErrorActionPreference='Stop'
$readerRoot=Split-Path -Parent $PSScriptRoot
$readerCompiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
. (Join-Path $readerRoot 'ocr-references.ps1')
$readerOutput=Join-Path $PSScriptRoot 'ContinuousCaptureSmoke.exe'
$readerSources=@('DesktopCapture.cs','OcrRegion.cs','RegionCaptureForm.cs','Native.cs','Settings.cs','PortableOcr.cs','SubtitleTracker.cs','SubtitleWordBoundary.cs' | ForEach-Object {Join-Path $readerRoot "src\$_"})
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Runtime.Serialization.dll @readerOcrReferenceArgs "/win32manifest:$(Join-Path $readerRoot 'tests\test.manifest')" "/out:$readerOutput" @readerSources (Join-Path $PSScriptRoot 'ContinuousCaptureSmoke.cs')
if($LASTEXITCODE -ne 0){throw '持续捕获探针编译失败'}
Copy-Item -LiteralPath (Join-Path $readerRoot 'src\app.config') -Destination "$readerOutput.config" -Force
& $readerOutput $readerRoot $X $Y $Width $Height
if($LASTEXITCODE -ne 0){throw '持续捕获实机探针失败'}
