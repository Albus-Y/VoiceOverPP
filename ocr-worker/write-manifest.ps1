$ErrorActionPreference='Stop'
$readerRoot=Split-Path -Parent $PSScriptRoot
$readerFiles=@(Get-ChildItem -LiteralPath (Join-Path $readerRoot 'ocr') -Recurse -File | Where-Object Name -ne 'manifest.json' | Sort-Object FullName | ForEach-Object {
    [ordered]@{path=$_.FullName.Substring($readerRoot.Length+1).Replace('\','/');bytes=$_.Length;sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()}
})
$readerManifest=[ordered]@{description='Windows x64 CPU OCR portable runtime; PP-OCRv6 Tiny/Small via RapidOCR 3.10.0; no auto-download';files=$readerFiles}
$readerManifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $readerRoot 'ocr\manifest.json') -Encoding UTF8
