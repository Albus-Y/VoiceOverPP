$ErrorActionPreference = 'Stop'
$readerRoot = Split-Path -Parent $PSScriptRoot
$readerCompiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$readerUiExe = Join-Path $PSScriptRoot 'UiLayoutTests.exe'
$readerUiConfig = Join-Path $readerRoot 'src\app.config'
$readerUiManifest = Join-Path $readerRoot 'tests\test.manifest'
foreach ($readerRequired in @($readerCompiler, $readerUiConfig, $readerUiManifest)) {
    if (-not (Test-Path -LiteralPath $readerRequired)) { throw "缺少布局测试所需文件：$readerRequired" }
}
. (Join-Path $readerRoot 'ocr-references.ps1')
$readerUiSources = @(Get-ChildItem -LiteralPath (Join-Path $readerRoot 'src') -Filter '*.cs' |
    Where-Object Name -ne 'Program.cs' | ForEach-Object FullName)
$readerUiSources += Join-Path $PSScriptRoot 'UiLayoutTests.cs'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Runtime.Serialization.dll @readerOcrReferenceArgs "/win32manifest:$readerUiManifest" "/out:$readerUiExe" @readerUiSources
if ($LASTEXITCODE -ne 0) { throw 'UI 布局测试编译失败。' }
Copy-Item -LiteralPath $readerUiConfig -Destination "$readerUiExe.config" -Force
& $readerUiExe
if ($LASTEXITCODE -ne 0) { throw 'UI 布局测试失败。' }
