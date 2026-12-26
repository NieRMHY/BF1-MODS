# 战地 1 空爆迫击炮弹道研究

> **核心结论**：《战地 1》支援兵**空爆迫击炮**（Airburst Mortar）在寒霜 3 引擎中遵循**无空气阻力抛体 + 仰角分段初速缩放 + 3D 圆锥散布 + 3D 球形空中起爆**四层耦合模型。直接扩大射程与散布角会导致 45° 射程极值处落点塌缩为纵横比仅 `0.06~0.08` 的扁横线；将炮管仰角区间收束至 **`68° ~ 85°` 高抛区**，同步提高重力加速度与初速（保持 $v^2/g$ 不变以按 $1/\sqrt{k}$ 缩短飞行时间），并对高空起爆半径执行**勾股 3D 球面补偿**（$r = \sqrt{R^2 - h^2}$），即可在 `14.4m ~ 230.1m` 全射程形成纵横比 `0.78 ~ 0.99` 的均匀圆形空爆覆盖网。
>
> - **目标问题**：解决空爆迫击炮扩射程、改多发齐射与抬高空爆高度后出现的远距横线塌缩、高空无伤、飞行过慢与近距哑弹四类异常。
> - **适用环境**：《战地 1》（Steam 版 5161504）、Frostbite 3 EBX 资产与 FrostySdk 自动化 Mod 构建流程（建议公开网站归类：`sector: games` / `GAM`）。
> - **内容结构**：寒霜资产拓扑 → 基础抛体与速度缩放表 → 3D 圆锥散布与 45° 横线塌缩推导 → 3D 球形空爆高度几何 → 引信/标尺/镜头工程联动 → Python 验算脚本。

---

## 一、问题现象：扩射程与加散布后的三类反直觉异常

在对《战地 1》支援兵空爆迫击炮进行 Mod 改造时，若按直觉直接调高齐射发数（`1 -> 20`）、加大散布角（`6.5°`）、拉高初速扩程至 `230m` 并把空爆高度从 `3m` 抬升到 `7m`，实际进局测试会立刻出现三类典型物理异常：

1. **远距横线塌缩**：在 `230m` 最远射程处，20 发弹丸并非均匀散开成圆盘，而是挤成一条横向宽 `73.7m`、纵向深仅 `5.9m` 的细长横线（纵横比仅 `0.08`）。
2. **高空无伤现象**：仅把起爆高度抬升到 `7m` 而未补偿爆炸球半径时，空中虽出现密集爆破特效，但平地地面目标几乎不受伤害。
3. **飞行过慢与近距哑弹**：单独拉高初速不改重力会使 `230m` 飞行时间拉长至 `5~7s`；同比加大重力缩短飞行时间后，近距与高地目标又容易撞上原版 `1.0s` 引信保险导致哑弹。

上述现象全部源于经典抛体微分几何、3D 球面截圆与寒霜引擎资产参数联动，而非引擎故障。

---

## 二、寒霜 3 引擎中的迫击炮资产拓扑

《战地 1》空爆迫击炮的弹道行为分布在 4 个核心 EBX 资产中，各层职责边界清晰：

```mermaid
flowchart LR
    A["mortar_deployed<br/>部署实体"] -->|"炮管基准仰角 + 俯仰限位<br/>小地图标尺 + 俯视镜头"| B["mortar_airburst<br/>发射函数 FFD"]
    B -->|"基准初速 + 仰角缩放表<br/>齐射发数 + 圆锥散布角"| C["mortar_projectile_airburst<br/>弹丸与空爆实体"]
    C -->|"重力 g + 空气阻力 Drag=0<br/>引信 TimeToArmExplosion"| D["VeniceExplosionEntityData<br/>3D 球形空爆"]
    E["indirectfire_mortar<br/>间瞄准星数据"] -.->|"小地图准星收敛"| A
```

### 原版 vs v2.3 高抛圆形版核心 EBX 参数对照

