param(
    [string]$FrostyDir = "E:\Games\BF1-Tools\FrostyModManager",
    [string]$GameDir   = "E:\SteamLibrary\steamapps\common\Battlefield 1",
    [string]$OutRoot   = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
)

$ErrorActionPreference = 'Stop'
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$binDir = Join-Path $PSScriptRoot "bin"
New-Item -ItemType Directory -Path $binDir -Force | Out-Null
$exe = Join-Path $binDir "Bf1ModBuilder.exe"
$src = Join-Path $PSScriptRoot "Program.cs"

Write-Host "[1/2] 编译 Bf1ModBuilder.exe ..." -ForegroundColor Cyan
& $csc /nologo /platform:x64 /out:$exe `
    /r:"$FrostyDir\FrostyHash.dll" `
    /r:"$FrostyDir\FrostySdk.dll" `
    /r:"$FrostyDir\FrostyControls.dll" `
    /r:"$FrostyDir\FrostyCore.dll" `
    /r:"$FrostyDir\ThirdParty\Newtonsoft.Json.dll" `
    /r:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\PresentationCore.dll" `
    /r:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\PresentationFramework.dll" `
    /r:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\WindowsBase.dll" `
    /r:"System.Xaml.dll" `
    $src

if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码 $LASTEXITCODE" }

Write-Host "[2/2] 生成并回读校验全部 .fbmod ..." -ForegroundColor Cyan
& $exe --frosty $FrostyDir --game $GameDir --out $OutRoot
if ($LASTEXITCODE -ne 0) { throw "Mod 构建失败，退出码 $LASTEXITCODE" }
