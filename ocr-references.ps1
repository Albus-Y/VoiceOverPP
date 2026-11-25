# 仅查询已有系统组件，不安装 SDK 或更改环境。
$readerWinMetadata = Join-Path $env:WINDIR 'System32\WinMetadata'
$readerOcrReferences = @('Foundation','Media','Globalization','Graphics','Storage','Data' | ForEach-Object {
    Join-Path $readerWinMetadata "Windows.$_.winmd"
})
$readerRuntimeFacade = Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\System.Runtime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.dll'
$readerOcrReferences += $readerRuntimeFacade
$readerOcrReferences += Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\System.Runtime.InteropServices.WindowsRuntime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.InteropServices.WindowsRuntime.dll'
foreach ($readerReference in $readerOcrReferences) {
    if (-not (Test-Path -LiteralPath $readerReference)) {
        throw "未找到系统 OCR 编译组件：$readerReference。请在带有 .NET Framework 4.8 的 Windows 10/11 上构建。"
    }
}
$readerOcrReferenceArgs = @($readerOcrReferences | ForEach-Object { "/reference:$_" })