| 所属资产 | 核心 EBX 字段 | 原版配置 | v2.3 高抛圆形版 | 物理与引擎作用 |
| :--- | :--- | :--- | :--- | :--- |
| `mortar_deployed` | `WeaponComponentData.Transform` | 基准仰角 `65°`<br>`fwd = (0, 0.9063, 0.4226)` | 基准仰角 `76.5°`<br>`fwd = (0, 0.9724, 0.2334)` | 定义炮管零位俯仰基准角 |
| `mortar_deployed` | `AimingConstraintEntityData` | `Min/MaxPitch = -20° ~ +20°`<br>实际仰角 `45° ~ 85°` | `Min/MaxPitch = -8.5° ~ +8.5°`<br>实际仰角 `68° ~ 85°` | 约束炮管仰角避开 45° 极值区 |
| `mortar_deployed` | `InterfaceDescriptorData`（`0xf79143d0`） | `Int32 3`（标尺 `125m` / 缩放 `30`） | `Int32 1`（标尺 `300m` / 缩放 `75`） | 匹配扩展后的 `230m` 射程小地图 |
| `mortar_deployed` | `FloatRangeConverterEntityData` / `0xf79143d5` | 俯视镜头高度 `7m ~ 70m` | 俯视镜头高度 `12m ~ 105m` | 提高俯视镜头以完整覆盖圆盘 |
| `mortar_airburst` | `Shot.InitialSpeed.z` | `50.0 m/s` | `207.5 m/s` | 基准出膛初速 $v_{\text{base}}$ |
| `mortar_airburst` | `Shot.InitialSpeedScaleByPitch` | `0°: 0.7 / 45°: 1.3 / 82°: 1.0` | `68°: 1.0 / 76.5°: 0.75 / 85°: 0.50` | 按仰角线性插值计算实际初速 $v(\theta)$ |
| `mortar_airburst` | `Shot.NumberOfBulletsPerShell` | `1` 发 | `20` 发 | 单次击发齐射弹丸数 |
| `mortar_airburst` | `WeaponDispersion`（站/蹲/卧） | `1° ~ 5°` | `6.5° ~ 6.5°` | 炮口 3D 圆锥散布半顶角 $\delta$ |
| `mortar_airburst` | `Shot.SpawnDelay` | `0.50 s` | `0.25 s` | 炮弹落管击发延迟 |
| `mortar_projectile_airburst` | `BulletEntityData.Gravity` / `Drag` | `g = -45 m/s²`, `Drag = 0` | `g = -130 m/s²`, `Drag = 0` | 恒定重力加速度（无空气阻力） |
| `mortar_projectile_airburst` | `BulletEntityData.TimeToArmExplosion` | `1.0 s` | `0.3 s` | 空爆引信解除保险时间 |
| `mortar_projectile_airburst` | `VeniceExplosionEntityData.Transform.trans.y` | `3.0 m` | `7.0 m` | 空爆起爆高度 $h$ |
| `mortar_projectile_airburst` | `InnerBlastRadius` / `BlastRadius` | `2.0 m / 7.0 m`（`65` 伤） | `10.5 m / 17.0 m`（`85` 伤） | 3D 球形满伤半径 / 外溅射半径 |
| `mortar_projectile_airburst` | `MaxOcclusionRaycastRadius` / `AllowDamageToOwner` | `1.0 m` / `True` | `2.5 m` / `False` | 掩体绕射容差与关闭自伤 |

---

## 三、基础抛体方程与 `InitialSpeedScaleByPitch` 缩放机制

`mortar_projectile_airburst` 的空气阻力 `Drag = 0`，平地弹道服从严格解析抛物线。设炮管仰角为 $\theta$，通过 `InitialSpeedScaleByPitch` 分段线性插值得到的速度倍率为 $s(\theta)$，则出膛初速为：

