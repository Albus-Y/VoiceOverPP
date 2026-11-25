$ErrorActionPreference='Stop'
$readerRoot=Split-Path -Parent $PSScriptRoot
$readerCompiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$readerTest=Join-Path $PSScriptRoot 'AutoModeTests.exe'
. (Join-Path $readerRoot 'ocr-references.ps1')
$readerSources=@(Get-ChildItem -LiteralPath (Join-Path $readerRoot 'src') -Filter '*.cs' | Where-Object Name -ne 'Program.cs' | ForEach-Object FullName)
$readerSources+=Join-Path $PSScriptRoot 'AutoModeTests.cs'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Runtime.Serialization.dll @readerOcrReferenceArgs "/win32manifest:$(Join-Path $readerRoot 'tests\test.manifest')" "/out:$readerTest" @readerSources
if($LASTEXITCODE -ne 0) {throw '自动模式整合测试编译失败'}
Copy-Item -LiteralPath (Join-Path $readerRoot 'src\app.config') -Destination "$readerTest.config" -Force
& $readerTest
if($LASTEXITCODE -ne 0) {throw '自动模式整合测试失败'}
