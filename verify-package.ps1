param([string]$PackageRoot=$PSScriptRoot)
$ErrorActionPreference='Stop'
$readerRoot=(Get-Item -LiteralPath $PackageRoot).FullName.TrimEnd([IO.Path]::DirectorySeparatorChar)
if(-not (Test-Path -LiteralPath (Join-Path $readerRoot 'help/shortcuts.html') -PathType Leaf)) {throw '缺少本地按键帮助'}
foreach($readerApplication in @('VoiceOver++.exe')) {
    if(-not (Test-Path -LiteralPath (Join-Path $readerRoot $readerApplication) -PathType Leaf)) {throw "缺少程序：$readerApplication"}
    $readerConfigPath=Join-Path $readerRoot ($readerApplication+'.config')
    if(-not (Test-Path -LiteralPath $readerConfigPath -PathType Leaf)) {throw "缺少 $readerApplication.config，高 DPI 配置必须随便携包携带"}
    [xml]$readerConfig=Get-Content -LiteralPath $readerConfigPath -Raw -Encoding UTF8
    $readerDpiSetting=$readerConfig.SelectSingleNode('/configuration/System.Windows.Forms.ApplicationConfigurationSection/add[@key="DpiAwareness"]')
    if($null -eq $readerDpiSetting -or $readerDpiSetting.GetAttribute('value') -ne 'PerMonitorV2') {throw "$readerApplication 的高 DPI 配置不正确"}
}
$readerManifest=Get-Content -LiteralPath (Join-Path $readerRoot 'resources\manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$readerExpected=@{}
$readerDirectories=@(Get-Item -LiteralPath (Join-Path $readerRoot 'resources'))+@(Get-ChildItem -LiteralPath (Join-Path $readerRoot 'resources') -Recurse -Directory)
foreach($readerDirectory in $readerDirectories) {
    if($readerDirectory.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw '资源目录不能是外部链接'}
}
foreach($readerEntry in $readerManifest.files) {
    $readerPath=[IO.Path]::GetFullPath((Join-Path $readerRoot $readerEntry.path))
    if(-not $readerPath.StartsWith($readerRoot+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {throw '清单路径越出软件目录'}
    if(-not (Test-Path -LiteralPath $readerPath -PathType Leaf)) {throw "缺少资源：$($readerEntry.path)"}
    if((Get-Item -LiteralPath $readerPath).Length -ne $readerEntry.bytes -or (Get-FileHash -LiteralPath $readerPath -Algorithm SHA256).Hash -ne $readerEntry.sha256) {throw "资源校验失败：$($readerEntry.path)"}
    $readerExpected[$readerPath]=$true
}
$readerFiles=@(Get-ChildItem -LiteralPath (Join-Path $readerRoot 'resources') -Recurse -File | Where-Object {$_.Name -ne 'manifest.json'})
foreach($readerFile in $readerFiles) {
    if(-not $readerExpected.ContainsKey($readerFile.FullName)) {throw "存在未登记资源：$($readerFile.FullName)"}
    if($readerFile.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw '资源不能是外部链接'}
}
if($readerFiles.Count -ne $readerExpected.Count) {throw '资源文件数量与清单不一致'}
Write-Output "资源完整：$($readerFiles.Count) 个文件，所有 SHA-256 通过。"
Write-Output '应用高 DPI 配置完整。'
$readerOcrRoot=Join-Path $readerRoot 'ocr'
$readerOcrManifest=Get-Content -LiteralPath (Join-Path $readerOcrRoot 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$readerOcrExpected=@{}
foreach($readerItem in @((Get-Item -LiteralPath $readerOcrRoot))+@(Get-ChildItem -LiteralPath $readerOcrRoot -Recurse)) {
    if($readerItem.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw '便携 OCR 不能包含外部链接'}
}
foreach($readerEntry in $readerOcrManifest.files) {
    $readerPath=[IO.Path]::GetFullPath((Join-Path $readerRoot $readerEntry.path))
    if(-not $readerPath.StartsWith($readerOcrRoot+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {throw 'OCR 清单路径越界'}
    if(-not (Test-Path -LiteralPath $readerPath -PathType Leaf)) {throw "缺少 OCR 文件：$($readerEntry.path)"}
    if((Get-Item -LiteralPath $readerPath).Length -ne $readerEntry.bytes -or (Get-FileHash -LiteralPath $readerPath -Algorithm SHA256).Hash -ne $readerEntry.sha256) {throw "OCR 校验失败：$($readerEntry.path)"}
    $readerOcrExpected[$readerPath]=$true
}
$readerOcrFiles=@(Get-ChildItem -LiteralPath $readerOcrRoot -Recurse -File | Where-Object Name -ne 'manifest.json')
foreach($readerFile in $readerOcrFiles) {
    if(-not $readerOcrExpected.ContainsKey($readerFile.FullName)) {throw "未登记 OCR 文件：$($readerFile.Name)"}
    if($readerFile.Length -ge 100MB) {throw "单个 OCR 文件达到 GitHub 普通文件限制：$($readerFile.Name)"}
}
if($readerOcrFiles.Count -ne $readerOcrExpected.Count) {throw 'OCR 文件数量不符'}
Write-Output "便携 OCR 完整：$($readerOcrFiles.Count) 个文件，所有 SHA-256 通过。"