$$v(\theta) = v_{\text{base}} \cdot s(\theta)$$

设 $g = |\text{Gravity}|$，在平地（$y = 0$）条件下，飞行时间 $T(\theta)$、水平射程 $R(\theta)$ 与最高弹道顶点 $H(\theta)$ 分别为：

$$T(\theta) = \frac{2\,v(\theta)\sin\theta}{g}, \qquad R(\theta) = \frac{v(\theta)^2 \sin(2\theta)}{g}, \qquad H(\theta) = \frac{v(\theta)^2 \sin^2\theta}{2g}$$

### 1. 速度缩放表的工程意义

如果出膛初速为固定常数，仅靠 $\sin(2\theta)$ 调节射程会导致近距射程压缩困难，且飞行时间 $T \propto \sin\theta$ 会呈现“越打近处飞得越久”的逆反手感。引入 `InitialSpeedScaleByPitch` 后：

- **原版**：$45^\circ$ 处 $s = 1.3$（$v = 65.0\text{ m/s}$，$R_{\max} = 65^2 \sin 90^\circ / 45 = 93.9\text{ m}$），$82^\circ \sim 85^\circ$ 处 $s = 1.0$（$v = 50.0\text{ m/s}$，最小射程 `9.6m`），全射程飞行时间稳定在 `2.04s ~ 2.29s`。
- **v2.3 高抛版**：仰角锁定在 `68° ~ 85°`，配合 $68^\circ \to 1.0$、$76.5^\circ \to 0.75$、$85^\circ \to 0.50$：
  - `68°` 最远射程：$R = 207.5^2 \sin 136^\circ / 130 \approx 230.1\text{ m}$，飞行时间 $T \approx 2.96\text{ s}$；
  - `85°` 最近射程：$R = 103.75^2 \sin 170^\circ / 130 \approx 14.4\text{ m}$，飞行时间 $T \approx 1.59\text{ s}$。

### 2. 重力-飞行时间缩放定律

保持目标射程 $R$ 与仰角 $\theta$ 不变，若将 $v^2$ 与 $g$ 同比放大 $k$ 倍，射程公式中的 $k$ 完全约去，而飞行时间按 $1/\sqrt{k}$ 压缩：

$$T' = \frac{2(\sqrt{k}\,v)\sin\theta}{k\,g} = \frac{T}{\sqrt{k}}$$

将重力由 `-45` 提升至 `-130`（$k \approx 2.89$），即可在保持 `230m` 射程与 `68°` 高抛几何形态完全不变的前提下，将飞行时间从 `5.03s` 缩短至 `2.96s`。

---

## 四、3D 圆锥散布投影与 45° 横线塌缩推导

当炮管位于仰角 $\theta$ 时，`WeaponDispersion` 会围绕炮管轴线 $\hat{b} = (0, \sin\theta, \cos\theta)$ 构造一个半顶角为 $\delta$ 的 **3D 圆形散布锥**。同一发齐射中的所有弹丸共用该瞬间的初速 $v = v(\theta)$，仅发射方向在圆锥内随机偏转。

取与 $\hat{b}$ 正交的两个单位基向量：
- **横向偏航基向量**（水平垂直于射面）：$\hat{e}_1 = (1, 0, 0)$
- **纵向俯仰基向量**（射面内垂直于炮管）：$\hat{e}_2 = (0, \cos\theta, -\sin\theta)$

圆锥边界上方位角 $\varphi \in [0, 2\pi)$ 对应的发射方向为：

$$\hat{d}(\varphi) = \cos\delta\,\hat{b} + \sin\delta\bigl(\cos\varphi\,\hat{e}_1 + \sin\varphi\,\hat{e}_2\bigr)$$

代入平地落地公式 $t = \frac{2 v d_y}{g}$、$(X, Z) = (v d_x t,\; v d_z t)$，可精确解出落点散布椭圆的主轴尺寸。

