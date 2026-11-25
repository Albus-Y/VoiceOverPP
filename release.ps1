param([string]$OutputDirectory)
$ErrorActionPreference='Stop'

# Assemble only runtime files. Never copy a working directory wholesale.
$readerProgram=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'src\Program.cs') -Raw -Encoding UTF8
$readerVersionMatch=[regex]::Match($readerProgram,'AssemblyVersion\("(\d+\.\d+\.\d+\.0)"\)')
if(-not $readerVersionMatch.Success) {throw 'AssemblyVersion 必须使用主版本.次版本.修订版.0 格式'}
$readerAssemblyVersion=[version]$readerVersionMatch.Groups[1].Value
$readerVersion=$readerAssemblyVersion.ToString(3)
$readerTag='v'+$readerVersion
$readerNotes=Join-Path $PSScriptRoot "docs\releases\$readerTag.md"
if(-not (Test-Path -LiteralPath $readerNotes -PathType Leaf)) {throw "缺少发行说明：$readerNotes"}
foreach($readerReadme in @('README.md','README.en.md')) {
    $readerReadmeText=Get-Content -LiteralPath (Join-Path $PSScriptRoot $readerReadme) -Raw -Encoding UTF8
    if(-not $readerReadmeText.Contains('**'+$readerVersion+'**')) {throw "$readerReadme 的版本号未同步"}
}
if(-not $OutputDirectory) {
    $OutputDirectory=Join-Path $PSScriptRoot ('dist\'+$readerTag+'-'+(Get-Date -Format 'yyyyMMdd-HHmmss')+'-'+[Guid]::NewGuid().ToString('N').Substring(0,8))
}
$readerOutput=[IO.Path]::GetFullPath($OutputDirectory)
if(Test-Path -LiteralPath $readerOutput) {throw '输出目录已经存在，请使用新目录；打包不会覆盖或清理旧文件'}

& (Join-Path $PSScriptRoot 'build.ps1')
$readerExe=Join-Path $PSScriptRoot 'VoiceOver++.exe'
if([Reflection.AssemblyName]::GetAssemblyName($readerExe).Version -ne $readerAssemblyVersion) {throw '编译后的版本与源码不一致'}
& (Join-Path $PSScriptRoot 'verify-package.ps1')

# Git supplies the reviewed file list; the working tree supplies current contents.
$readerRuntimeFiles=@(& git -c core.quotepath=false -C $PSScriptRoot ls-files -- help resources ocr licenses LICENSE.txt THIRD_PARTY_NOTICES.md)
if($LASTEXITCODE -ne 0 -or $readerRuntimeFiles.Count -eq 0) {throw '无法读取 Git 中的运行文件白名单'}
$readerRuntimeFiles+=@('VoiceOver++.exe','VoiceOver++.exe.config')
foreach($readerRequired in @('help/shortcuts.html','LICENSE.txt','THIRD_PARTY_NOTICES.md','resources/manifest.json','ocr/manifest.json')) {
    if($readerRuntimeFiles -notcontains $readerRequired) {throw "缺少必需的发行文件：$readerRequired"}
}
$readerStaging=Join-Path $readerOutput 'package'
$readerPackage=Join-Path $readerStaging 'VoiceOverPP'
New-Item -ItemType Directory -Path $readerPackage | Out-Null
foreach($readerRelative in $readerRuntimeFiles) {
    $readerSource=Join-Path $PSScriptRoot $readerRelative
    $readerItem=Get-Item -LiteralPath $readerSource
    if($readerItem.PSIsContainer) {throw "运行文件必须是普通文件：$readerRelative"}
    while($null -ne $readerItem -and $readerItem.FullName -ne $PSScriptRoot) {
        if($readerItem.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw "发行文件不得经由外部链接：$readerRelative"}
        if($readerItem -is [IO.FileInfo]) {$readerItem=$readerItem.Directory} else {$readerItem=$readerItem.Parent}
    }
    $readerTarget=Join-Path $readerPackage $readerRelative
    New-Item -ItemType Directory -Path (Split-Path -Parent $readerTarget) -Force | Out-Null
    Copy-Item -LiteralPath $readerSource -Destination $readerTarget
}
$readerQuickstart=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'docs\portable-readme.txt') -Raw -Encoding UTF8
$readerQuickstart=$readerQuickstart.Replace('@VERSION@',$readerVersion)
[IO.File]::WriteAllText((Join-Path $readerPackage '使用说明.txt'),$readerQuickstart,[Text.UTF8Encoding]::new($true))
& (Join-Path $PSScriptRoot 'verify-package.ps1') -PackageRoot $readerPackage

Add-Type -AssemblyName System.IO.Compression.FileSystem
$readerArchiveName="VoiceOverPP-$readerTag-windows-x64.zip"
$readerArchive=Join-Path $readerOutput $readerArchiveName
[IO.Compression.ZipFile]::CreateFromDirectory($readerStaging,$readerArchive,[IO.Compression.CompressionLevel]::Optimal,$false)

# Read every compressed file back and compare it with the staged original.
$readerExpected=@{}
foreach($readerFile in Get-ChildItem -LiteralPath $readerPackage -Recurse -File) {
    $readerEntryName=$readerFile.FullName.Substring($readerStaging.Length+1).Replace('\','/')
    $readerExpected[$readerEntryName]=(Get-FileHash -LiteralPath $readerFile.FullName -Algorithm SHA256).Hash
}
$readerZip=[IO.Compression.ZipFile]::OpenRead($readerArchive)
$readerHasher=[Security.Cryptography.SHA256]::Create()
try {
    foreach($readerEntry in $readerZip.Entries) {
        $readerEntryName=$readerEntry.FullName.Replace('\','/')
        if($readerEntryName.EndsWith('/')) {continue}
        if(-not $readerExpected.ContainsKey($readerEntryName)) {throw "ZIP 中存在意外文件：$readerEntryName"}
        $readerStream=$readerEntry.Open()
        try {$readerEntryHash=[BitConverter]::ToString($readerHasher.ComputeHash($readerStream)).Replace('-','')} finally {$readerStream.Dispose()}
        if($readerEntryHash -ne $readerExpected[$readerEntryName]) {throw "ZIP 文件内容损坏：$readerEntryName"}
        $readerExpected.Remove($readerEntryName)
    }
    if($readerExpected.Count -ne 0) {throw 'ZIP 缺少运行文件'}
} finally {$readerHasher.Dispose();$readerZip.Dispose()}
$readerHash=(Get-FileHash -LiteralPath $readerArchive -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText((Join-Path $readerOutput 'SHA256SUMS.txt'),"$readerHash  $readerArchiveName`n",[Text.UTF8Encoding]::new($false))
Copy-Item -LiteralPath $readerNotes -Destination (Join-Path $readerOutput 'release-notes.md')
Write-Output "发行包已生成并校验：$readerArchive"
Write-Output "SHA-256：$readerHash"
Write-Output '请继续运行 tests\relocation.ps1 -SkipDesktopCapture -PackageArchive <ZIP 路径>，并实际试用解压后的程序。'
