$ErrorActionPreference='Stop'
$readerCompiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$readerRoot=Split-Path -Parent $PSScriptRoot
$readerSources=@('Vocalizer.cs','Audio.cs','Settings.cs','Speech.cs','Native.cs' | ForEach-Object { Join-Path (Join-Path $readerRoot 'src') $_ })
$readerTestSources=@('CoreTests.cs','AudioRecoveryTests.cs','ReplayTests.cs','StandaloneTests.cs' | ForEach-Object {Join-Path $PSScriptRoot $_})
& $readerCompiler /nologo /target:exe /platform:x86 /utf8output /codepage:65001 /reference:System.Runtime.Serialization.dll /reference:System.Windows.Forms.dll "/out:$(Join-Path $PSScriptRoot 'CoreTests.exe')" @readerSources @readerTestSources
if($LASTEXITCODE -ne 0){throw '测试编译失败'}
& (Join-Path $PSScriptRoot 'CoreTests.exe') (Join-Path $readerRoot 'resources')
if($LASTEXITCODE -ne 0){throw '核心测试失败'}
$readerHostSource=Join-Path $PSScriptRoot 'TestHost.cs'
$readerHostExe=Join-Path $PSScriptRoot 'TestHost.exe'
if (-not (Test-Path -LiteralPath $readerHostExe) -or (Get-Item -LiteralPath $readerHostSource).LastWriteTimeUtc -gt (Get-Item -LiteralPath $readerHostExe).LastWriteTimeUtc) {
    & $readerCompiler /nologo /target:winexe /platform:x86 /utf8output /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "/out:$readerHostExe" $readerHostSource
    if($LASTEXITCODE -ne 0){throw '桌面测试宿主编译失败；若宿主正在运行，请先关闭其窗口。'}
}
Write-Output '核心测试通过；桌面测试宿主已就绪。'