### 1. 横向宽度 $W$（纯左右偏航 $\varphi = 0, \pi$）

此时 $\hat{d} = (\pm\sin\delta,\; \cos\delta\sin\theta,\; \cos\delta\cos\theta)$，飞行时间 $t = \frac{2v\cos\delta\sin\theta}{g}$，单侧最大横偏为：

$$X_{\max} = v\sin\delta \cdot \frac{2v\cos\delta\sin\theta}{g} = \frac{v^2 \sin(2\delta)\sin\theta}{g}$$

落点区域**总横向宽度**精确等于：

$$W(\theta, \delta) = 2 X_{\max} = \frac{2\,v^2 \sin(2\delta)\sin\theta}{g} \approx \frac{4\,v^2 \sin\theta}{g}\,\delta$$

### 2. 纵向纵深 $D$（纯上下俯仰 $\varphi = \pm\frac{\pi}{2}$）

此时射程为 $Z(\alpha) = \frac{v^2\sin\bigl(2(\theta+\alpha)\bigr)}{g}$，$\alpha \in [-\delta, +\delta]$：

- **远离 45° 极值区**（$\theta > 45^\circ + \delta$）：由一阶导数 $\frac{\partial R}{\partial\theta} = \frac{2v^2\cos(2\theta)}{g}$ 主导，总纵深近似为：

  $$D(\theta, \delta) \approx \frac{2\,v^2 |\cos(2\theta)|}{g} \cdot (2\delta) = \frac{4\,v^2 |\cos(2\theta)|}{g}\,\delta$$

- **位于 45° 极值点**（$\theta = 45^\circ$）：由于 $\cos(2 \times 45^\circ) = \cos 90^\circ = 0$，**一阶纵深灵敏度精确为零**。无论弹丸向上偏 $+\delta$ 还是向下偏 $-\delta$，射程都同时缩短：

  $$Z(45^\circ \pm \delta) = \frac{v^2\sin(90^\circ \pm 2\delta)}{g} = R_{\max}\cos(2\delta) \approx R_{\max}(1 - 2\delta^2)$$

  所有弹丸全部压缩在 $[R_{\max}\cos(2\delta),\; R_{\max}]$ 这一二阶小量窄带内：

  $$D(45^\circ, \delta) = R_{\max}\bigl(1 - \cos(2\delta)\bigr) = \frac{2\,v^2 \sin^2\delta}{g}$$

### 3. 落点纵横比闭式公式

将 $D$ 与 $W$ 相除，速度 $v$ 与重力 $g$ 全部消去，得到仅取决于仰角 $\theta$（及极值点处散布角 $\delta$）的**纯几何纵横比定律**：

$$\frac{D}{W} \approx \begin{cases} \dfrac{|\cos(2\theta)|}{\sin\theta}, & \theta > 45^\circ + \delta \\[12pt] \dfrac{\tan\delta}{2\sin 45^\circ} \approx 0.707\,\delta, & \theta = 45^\circ \end{cases}$$

直接代入角度即可看出原因与解法：
- 在 `45°` 处：原版 `5°` 散布纵横比仅 `0.06`，改到 `6.5°` 也仅 `0.08`，落点必然塌缩成细长横线。
- 将最小仰角抬升至 `68°` 以上后：
  - `68°`：$|\cos 136^\circ| / \sin 68^\circ \approx 0.78$（饱满近圆）；
  - `76.5°`：$|\cos 153^\circ| / \sin 76.5^\circ \approx 0.92$（标准圆盘）；
  - `85°`：$|\cos 170^\circ| / \sin 85^\circ \approx 0.99$（近乎正圆）。

### 4. 三组弹道方案 3D 圆锥精确数值对比

以下数据由 3D 圆锥边界 360° 精确采样计算得出：

#### 原版迫击炮（`45° ~ 85°`，`v_base = 50`，`g = -45`，`disp = 5°`）

