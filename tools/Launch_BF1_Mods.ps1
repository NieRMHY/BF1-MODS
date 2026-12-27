param(
    [switch]$CheckOnly,
    [switch]$ServerOnly,
    [ValidateSet('', 'dedicated', 'mainmenu')]
    [string]$Mode = '',
    [string]$PackName = '',
    [string]$GameDir = 'E:\SteamLibrary\steamapps\common\Battlefield 1',
    [string]$FrostyExe = 'E:\Games\BF1-Tools\FrostyModManager\FrostyModManager.exe'
)

$ErrorActionPreference = 'Stop'

function Assert-FileNonEmpty([string]$path) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) {
        throw "文件缺失或为空：$path"
    }
}

function Assert-IdleProcesses {
    $busy = Get-Process -Name bf1, bf1Trial, bf1_no_drm, FrostyModManager, EAAntiCheat.GameServiceLauncher -ErrorAction SilentlyContinue
    if ($busy) {
        throw '检测到已有游戏、独立服或 Frosty 正在运行，请先正常退出后再启动。'
    }
}

function Get-AvailablePacks([string]$game) {
    $modDataRoot = Join-Path $game 'ModData'
    if (!(Test-Path -LiteralPath $modDataRoot -PathType Container)) { return @() }
    $packs = @()
    foreach ($dir in (Get-ChildItem -LiteralPath $modDataRoot -Directory)) {
        $modsJson = Join-Path $dir.FullName 'Patch\mods.json'
        if (Test-Path -LiteralPath $modsJson -PathType Leaf) {
            try {
                $mods = @(Get-Content -LiteralPath $modsJson -Raw -Encoding UTF8 | ConvertFrom-Json | ForEach-Object { $_ })
                $packs += [PSCustomObject]@{
                    Name     = $dir.Name
                    Path     = $dir.FullName
                    ModCount = $mods.Count
                    ModNames = ($mods | ForEach-Object { "$($_.name) ($($_.file_name))" }) -join '; '
                }
            } catch {}
        }
    }
    return $packs
}

function Select-Pack([string]$game, [string]$preferred) {
    $packs = @(Get-AvailablePacks $game)
    if ($packs.Count -eq 0) {
        throw "未在 $game\ModData 中找到任何已生成的 Frosty 方案，请先打开 Frosty 应用模组并点一次 Launch 生成 ModData。"
    }
    if ($preferred) {
        $hit = $packs | Where-Object { $_.Name -eq $preferred } | Select-Object -First 1
        if (!$hit) { throw "找不到指定的 ModData 方案：$preferred" }
        return $hit
    }
    if ($packs.Count -eq 1) { return $packs[0] }
    Write-Host "`n检测到多个 ModData 方案：" -ForegroundColor Cyan
    for ($i = 0; $i -lt $packs.Count; $i++) {
        Write-Host ("  [{0}] {1} ({2} 个模组: {3})" -f ($i + 1), $packs[$i].Name, $packs[$i].ModCount, $packs[$i].ModNames)
    }
    $sel = [int](Read-Host '请选择方案编号')
    if ($sel -lt 1 -or $sel -gt $packs.Count) { throw '编号无效。' }
    return $packs[$sel - 1]
}

