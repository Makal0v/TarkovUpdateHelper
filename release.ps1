#Requires -Version 7.0
<#
.SYNOPSIS
    构建并打包 Tarkov Update Helper 的发布产物。
.DESCRIPTION
    在 dist/ 下生成：
      TarkovUpdateHelper-win64-<Version>.exe        自包含单文件 exe（IL 裁剪，约 25 MB，无需 .NET 运行时）——直接是单个 exe，不再压缩成 zip
      TarkovUpdateHelper-win64-<Version>-lite.zip   框架依赖版（需 .NET 9 Desktop Runtime，约 0.1 MB；内含 4 个程序文件 + README.md，不带 LICENSE）
      TarkovUpdateHelper-source.zip                 源码包（含 docs/、LICENSE、README.md、release.ps1；仅本地构建用，不上传 Release）
    -Version 形如 v21 时写进 exe 的版本元数据为 1.0.21.0（ProductVersion 为 v21）。
    最后打印各产物的 SHA-256。
.EXAMPLE
    pwsh ./release.ps1 -Version v21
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

# v21 → 1.0.21；其它写法（dev 等）保持 1.0.0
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

$selfExe = Join-Path $out "TarkovUpdateHelper-win64-$Version.exe"
$liteZip = Join-Path $out "TarkovUpdateHelper-win64-$Version-lite.zip"
$srcZip = Join-Path $out 'TarkovUpdateHelper-source.zip'

# 自包含：直接产出单 exe（不再打 zip）
Copy-Item (Join-Path $selfContained 'TarkovUpdateHelper.exe') $selfExe -Force

# lite zip：4 个程序文件 + README.md（不带 LICENSE；仓库根目录保留 LICENSE）
$liteStage = Join-Path $work "zip-lite-$Version"
New-Item -ItemType Directory -Path $liteStage -Force | Out-Null
Copy-Item (Join-Path $frameworkDependent '*') $liteStage -Force
Copy-Item (Join-Path $root 'README.md') $liteStage -Force
Compress-Archive -Path (Join-Path $liteStage '*') -DestinationPath $liteZip -Force

$sourceItems = @('*.cs', '*.csproj', 'README.md', 'LICENSE', 'release.ps1', '.gitignore') |
    ForEach-Object { Join-Path $root $_ }
# docs 目录整体加入（保留 docs/INTERNALS.md 路径）
Compress-Archive -Path ($sourceItems + @((Join-Path $root 'docs'))) -DestinationPath $srcZip -Force

Get-FileHash -Algorithm SHA256 $selfExe, $liteZip, $srcZip |
    ForEach-Object { "{0}  {1}" -f $_.Hash, (Split-Path $_.Path -Leaf) }