| 仰角 $\theta$ | 实际初速 $v$ | 中心射程 $R$ | 飞行时间 $T$ | 纵深 $D$ | 宽度 $W$ | 纵横比 $D/W$ | 落点形态 |
| :---: | :---: | :---: | :---: | :---: | :---: | :---: | :--- |
| `45.0°` | `65.0 m/s` | `93.9 m` | `2.04 s` | `1.4 m` | `23.1 m` | `0.06` | 极扁横线 |
| `55.0°` | `60.9 m/s` | `77.6 m` | `2.22 s` | `9.8 m` | `23.5 m` | `0.42` | 扁椭圆 |
| `65.0°` | `56.9 m/s` | `55.1 m` | `2.29 s` | `16.1 m` | `22.7 m` | `0.71` | 较圆 |
| `75.0°` | `52.8 m/s` | `31.0 m` | `2.27 s` | `18.7 m` | `20.8 m` | `0.90` | 圆形 |
| `85.0°` | `50.0 m/s` | `9.6 m` | `2.21 s` | `19.0 m` | `19.2 m` | `0.99` | 正圆 |

#### 典型误区方案（保留 `45° ~ 85°` 直接扩程至 `230m`，`disp = 6.5°`）

| 仰角 $\theta$ | 实际初速 $v$ | 中心射程 $R$ | 飞行时间 $T$ | 纵深 $D$ | 宽度 $W$ | 纵横比 $D/W$ | 异常诊断 |
| :---: | :---: | :---: | :---: | :---: | :---: | :---: | :--- |
| `45.0°` | `173.0 m/s` | `230.2 m` | `1.88 s` | `5.9 m` | `73.7 m` | `0.08` | 20 发全部排成横向直线 |
| `55.0°` | `151.4 m/s` | `165.6 m` | `1.91 s` | `27.1 m` | `65.2 m` | `0.42` | 仍呈严重扁椭圆 |

#### v2.3 高抛圆形版（锁定 `68° ~ 85°`，`v_base = 207.5`，`g = -130`，`disp = 6.5°`）

| 仰角 $\theta$ | 实际初速 $v$ | 中心射程 $R$ | 飞行时间 $T$ | 纵深 $D$ | 宽度 $W$ | 纵横比 $D/W$ | 落点面积 | 20 发空爆覆盖倍率 |
| :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| `68.0°` | `207.5 m/s` | `230.1 m` | `2.96 s` | `107.2 m` | `138.3 m` | `0.78` | `11,643 m²` | `1.30×` |
| `72.0°` | `183.1 m/s` | `151.6 m` | `2.68 s` | `93.9 m` | `110.4 m` | `0.85` | `8,138 m²` | `1.85×` |
| `76.5°` | `155.6 m/s` | `84.6 m` | `2.33 s` | `74.7 m` | `81.5 m` | `0.92` | `4,782 m²` | `3.15×` |
| `80.0°` | `134.3 m/s` | `47.4 m` | `2.03 s` | `58.6 m` | `61.5 m` | `0.95` | `2,830 m²` | `5.33×` |
| `85.0°` | `103.8 m/s` | `14.4 m` | `1.59 s` | `36.7 m` | `37.1 m` | `0.99` | `1,069 m²` | `14.10×` |

> **近距越顶与自伤风险**：在最近射程 `85°` 且散布 `6.5°` 时，最大仰角扰动可达 `85° + 6.5° = 91.5°`（已越过天顶），少量炮弹会落在炮位后方约 `4.3m` 处。因此高抛大散布齐射必须将 `AllowDamageToOwner` 设为 `False`，否则近距击发会直接炸毁自身炮位。

---

## 五、3D 球形空爆的高度效应与勾股补偿

寒霜引擎的 `mortar_projectile_airburst` 并非在空中按海拔触发引信，而是通过 `VeniceExplosionEntityData` 上的局部高度偏移实现空爆：
- `Transform.trans.y = h`（原版 `3.0m`，v2.3 为 `7.0m`）
- `UseEntityTransformForDetonationEffect = true`

