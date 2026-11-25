# 只读状态探针。Magnification API 在 64 位 Windows 上必须使用原生 64 位进程。
$ErrorActionPreference='Stop'
$readerCompiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$readerPlatform=if([Environment]::Is64BitOperatingSystem){'x64'}else{'x86'}
$readerProbe=Join-Path $PSScriptRoot 'MagnifierProbe.exe'
& $readerCompiler /nologo /target:exe "/platform:$readerPlatform" "/out:$readerProbe" (Join-Path $PSScriptRoot 'MagnifierProbe.cs')
if($LASTEXITCODE -ne 0){throw '只读放大镜探针编译失败'}
& $readerProbe
if($LASTEXITCODE -ne 0){throw '无法读取当前全屏放大倍率'}
