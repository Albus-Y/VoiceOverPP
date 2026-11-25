$ErrorActionPreference = 'Stop'
$readerCompiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $readerCompiler)) { throw '未找到系统自带的 .NET Framework C# 编译器。' }
$readerSources = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' | ForEach-Object FullName)
$readerOutput = Join-Path $PSScriptRoot 'VoiceOver++.exe'
. (Join-Path $PSScriptRoot 'ocr-references.ps1')
$readerAppManifest=Join-Path $PSScriptRoot 'src\app.manifest'
$readerIcon=Join-Path $PSScriptRoot 'src\app.ico'
& $readerCompiler /nologo /target:winexe /platform:x86 /optimize+ /utf8output /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Runtime.Serialization.dll @readerOcrReferenceArgs "/win32manifest:$readerAppManifest" "/win32icon:$readerIcon" "/out:$readerOutput" @readerSources
if ($LASTEXITCODE -ne 0) { throw 'VoiceOver++ 编译失败。' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'src\app.config') -Destination ($readerOutput+'.config') -Force
Write-Output "已生成：$readerOutput"