爆炸区域是以地面落点正上方高度 $h$ 为球心的 3D 球体，内球半径 $R_{\text{in}}$ 为满伤害区，外球半径 $R_{\text{out}}$ 为伤害衰减边界。

```text
                ●  爆炸球心 (高度 h)
              / | \
        R_in /  |h \ R_out
            /   |   \
  =========*====+====*=========  平地地面 (z = 0)
           |r_in|
           |<--- r_out --->|
```

### 1. 水平截圆半径公式

爆炸球与高度 $z$ 平面（平地 $z = 0$，站立士兵胸口 $z \approx 1.2\text{ m}$）相交的有效水平半径服从勾股定理：

$$r_{\text{full}}(z) = \begin{cases} \sqrt{R_{\text{in}}^2 - (h - z)^2}, & R_{\text{in}} > |h - z| \\ 0, & R_{\text{in}} \le |h - z| \end{cases}, \qquad r_{\text{splash}}(z) = \sqrt{R_{\text{out}}^2 - (h - z)^2}$$

三组配置代入结果对比如下：

| 配置方案 | 空爆高度 $h$ | 3D 球半径 $R_{\text{in}} / R_{\text{out}}$ | 平地（$z = 0$）满伤 / 溅射半径 | 站立士兵（$z = 1.2\text{ m}$）满伤 / 溅射半径 | 实战表现 |
| :--- | :---: | :---: | :---: | :---: | :--- |
| 原版空爆 | `3.0 m` | `2.0 m / 7.0 m` | `0.00 m` / `6.32 m` | `0.87 m` / `6.76 m` | 满伤球碰不到平地，匍匐目标无法吃满 65 伤 |
| 未补偿抬高版 | `7.0 m` | `2.0 m / 7.0 m` | `0.00 m` / `0.00 m` | `0.00 m` / `3.92 m` | 球底擦地，平地目标完全无伤 |
| v2.3 补偿版 | `7.0 m` | `10.5 m / 17.0 m` | `7.83 m` / `15.49 m` | `8.75 m` / `15.98 m` | 单发地面覆盖直径 `31m`（`754 m²`），高空炸开且地面高致命 |

### 2. 抬高空爆高度至 `7m` 的实战价值

在做好 3D 半径补偿的前提下，将起爆高度从 `3m` 抬升到 `7m` 具备两个明确优势：

1. **越过战壕与矮墙的俯射遮挡优势**：寒霜引擎爆炸结算会从球心向目标发射遮挡射线（配合 `MaxOcclusionRaycastRadius` 绕射容差）。面对 `1.5m` 高的战壕胸墙或半墙，`h = 3m` 时球心仅高出墙顶 `1.5m`，墙后目标极易被判遮挡；抬升至 `h = 7m` 后，球心高出墙顶 `5.5m`（高差扩大 `3.67×`），射线以陡峭俯角直接灌入战壕与弹坑，叠加 `MaxOcclusionRaycastRadius = 2.5m` 可有效清除掩体后步兵。
2. **视野清洁度与空间压迫感**：20 发破片在半空 `7m` 处展开环形烟团，避免贴地泥土特效遮蔽己方视野，同时在大范围战场上空形成清晰的高空破片网。

---

## 六、外围引擎联动校准

完成核心弹道与爆炸参数后，还需同步对齐 3 处外围机制，避免游戏内交互脱节：