function Test-GameAndPack([string]$game, $packObj) {
    foreach ($f in 'bf1.exe', 'bf1_no_drm.exe', 'dinput8.dll', '2042LSX.dll', 'navigation.bf1pack', 'config.txt') {
        Assert-FileNonEmpty (Join-Path $game $f)
    }
    foreach ($dir in $game, (Join-Path $game 'ModData'), $packObj.Path) {
        if ((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "目录不能是符号链接：$dir"
        }
    }
    foreach ($sub in 'Data', 'Update') {
        if ((Test-Path -LiteralPath (Join-Path $game $sub)) -and !(Test-Path -LiteralPath (Join-Path $packObj.Path $sub) -PathType Container)) {
            throw "方案缺少 $sub 目录链接，请在 Frosty 中重新生成。"
        }
    }
    Assert-FileNonEmpty (Join-Path $packObj.Path 'Patch\mods.json')
    Assert-FileNonEmpty (Join-Path $packObj.Path 'Patch\layout.toc')
    Assert-FileNonEmpty (Join-Path $packObj.Path 'Patch\initfs_win32')
}

function Set-DedicatedConfigValue([string]$game, [int]$targetValue) {
    $cfgPath = Join-Path $game 'config.txt'
    $content = [IO.File]::ReadAllText($cfgPath, [Text.Encoding]::UTF8)
    $m = [regex]::Match($content, '(?m)^(\s*UseDedicatedServer\s*=\s*)(\d+)')
    if (!$m.Success) { throw "config.txt 中缺少 UseDedicatedServer 配置项。" }
    if ([int]$m.Groups[2].Value -eq $targetValue) { return }

    $bakDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'Backups'
    if (!(Test-Path -LiteralPath $bakDir)) { $bakDir = Join-Path $PSScriptRoot 'Backups' }
    New-Item -ItemType Directory -Path $bakDir -Force | Out-Null
    Copy-Item -LiteralPath $cfgPath -Destination (Join-Path $bakDir ("config_autoswitch_{0}.txt" -f (Get-Date -Format 'yyyyMMdd_HHmmss'))) -Force

    $updated = [regex]::Replace($content, '(?m)^(\s*UseDedicatedServer\s*=\s*)\d+', ('${1}' + $targetValue), 1)
    [IO.File]::WriteAllText($cfgPath, $updated, (New-Object Text.UTF8Encoding($false)))
    Write-Host "[配置] 已自动切换 config.txt -> UseDedicatedServer=$targetValue" -ForegroundColor Yellow
}

function Read-ServerLogCursor([string]$log, $cursor) {
    if (!(Test-Path -LiteralPath $log)) { return }
    $stream = [IO.File]::Open($log, 'Open', 'Read', 'ReadWrite, Delete')
    try {
        $reader = New-Object IO.BinaryReader($stream)
        $stream.Position = [Math]::Max([long]0, [long]($cursor.offset - $cursor.anchor.Length))
        $anchor = [Text.Encoding]::ASCII.GetString($reader.ReadBytes($cursor.anchor.Length))
        if ($stream.Length -lt $cursor.offset -or $anchor -cne $cursor.anchor) {
            $stream.Position = 0
            $cursor.live = $null
        }
        $bytes = $reader.ReadBytes([int]($stream.Length - $stream.Position))
        $end = [Array]::LastIndexOf($bytes, [byte]10) + 1
        $cursor.offset = $stream.Position - $bytes.Length + $end
        $stream.Position = [Math]::Max([long]0, [long]($cursor.offset - 64))
        $cursor.anchor = [Text.Encoding]::ASCII.GetString($reader.ReadBytes([int]($cursor.offset - $stream.Position)))
        foreach ($line in ([Text.Encoding]::UTF8.GetString($bytes, 0, $end) -split '\r?\n')) {
            if ($line -match '^\[BF1 Server (\d+)\]\s+Server created:.*?\bUDP\s+(\d+)\b') {
                $cursor.live = @{ Id = [int]$Matches[1]; Port = [int]$Matches[2] }
            } elseif ($line -match '^\[BF1 Server (\d+)\]\s+(Shutdown requested|Server loop stopped)' -and $cursor.live -and $cursor.live.Id -eq [int]$Matches[1]) {
                $cursor.live = $null
            }
        }
    } finally { $stream.Dispose() }
}

function Get-Bf1Procs {
    Get-CimInstance Win32_Process -Filter "Name='bf1_no_drm.exe'" -ErrorAction Stop
}

function Invoke-EntityGridHotfix([int]$TargetPid, [string]$RoleLabel, [int]$WaitSec = 10) {
    $fixScript = Join-Path $PSScriptRoot 'bf1_entitygrid_fix.py'
    $pythonCmd = Get-Command python -ErrorAction SilentlyContinue
    if (!$pythonCmd -or !(Test-Path -LiteralPath $fixScript -PathType Leaf)) { return }
    try {
        $out = & $pythonCmd.Source $fixScript --pid $TargetPid --wait-sec $WaitSec 2>&1
        if ($LASTEXITCODE -eq 0) {
            Write-Host ("      [防崩热修] {0} EntityGrid 4096 越界补丁已生效 (PID={1})" -f $RoleLabel, $TargetPid) -ForegroundColor Green
        } else {
            Write-Host ("      [提示] {0} EntityGrid 热修复未应用 ({1})" -f $RoleLabel, (($out | Out-String).Trim())) -ForegroundColor Yellow
        }
    } catch {
        Write-Host ("      [提示] {0} EntityGrid 热修复跳过：{1}" -f $RoleLabel, $_.Exception.Message) -ForegroundColor Yellow
    }
}

function Start-DedicatedPair([string]$game, [string]$dataPath) {
    $exe = Join-Path $game 'bf1_no_drm.exe'
    $log = Join-Path $game 'dedicated.log'
    $argsData = '-dataPath "' + $dataPath + '"'
    $cursor = @{ offset = 0L; anchor = ''; live = $null }
    if (Test-Path -LiteralPath $log) {
        $cursor.offset = (Get-Item -LiteralPath $log).Length
        Read-ServerLogCursor $log $cursor
        $cursor.live = $null
    }

    $stable = 0; $serverId = 0; $port = 0
    for ($attempt = 1; $attempt -le 2; $attempt++) {
        if ($attempt -eq 1) {
            Write-Host '[1/4] 正在启动本地独立服务器 (-server)...' -ForegroundColor Cyan
        } else {
            Write-Host '[1/4] 检测到独立服引导进程提前退出，正在自动重试一次...' -ForegroundColor Yellow
            Start-Sleep -Seconds 2
        }

        if (Test-Path -LiteralPath $log) {
            $cursor.offset = (Get-Item -LiteralPath $log).Length
            Read-ServerLogCursor $log $cursor
            $cursor.live = $null
        }

        $p1 = Start-Process -FilePath $exe -WorkingDirectory $game -ArgumentList ("-server " + $argsData) -PassThru
        Write-Host ("      已拉起引导进程 PID={0}，通常需 12~20 秒完成初始化..." -f $p1.Id) -ForegroundColor DarkGray

        $stable = 0; $serverId = 0; $port = 0
        $seenChildPid = 0; $goneTicks = 0
        for ($i = 0; $i -lt 75; $i++) {
            Start-Sleep -Seconds 1
            Read-ServerLogCursor $log $cursor
            $procs = @(Get-Bf1Procs)

            if (!$seenChildPid) {
                $child = $procs | Where-Object { $_.ProcessId -ne $p1.Id -and $_.CommandLine -match '-Server\.OutgoingFrequency' } | Select-Object -First 1
                if ($child) {
                    $seenChildPid = $child.ProcessId
                    Write-Host ("      独立服主进程已就位 PID={0}，等待地图与端口就绪..." -f $seenChildPid) -ForegroundColor DarkGray
                }
            }

            $live = $cursor.live
            if ($live) {
                $goneTicks = 0
                $srv = $procs | Where-Object { $_.ProcessId -eq $live.Id }
                if (!$srv -or !$srv.CommandLine) { $stable = 0; continue }
                if ($serverId -ne $live.Id -or $port -ne $live.Port) {
                    $serverId = $live.Id; $port = $live.Port; $stable = 0
                }
                if (++$stable -ge 4) { break }
            } else {
                $stable = 0
                if ($procs.Count -eq 0) {
                    $goneTicks++
                    if ($i -ge 5 -and $goneTicks -ge 3) {
                        Write-Host '      [警告] 独立服进程已提前退出（未写入 Server created）。' -ForegroundColor Yellow
                        break
                    }
                } else {
                    $goneTicks = 0
                }
            }
        }
        if ($stable -ge 4) { break }
        Get-Process -Name bf1_no_drm -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    }
    if ($stable -lt 4) { throw '独立服未就绪或启动提前退出，请检查 dedicated.log 及 log\dedicated-console-*.log。' }

    Write-Host "[2/4] 独立服就绪 (PID=$serverId, UDP=$port)" -ForegroundColor Green
    Invoke-EntityGridHotfix -TargetPid $serverId -RoleLabel '独立服务器' -WaitSec 8

    $panelUrl = 'http://127.0.0.1:10721/'
    $randProc = $null
    $randScript = Join-Path $PSScriptRoot 'bf1_random_rotation.py'
    $pythonCmd = Get-Command python -ErrorAction SilentlyContinue
    if ($pythonCmd -and (Test-Path -LiteralPath $randScript -PathType Leaf)) {
        $readyFile = Join-Path $env:TEMP ("bf1_rand_ready_{0}.json" -f $serverId)
        Remove-Item -LiteralPath $readyFile -Force -ErrorAction SilentlyContinue

        # Stop any stale random-rotation helper from an earlier run
        Get-CimInstance Win32_Process -Filter "Name='python.exe'" -ErrorAction SilentlyContinue |
            Where-Object { $_.CommandLine -and $_.CommandLine -like '*bf1_random_rotation.py*' } |
            ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }

        Write-Host '[3/4] 正在启动全图全模式随机轮换并抽取随机开局地图...' -ForegroundColor Cyan
        $pyArgs = @(
            "`"$randScript`"",
            '--upstream', 'http://127.0.0.1:10721',
            '--port', '10722',
            '--config', "`"$(Join-Path $game 'config.txt')`"",
            '--server-pid', "$serverId",
            '--ready-file', "`"$readyFile`""
        ) -join ' '
        $randProc = Start-Process -FilePath $pythonCmd.Source -WorkingDirectory $PSScriptRoot -ArgumentList $pyArgs -WindowStyle Hidden -PassThru

        $readyInfo = $null
        for ($w = 0; $w -lt 35; $w++) {
            Start-Sleep -Seconds 1
            if (Test-Path -LiteralPath $readyFile -PathType Leaf) {
                try {
                    $readyInfo = Get-Content -LiteralPath $readyFile -Raw -Encoding UTF8 | ConvertFrom-Json
                    if ($readyInfo.ready) { break }
                } catch {}
            }
            if ($randProc.HasExited) { break }
        }
        Remove-Item -LiteralPath $readyFile -Force -ErrorAction SilentlyContinue

        if ($readyInfo -and $readyInfo.ready) {
            $panelUrl = $readyInfo.url
            Write-Host ("      已随机开局：{0} / {1}（增强网页管理面板：{2}）" -f $readyInfo.map_zh, $readyInfo.mode_zh, $panelUrl) -ForegroundColor Green
        } elseif ($randProc -and !$randProc.HasExited) {
            $panelUrl = 'http://127.0.0.1:10722/'
            Write-Host "      随机轮换后台运行中，增强管理面板：$panelUrl" -ForegroundColor Yellow
        } else {
            Write-Host '      [提示] 随机轮换守护未启动，回退至原生面板 http://127.0.0.1:10721/' -ForegroundColor Yellow
        }
    }

    if ($ServerOnly) {
        Write-Host "[ServerOnly] 已验证独立服与随机轮换就绪 ($panelUrl)，跳过客户端启动。" -ForegroundColor Green
        return
    }
    try { Start-Process $panelUrl } catch {}

    Write-Host "[4/4] 正在启动游戏客户端并直连本机 127.0.0.1:$port ..." -ForegroundColor Cyan
    $clientProc = Start-Process -FilePath $exe -WorkingDirectory $game -ArgumentList ("-Client.ServerIp 127.0.0.1:$port " + $argsData) -PassThru
    if ($clientProc) {
        Invoke-EntityGridHotfix -TargetPid $clientProc.Id -RoleLabel '游戏客户端' -WaitSec 12
    }

    Write-Host ''
    Write-Host '================ 操作小贴士 ================' -ForegroundColor Yellow
    Write-Host "  • 全图随机与手动选图：直接在浏览器 $panelUrl 操作（已融合原生管理界面）"
    Write-Host '  • 指定下一张图/模式 ：在右侧「全图随机轮换」卡片选地图与模式 -> 点「设为下一张」或「立即切换」'
    Write-Host '  • 开启 AI 增强      ：打开 BF1BotAI\BF1BotLauncher.exe 点「一键启用 AI」'
    Write-Host '  • 仅玩家无限血量    ：运行 玩家无限血量_仅人类生效.bat'
    Write-Host '  • 正常退出游戏      ：游戏内点「退出到桌面」，再切到独立服黑窗按 Ctrl+C'
    Write-Host '============================================' -ForegroundColor Yellow

    $quiet = 0
    while ($quiet -lt 3) {
        Start-Sleep -Seconds 2
        if (Get-Process -Name bf1_no_drm -ErrorAction SilentlyContinue) { $quiet = 0 } else { $quiet++ }
    }
}

function Start-MainMenuHost([string]$game, [string]$dataPath) {
    $exe = Join-Path $game 'bf1_no_drm.exe'
    $argsData = '-dataPath "' + $dataPath + '"'
    Write-Host '[启动] 主菜单自由选图模式（UseDedicatedServer=0）...' -ForegroundColor Cyan
    $hostProc = Start-Process -FilePath $exe -WorkingDirectory $game -ArgumentList $argsData -PassThru
    if ($hostProc) {
        Invoke-EntityGridHotfix -TargetPid $hostProc.Id -RoleLabel '主菜单房主' -WaitSec 12
    }
    Write-Host ''
    Write-Host '================ 操作小贴士 ================' -ForegroundColor Yellow
    Write-Host '  • 游戏会正常进入主菜单，可自由选征服/行动/任意地图'
    Write-Host '  • 游戏内点击「离开」会正常退回主菜单，不会循环重进'
    Write-Host '  • 开启 AI 增强   ：进主菜单后打开 BF1BotAI\BF1BotLauncher.exe 点「一键启用 AI」'
    Write-Host '  • 仅玩家无限血量 ：进对局后运行 玩家无限血量_仅人类生效.bat'
    Write-Host '============================================' -ForegroundColor Yellow

    $quiet = 0
    while ($quiet -lt 3) {
        Start-Sleep -Seconds 2
        if (Get-Process -Name bf1_no_drm -ErrorAction SilentlyContinue) { $quiet = 0 } else { $quiet++ }
    }
}

# ---- 主流程 ----
$packObj = Select-Pack $GameDir $PackName
Test-GameAndPack $GameDir $packObj

$proxy = Join-Path $GameDir 'CryptBase.dll'
$proxySource = $null
if (Test-Path -LiteralPath $proxy) {
    Assert-FileNonEmpty $proxy
} else {
    $proxySource = Join-Path (Split-Path -Parent $FrostyExe) 'ThirdParty\CryptBase.dll'
    Assert-FileNonEmpty $proxySource
}

Write-Host "[OK] 环境与 ModData 校验通过：$($packObj.Name) ($($packObj.ModCount) 个模组)" -ForegroundColor Green
Write-Host "     已启用模组：$($packObj.ModNames)" -ForegroundColor DarkGray
if ($CheckOnly) { return }

$choice = $Mode
if (!$choice) {
    Write-Host ''
    Write-Host '请选择启动模式：' -ForegroundColor Cyan
    Write-Host '  [1] 独立服务器模式（性能最佳 · 全图全模式随机轮换 + 增强网页管理面板）'
    Write-Host '  [2] 主菜单自由选图模式（UseDedicatedServer=0 · 进主菜单/点离开正常退回）'
    Write-Host '  [3] 仅检查环境并退出'
    Write-Host '  [4] 打开 Frosty Mod Manager'
    $raw = (Read-Host '输入编号 [1-4，默认 1]').Trim()
    if (!$raw -or $raw -eq '1') { $choice = 'dedicated' }
    elseif ($raw -eq '2') { $choice = 'mainmenu' }
    elseif ($raw -eq '3') { return }
    elseif ($raw -eq '4') {
        Assert-FileNonEmpty $FrostyExe
        Start-Process -FilePath $FrostyExe -WorkingDirectory (Split-Path -Parent $FrostyExe)
        return
    } else { throw '无效选择。' }
}

$mutex = New-Object Threading.Mutex($false, 'Local\BF1_CustomMods_Launcher')
$held = $false; $ownedProxy = $false
try {
    try { $held = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $held = $true }
    if (!$held) { throw '已有 BF1 Mod 启动器正在运行。' }
    Assert-IdleProcesses

    if ($proxySource) {
        [IO.File]::Copy($proxySource, $proxy, $false)
        $ownedProxy = $true
    }

    if ($choice -eq 'dedicated') {
        Set-DedicatedConfigValue $GameDir 1
        Start-DedicatedPair $GameDir $packObj.Path
    } else {
        Set-DedicatedConfigValue $GameDir 0
        Start-MainMenuHost $GameDir $packObj.Path
    }
} finally {
    try {
        if ($ownedProxy -and (Test-Path -LiteralPath $proxy) -and !(Get-Process -Name bf1_no_drm -ErrorAction SilentlyContinue)) {
            Remove-Item -LiteralPath $proxy -Force -ErrorAction SilentlyContinue
        }
    } finally {
        if ($held) { $mutex.ReleaseMutex() }
        $mutex.Dispose()
    }
}
