param([Parameter(Mandatory=$true)][string]$Python,[Parameter(Mandatory=$true)][string]$WorkDirectory)
$ErrorActionPreference='Stop'
# Build with an existing isolated Python 3.12 x64 environment.
$readerRoot=Split-Path -Parent $PSScriptRoot
$readerWork=[IO.Path]::GetFullPath($WorkDirectory)
if(Test-Path -LiteralPath $readerWork) {throw '请指定尚不存在的构建目录；不会清理或覆盖旧目录。'}
New-Item -ItemType Directory -Path $readerWork | Out-Null
& $Python -m PyInstaller --log-level WARN --distpath (Join-Path $readerWork 'dist') --workpath (Join-Path $readerWork 'work') (Join-Path $PSScriptRoot 'OcrWorker.spec')
if($LASTEXITCODE -ne 0) {throw '便携 OCR 打包失败'}
$readerRuntime=Join-Path $readerRoot 'ocr\runtime'
if(Test-Path -LiteralPath $readerRuntime) {throw 'ocr/runtime 已存在；请先检查旧构建，勿自动删除。'}
Copy-Item -LiteralPath (Join-Path $readerWork 'dist\OcrWorker') -Destination $readerRuntime -Recurse
Write-Output "已打包独立 x64 OCR：$readerRuntime"