1. **引信解除保险时间**（`TimeToArmExplosion`）：原版 `1.0s` 适配慢速弹道；改为 `g = -130` 后近距飞行仅 `1.59s`，命中屋顶或高坡目标可能不到 `1.0s` 即碰撞触发哑弹，必须压缩至 `0.3s`。
2. **小地图标尺与俯视镜头**（`mortar_deployed` / `_he` / `_preview`）：将 `InterfaceDescriptorData` 的 `0xf79143d0` 由 `Int32 3`（`125m` 标尺 / 缩放 `30`）切换为 `Int32 1`（`300m` 标尺 / 缩放 `75`），并将俯视镜头高度（`0xf79143d5` 与 `FloatRangeConverterEntityData.OutEnd`）由 `70m` 提高至 `105m`，确保 `230m` 落点完整留在小地图与俯视画面内。
3. **小地图中心红标可见性**（`indirectfire_mortar`）：`IndirectFireWeaponData.Dispersion.MinAngle` 需保留 `0.2°` 而非归零，防止小地图瞄准圈收缩至 0 像素时中心落点红点消失。

---

## 七、Python 弹道与散布验算脚本

运行以下标准库脚本，可验证任意初速、重力、仰角区间、散布角与空爆高度对应的射程、纵横比、地面杀伤半径及多发覆盖倍率：

```python
import math


def lerp_scale(theta_deg, pts):
    if theta_deg <= pts[0][0]:
        return pts[0][1]
    if theta_deg >= pts[-1][0]:
        return pts[-1][1]
    for (x0, y0), (x1, y1) in zip(pts, pts[1:]):
        if x0 <= theta_deg <= x1:
            return y0 + (y1 - y0) * (theta_deg - x0) / (x1 - x0)


def analyze_mortar(theta_deg, v_base, g, pitch_scales, disp_deg, h=7.0, r_in=10.5, r_out=17.0, pellets=20):
    v = v_base * lerp_scale(theta_deg, pitch_scales)
    th, d = math.radians(theta_deg), math.radians(disp_deg)
    r0 = v * v * math.sin(2 * th) / g
    t0 = 2 * v * math.sin(th) / g

    xs, zs = [], [r0]
    for deg in range(360):
        phi = math.radians(deg)
        dx = math.sin(d) * math.cos(phi)
        dy = math.cos(d) * math.sin(th) + math.sin(d) * math.sin(phi) * math.cos(th)
        dz = math.cos(d) * math.cos(th) - math.sin(d) * math.sin(phi) * math.sin(th)
        if dy <= 1e-3:
            continue
        t = 2 * v * dy / g
        xs.append(v * dx * t)
        zs.append(v * dz * t)

    if th - d <= math.radians(45) <= th + d:
        zs.append(v * v / g)

    depth = max(zs) - min(zs)
    width = max(xs) - min(xs)
    aspect = depth / width if width > 0 else 0.0
    r_ground_full = math.sqrt(max(0.0, r_in**2 - h**2))
    r_ground_splash = math.sqrt(max(0.0, r_out**2 - h**2))
    disc_area = math.pi * (depth / 2) * (width / 2)
    coverage = (pellets * math.pi * r_ground_splash**2) / disc_area if disc_area > 0 else 0.0

    return {
        "theta": theta_deg,
        "v": v,
        "R": r0,
        "T": t0,
        "depth": depth,
        "width": width,
        "aspect": aspect,
        "r_full": r_ground_full,
        "r_splash": r_ground_splash,
        "coverage": coverage,
    }


if __name__ == "__main__":
    scales = [(68.0, 1.0), (76.5, 0.75), (85.0, 0.50)]
    for th in [68.0, 72.0, 76.5, 80.0, 85.0]:
        m = analyze_mortar(th, v_base=207.5, g=130.0, pitch_scales=scales, disp_deg=6.5)
        print(
            f"仰角={m['theta']:4.1f}° | 射程={m['R']:5.1f}m | 飞行={m['T']:.2f}s | "
            f"散布={m['depth']:5.1f}m×{m['width']:5.1f}m (纵横比 {m['aspect']:.2f}) | "
            f"地面满伤/溅射={m['r_full']:.2f}m/{m['r_splash']:.2f}m | 20发覆盖={m['coverage']:.2f}x"
        )
```
