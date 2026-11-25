param([switch]$SkipDesktopCapture,[string]$PackageArchive)
$ErrorActionPreference='Stop'
$readerRoot=Split-Path -Parent $PSScriptRoot
$readerDestination=Join-Path $env:TEMP ('持续朗读 独立验证 '+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $readerDestination | Out-Null
if($PackageArchive) {
    $readerArchive=(Get-Item -LiteralPath $PackageArchive).FullName
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($readerArchive,$readerDestination)
    $readerTopLevel=@(Get-ChildItem -LiteralPath $readerDestination -Force)
    if($readerTopLevel.Count -ne 1 -or -not $readerTopLevel[0].PSIsContainer -or $readerTopLevel[0].Name -ne 'VoiceOverPP') {throw '发行包必须只包含 VoiceOverPP 顶层目录'}
    $readerDestination=Join-Path $readerDestination 'VoiceOverPP'
    if(Test-Path -LiteralPath (Join-Path $readerDestination 'settings.json')) {throw '发行包不得携带个人设置'}
    & (Join-Path $readerRoot 'verify-package.ps1') -PackageRoot $readerDestination
} else {
Copy-Item -LiteralPath (Join-Path $readerRoot 'resources') -Destination $readerDestination -Recurse
Copy-Item -LiteralPath (Join-Path $readerRoot 'ocr') -Destination $readerDestination -Recurse
Copy-Item -LiteralPath (Join-Path $readerRoot 'help') -Destination $readerDestination -Recurse
Copy-Item -LiteralPath (Join-Path $readerRoot 'VoiceOver++.exe') -Destination $readerDestination
Copy-Item -LiteralPath (Join-Path $readerRoot 'VoiceOver++.exe.config') -Destination $readerDestination
}
$readerCompiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Runtime.Serialization.dll "/out:$(Join-Path $readerDestination 'PackageProbe.exe')" (Join-Path $readerRoot 'src\Vocalizer.cs') (Join-Path $readerRoot 'src\Settings.cs') (Join-Path $PSScriptRoot 'StandaloneTests.cs') (Join-Path $PSScriptRoot 'RelocationProbe.cs')
if($LASTEXITCODE -ne 0) {throw '迁移验证程序编译失败'}
. (Join-Path $readerRoot 'ocr-references.ps1')
$readerOcrProbe=Join-Path $readerDestination 'OcrProbe.exe'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Drawing.dll @readerOcrReferenceArgs "/out:$readerOcrProbe" (Join-Path $readerRoot 'src\ScreenOcr.cs') (Join-Path $PSScriptRoot 'OcrEngineTests.cs')
if($LASTEXITCODE -ne 0) {throw 'OCR 迁移探针编译失败'}
$readerPortableProbe=Join-Path $readerDestination 'PortableOcrProbe.exe'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Drawing.dll /reference:System.Runtime.Serialization.dll "/out:$readerPortableProbe" (Join-Path $readerRoot 'src\PortableOcr.cs') (Join-Path $readerRoot 'src\Settings.cs') (Join-Path $PSScriptRoot 'PortableOcrTests.cs')
if($LASTEXITCODE -ne 0) {throw '便携 OCR 迁移探针编译失败'}
$readerDesktopProbe=Join-Path $readerDestination 'DesktopCaptureProbe.exe'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll @readerOcrReferenceArgs "/out:$readerDesktopProbe" (Join-Path $readerRoot 'src\DesktopCapture.cs') (Join-Path $PSScriptRoot 'DesktopCaptureTests.cs')
if($LASTEXITCODE -ne 0) {throw '桌面捕获迁移探针编译失败'}
$readerUiProbe=Join-Path $readerDestination 'UiLayoutProbe.exe'
$readerUiSources=@(Get-ChildItem -LiteralPath (Join-Path $readerRoot 'src') -Filter '*.cs' | Where-Object Name -ne 'Program.cs' | ForEach-Object FullName)
$readerUiSources+=Join-Path $PSScriptRoot 'UiLayoutTests.cs'
$readerUiManifest=Join-Path $readerRoot 'tests\test.manifest'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Runtime.Serialization.dll @readerOcrReferenceArgs "/win32manifest:$readerUiManifest" "/out:$readerUiProbe" @readerUiSources
if($LASTEXITCODE -ne 0) {throw '高 DPI 迁移探针编译失败'}
$readerStartupProbe=Join-Path $readerDestination 'StartupProbe.exe'
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Xml.dll "/out:$readerStartupProbe" (Join-Path $readerRoot 'src\Startup.cs') (Join-Path $PSScriptRoot 'StartupTests.cs')
if($LASTEXITCODE -ne 0) {throw '启动入口迁移探针编译失败'}
Copy-Item -LiteralPath (Join-Path $readerDestination 'VoiceOver++.exe.config') -Destination ($readerUiProbe+'.config')
Push-Location -LiteralPath $env:WINDIR
try {
    & (Join-Path $readerDestination 'PackageProbe.exe')
    if($LASTEXITCODE -ne 0) {throw '迁移后资源验证失败'}
    & $readerOcrProbe
    if($LASTEXITCODE -ne 0) {throw '迁移后 OCR 验证失败'}
    & $readerPortableProbe $readerDestination
    if($LASTEXITCODE -ne 0) {throw '迁移后 Tiny / Small 验证失败'}
    if(-not $SkipDesktopCapture) {
        & $readerDesktopProbe
        if($LASTEXITCODE -ne 0) {throw '迁移后完整桌面捕获验证失败'}
    }
    & $readerUiProbe
    if($LASTEXITCODE -ne 0) {throw '迁移后高 DPI 布局验证失败'}
    & $readerStartupProbe $readerDestination
    if($LASTEXITCODE -ne 0) {throw '迁移后启动入口验证失败'}
} finally {Pop-Location}
Write-Output "迁移验证通过，测试副本保留在：$readerDestination"
