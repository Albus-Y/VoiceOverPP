$ErrorActionPreference='Stop'
$readerRoot=Split-Path -Parent $PSScriptRoot
$readerCompiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$readerOutput=Join-Path $PSScriptRoot 'SubtitleDemo.exe'
& $readerCompiler /nologo /target:winexe /platform:x86 /utf8output /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "/win32manifest:$(Join-Path $readerRoot 'tests\test.manifest')" "/out:$readerOutput" (Join-Path $PSScriptRoot 'SubtitleDemo.cs')
if($LASTEXITCODE -ne 0){throw '字幕测试宿主编译失败'}
Copy-Item -LiteralPath (Join-Path $readerRoot 'src\app.config') -Destination "$readerOutput.config" -Force
Write-Output "测试宿主已构建（未启动）：$readerOutput"
