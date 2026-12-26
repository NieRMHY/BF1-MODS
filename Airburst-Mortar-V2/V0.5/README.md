# 空爆迫击炮 V2（40 发纯破片 · 远程大扩散 · 1 秒部署 CD）

基于 [maniac1um/BF1-MODS](https://github.com/maniac1um/BF1-MODS) 原版空爆迫击炮 1.1 二次开发。

## 改动明细
- `gameplay/gadgets/support/mortar/mortar_airburst`：去除燃烧弹/高爆附加组件，直接改为 40 发纯空爆破片；`InitialSpeed.z = 75`（最大射程约 `210m`）；齐射散布 `10°`；弹量 `99` 发 + `1s` 自动补弹；射速 `45`
- `gameplay/gadgets/support/mortar/mortar_projectile_airburst`：`TimeToLive = 25s`；爆炸伤害 `85`；爆炸半径 `8m / 15m`；关闭自伤
- `gameplay/gadgets/support/mortar/mortar`：部署冷却 `45s -> 1s`，可用部署次数 `99`，`DeployTime = 0`
- `gameplay/gadgets/support/mortar/persistentammo_mortar`：出生即自带部署弹药
