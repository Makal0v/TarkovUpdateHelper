#Requires -Version 7.0
<#
.SYNOPSIS
    构建并打包 Tarkov Update Helper 的发布产物。
.DESCRIPTION
    在 dist/ 下生成：
      TarkovUpdateHelper-win64-<Version>.zip        自包含单文件 exe（无需 .NET 运行时，约 50 MB）
      TarkovUpdateHelper-win64-<Version>-lite.zip   框架依赖版（需 .NET 9 Desktop Runtime，约 0.2 MB）
      TarkovUpdateHelper-source.zip                 源码包（不含 bin/obj/.vs/dist）
    两个二进制包里都附带 LICENSE 与 README.md（MIT 要求分发时携带许可声明）。
    -Version 形如 v18 时写进 exe 的版本元数据为 1.0.18.0（ProductVersion 为 v18）。
    最后打印各产物的 SHA-256。
.EXAMPLE
    pwsh ./release.ps1 -Version v18
#>
param(
    [string]$Version = "dev",
    [string]$OutDir = "dist"
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$proj = Join-Path $root 'TarkovUpdateHelper.csproj'
$out = if ([IO.Path]::IsPathRooted($OutDir)) { $OutDir } else { Join-Path $root $OutDir }
$work = Join-Path $out 'work'
New-Item -ItemType Directory -Path $out, $work -Force | Out-Null

# v18 → 1.0.18；其它写法（dev 等）保持 1.0.0
$msVersion = if ($Version -match '^v(\d+)$') { "1.0.$([int]$Matches[1])" } else { '1.0.0' }
$versionArgs = @("-p:Version=$msVersion", "-p:FileVersion=$msVersion.0", "-p:AssemblyVersion=$msVersion.0", "-p:InformationalVersion=$Version", "-p:IncludeSourceRevisionInInformationalVersion=false")

$selfContained = Join-Path $work 'self-contained'
$frameworkDependent = Join-Path $work 'framework-dependent'
$common = @('-c', 'Release', '-r', 'win-x64', '-p:DebugType=none', '-p:DebugSymbols=false') + $versionArgs

# 自包含全量包启用 IL 裁剪（WinForms 官方不支持裁剪，用 _SuppressWinFormsTrimError 放开：
# 未裁剪单文件 50 MB → 裁剪后约 25 MB）。TrimMode=partial 只裁框架库，保留本程序集原样。
dotnet publish $proj @common --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:PublishTrimmed=true -p:_SuppressWinFormsTrimError=true -p:TrimMode=partial `
    -o $selfContained
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (self-contained) failed: $LASTEXITCODE" }

dotnet publish $proj @common --self-contained false -o $frameworkDependent
if ($LASTEXITCODE -ne 0) { throw "dotnet publish (framework-dependent) failed: $LASTEXITCODE" }

$selfZip = Join-Path $out "TarkovUpdateHelper-win64-$Version.zip"
$liteZip = Join-Path $out "TarkovUpdateHelper-win64-$Version-lite.zip"
$srcZip = Join-Path $out 'TarkovUpdateHelper-source.zip'

# 二进制包：程序 + LICENSE + README.md（按版本分目录，避免残留旧文件）
$selfStage = Join-Path $work "zip-self-$Version"
$liteStage = Join-Path $work "zip-lite-$Version"
New-Item -ItemType Directory -Path $selfStage, $liteStage -Force | Out-Null
Copy-Item (Join-Path $selfContained 'TarkovUpdateHelper.exe') $selfStage -Force
Copy-Item (Join-Path $frameworkDependent '*') $liteStage -Force
foreach ($stage in @($selfStage, $liteStage)) {
    Copy-Item (Join-Path $root 'LICENSE') $stage -Force
    Copy-Item (Join-Path $root 'README.md') $stage -Force
}
Compress-Archive -Path (Join-Path $selfStage '*') -DestinationPath $selfZip -Force
Compress-Archive -Path (Join-Path $liteStage '*') -DestinationPath $liteZip -Force

$sourceItems = @('*.cs', '*.csproj', 'README.md', 'LICENSE', 'release.ps1', '.gitignore') |
    ForEach-Object { Join-Path $root $_ }
# docs 目录整体加入（保留 docs/INTERNALS.md 路径）
Compress-Archive -Path ($sourceItems + @((Join-Path $root 'docs'))) -DestinationPath $srcZip -Force

Get-FileHash -Algorithm SHA256 $selfZip, $liteZip, $srcZip |
    ForEach-Object { "{0}  {1}" -f $_.Hash, (Split-Path $_.Path -Leaf) }
