# BF1-MODS（个人二次开发增强版）

基于 [maniac1um/BF1-MODS](https://github.com/maniac1um/BF1-MODS) 进行二次开发的《战地 1》（5161504）离线单机爽玩模组与工具集，适配 **Misaka_Mikoto_01** 发布的 **BF1BOT v0.5.1** 离线底座与 **BF1BotAI v2.1.0**，采用纯代码（C# + FrostySdk）自动化构建可复现 `.fbmod`。

## 致谢与来源声明

- **原空爆迫击炮 Mod 与双端启动思路**：感谢原作者 [maniac1um/BF1-MODS](https://github.com/maniac1um/BF1-MODS)（本项目保留原仓库 `Airbust Motar/` 与 `Start.bat`，并补齐缺失的 `V0.5/files.json`）
- **离线人机底座**：感谢 [Misaka_Mikoto_01](https://github.com) 的 BF1BOT v0.5.1 离线人机项目
- **模组加载工具**：[Frosty Mod Manager 1.0.6.3](https://github.com/CadeEvs/FrostyToolsuite/releases/tag/v1.0.6.3)

> 本仓库仅包含 Mod 源码、自制 `.fbmod` 与启动/辅助脚本，**不包含**游戏本体、离线补丁或 Frosty 程序。

---

## 本仓库收录的定制模组

### 1. 支援兵双迫击炮增强包 · 20 发高抛圆形空爆 + 234mm 攻城重炮（v2.3）
- 成品位置：[Airburst-Mortar-V2/V0.5/Mod/BF1-Airburst-Frag-40-Pro.fbmod](Airburst-Mortar-V2/V0.5/Mod/BF1-Airburst-Frag-40-Pro.fbmod)
- **空爆迫击炮（高抛圆形大覆盖版）**：
  - **消除远距扁椭圆/横线散布**：将炮管基础仰角由 `65°±20°`（`45°~85°`）调整为高抛区间 **`76.5°±8.5°`（`68°~85°`）**，同步升级弹道至 `InitialSpeed.z = 207.5`、`Gravity = -130`（`InitialSpeedScaleByPitch` 校准至 `68°:1.0 / 76.5°:0.75 / 85°:0.50`），最远 `230m` 处散布纵横比由 `0.09` 提升至 **`0.77`（近圆形）**，中近距 **`0.85~0.98` 标准正圆**；
  - **20 发高空破片大圆盘**：单轮齐射调整为 **`20` 发**纯空爆破片，`6.5°` 高抛散布在 `230m` 满射程形成约 **`110~140m` 超大覆盖圆盘**；空爆高度 `7m`，爆炸球 `10.5m / 17m`（地面满伤 `7.8m` / 溅射 `15.5m`，单发伤害 `85`，遮挡穿透 `2.5`，关闭自伤），飞行时间 `1.6~2.96s`，起爆引信 `0.3s`，落管延迟 `0.25s`；
- **高爆迫击炮（单发 234mm BL 9.2" / 列车超重攻城炮）**：
  - **全图防崩溃移植攻城重炮**：保留 `Mortar_Projectile_Frag` 全图双 Bundle 安全弹体，注入 BL 9.2" 攻城榴弹炮 / 装甲列车 240mm 超重迫击炮同款破坏材质（Bullet `1007779840` + Explosion `946503680`，触发 XL 巨型弹坑与拆楼效果）、重炮长烟尾迹（`FX_SmokeTrail_CommanderArtillery`）与重炮音效；
  - **单发精准重击**：每次 1 发（散布 `0.5°~1.0°`），直击反装甲伤害 **`150`**（`ImpactImpulse = 7000`）+ 爆炸伤害 **`120`**，爆炸半径 **`5m / 12m`**，冲击波 `20m`、震屏 `2.5`，关闭自伤；
- **双迫击炮统一小地图与极速部署**：
  - `Mortar_Deployed` / `Mortar_Deployed_HE` / `Mortar_Deployed_Preview` 全部切换至 `AimArtillery` **`Int32 1`（`300m` 标尺 / 缩放 `75`）** + `105m` 俯视镜头，烟雾弹同步 `~230m` 高抛；两款迫击炮部署 CD 均压缩至 **`1s`**、部署次数 `99`、弹药 `99` 发 + `1s` 自动补弹。

### 2. 四兵种专属爆炸子弹武器包
- 成品位置：[Explosive-Arsenal/V0.5/Mod/BF1-Explosive-Arsenal-4Class.fbmod](Explosive-Arsenal/V0.5/Mod/BF1-Explosive-Arsenal-4Class.fbmod)
- 每把武器采用**独立克隆的内部 `BulletEntityData` + 全图公共 `weaponsbundlecommon` 爆炸特效**，不影响其他任何武器、全图防崩溃、关闭自伤：

| 兵种 | 专属武器 | 爆炸特效与范围 | 爆炸伤害 | 弹匣 / 手感 |
| --- | --- | --- | --- | --- |
| **突击兵** | **SMG 08/18** | 小范围高频爆炸（`1.2m / 2.5m`） | `45` | `999 × 99` 无限弹匣 + 永不过热 |
| **医疗兵** | **Fedorov Avtomat（费德洛夫）** | 中范围爆炸（`1.8m / 3.5m`） | `65` | `999 × 99` 无限弹匣 |
| **支援兵** | **M1917 MG（勃朗宁）** | 小范围压制爆炸（`1.2m / 2.5m`） | `45` | `999 × 99` 无限弹匣 + 永不过热 |
| **侦察兵** | **Martini-Henry（马提尼-亨利）** | 大范围高伤重爆（`3.0m / 6.5m`） | `130` | **保留经典单发拉栓换弹手感**，`200` 备弹 |

### 3. 全载具与巨兽无双包（无限弹药 + 零过热 + 无冷却 + 3 倍载具槽位 + 极速巨兽）
- 成品位置：[Vehicles-Unlimited/V0.5/Mod/BF1-Vehicles-Unlimited-NoCD.fbmod](Vehicles-Unlimited/V0.5/Mod/BF1-Vehicles-Unlimited-NoCD.fbmod)
- **核心改动**（共修改 `145` 个 EBX 资产，全部通过二进制布局与数组索引校验）：
  - **112 个载具/巨兽/固定武器 + 13 个载具技能配备**：坦克、飞机、重轰、舰船、固定炮与四大巨兽（飞艇/装甲列车/无畏舰/夏尔 2C）全面实现无限弹匣（`999` / `-1`）、无限备弹、零过热、极速装填（`<=0.15s`），紧急修理/履带修理/烟雾/毒气/弹药医疗补给等载具技能冷却压缩至 `0.5s`
  - **19 个常规载具生成器优化**（坦克/飞机/骑兵/装甲车/运兵车/鱼雷艇/驱逐舰/海岸飞艇，不动巨兽防撞车）：解除团队级同时在场上限、单槽位上限提升至 **`3`**（AI 开走载具后依然能再刷一辆）、重生延迟由 `90s` 压缩至 **`3s`**
  - **征服模式巨兽极速提前登场**：解锁门槛由 `50%` 兵力降至 **`2%`** 兵力，落后分差门槛降至 **`20` 分**（开局约 1 分钟即可登场）

---

## 配套工具（`tools/`）

1. **双模式启动器**（`tools/Start_BF1_Mods.bat` / `tools/Launch_BF1_Mods.ps1`）：
   - 自动识别 `ModData\` 下所有方案，支持任意单/多 Mod 组合，内置独立服启动进度提示与引导进程提前退出自动重试
   - **模式 1 · 独立服务器模式（`UseDedicatedServer=1`）**：帧率最优，自动拉起全图全模式随机轮换并打开增强网页管理面板 `http://127.0.0.1:10722/`
   - **模式 2 · 主菜单自由选图模式（`UseDedicatedServer=0`）**：启动正常进主菜单、自由选图/行动、点「离开」正常退回主菜单
2. **全地图全模式随机轮换 + 增强 Web 管理面板**（`tools/bf1_random_rotation.py` / `tools/Start_Random_Rotation_Panel.bat`）：
   - 动态读取本地 BF1BOT v0.5.1 官方支持的全部 **32 张地图 × 6 种模式 = 134 组有效组合**，绝不产生不支持的组合
   - 每次启动自动随机开局图与模式（并同步 `config.txt` 默认人机数），每打完一局自动洗牌下一张随机图与模式（防连续重复同图）并填满 32 格全图轮换
   - 在 `http://127.0.0.1:10722/` 无缝融合原生 `10721` 管理界面，支持直接下拉手动指定任意地图与模式为「下一张（不打断本局）」或「立即切换」，也可随时重抽下一张、立即随机切图或筛选参与随机的模式池；绑定独立服 PID，关服自动退出
3. **仅人类玩家无限血量**（`tools/Start_Player_Godmode.bat` / `tools/bf1_player_godmode.py`）：
   - 纯内存只锁定人类玩家（按 `config.txt` 的 `Name` 识别，自动排除所有 Bot），**绝不影响 63 个人机被正常击杀**
   - 同时兼容独立服 `-server` 与房主模式；按 `Enter` 暂停/开启，按 `Q` 恢复 100 血退出

---

## 从源码重新构建 `.fbmod`

需要本机已安装 Frosty Mod Manager 1.0.6.3（已建立 `bf1.cache`）与《战地 1》（5161504）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\src\ModBuilder\build.ps1
```

修改 `src/ModBuilder/Program.cs` 中的射程、扩散角、爆炸半径或武器列表后，执行上条命令约 3 秒即可重新生成并自动回读校验全部 `.fbmod`。
