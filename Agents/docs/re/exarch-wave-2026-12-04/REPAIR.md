# 焚界者（The Searing Exarch）逐技能完整修复文档

- 目标客户端：**3.29.3c / 3.29.3d**（`CleansingBoss` / 关卡 `MapWorldsPrimordialBoss3`）
- 文档日期：2026-12-22
- 性质：**修复设计与证据台账**（未改代码；按此文档逐项实现与验收）
- 证据纪律：沿用项目四档（`read-in-build` / `read-in-disassembler` / `inferred-from-caller` / `not-established`）；对玩家可读结论另给 **高 / 中 / 低** 置信度。

## 证据来源与缩写

| 缩写 | 位置 | 说明 |
|---|---|---|
| `R` | `Agents/docs/re/exarch-wave-2026-12-04/REPORT.md` | 总报告（表 + clip + 反编译 + 地图/入口） |
| `A`–`E` | `Agents/docs/re/exarch-wave-2026-12-04/notes/` | A 数据表 / B 动画特效 / C 时间轴 / D Wiki / E 代码动作 |
| `W` | `_research/exarch-wiki-2026-12-22/` | 2026-12-22 抓取的 PoE1 Wiki 原文（`The_Searing_Exarch`、`Blazing_Fragment`、版本史等） |
| `V1` | BV1iF411J7JC（2022-02-06） | 2022 攻略（3.17 时期；仅视觉，门限/命名作废） |
| `V2` | BV1fo4y1F7CD（2023-05-07） | 84/85 长讲解（3.21 时期；行为参考，旧数值勿照搬） |
| `V3` | BV1Vhsm69EQw（2026-11-18） | 85 级全技能逐帧拆解（文字 + 俯视示意 + 实机小窗） |
| `V4` | BV1i9eg61EgA（2026-09-17） | 召唤大师 85 实战（骷髅群 + 陨石 + 贤主光束） |
| `V-notes` | `notes/F-video-frames.md` §1–§5 | 截帧记录；高帧率帧在 `_research/exarch-video-2026-12-22/` |
| `CDB` | `data/client.db` | 客户端解码表（只读） |

**证据优先级**：`CDB` + `.act/.ao/.ot` 原文 > Wiki 当前原文 > 社区攻略/视频口述。冲突必须显式记录，不得静默合并。

### 术语澄清：贤主 = The Maven（不是 Boss、不是灭界者）

> 译名依据：poedb `/cn/The_Maven` 标题「贤主」（`贤主 传奇 /13`）、邀请函 `贤主之邀：恐惧` = Maven's Invitation: The Feared；台服「释界/釋界」。详见 `Agents/docs/re/atlas-boss-wave-2026-12-04/notes/A-wiki.md` 的命名订正节与 `REPORT.md` §1.1。

| 中文（国服 / 台服） | English | 客户端内部标识 | 与本战斗的关系 |
|---|---|---|---|
| **焚界者**（社区「红王」） | **The Searing Exarch** | `CleansingBoss` / `MonsterVarieties 9588` | **本文档修复目标 = 唯一 Boss** |
| 灭界者（社区「蓝王」） | The Eater of Worlds | `ConsumeBoss`（另一族） | 另一位 Pinnacle Boss；**不是**本 Boss，也不是贤主 |
| **贤主**（台服「释界 / 釋界」） | **The Maven** | `Maven*` 资源 / `MavenBoss` 本体族 / `MavenDialog` | **第三方协助者**：Atlas 的“裁判/赞助者”，在滚雷陨石阶段用紫色光束帮玩家打掉若干陨石开洞 |

- **贤主 = The Maven = Maven**：本文正文首次称“贤主（The Maven）”，其后统一称“贤主”；仅客户端标识符、stat 名、资源名、表名保留原拼写 `Maven`（`CleansingBossMavenZap`、`cleansing_fire_maven_projectiles_to_destroy`、`MavenDialog` 等）。
- **贤主不是场上的 Boss 实体/第二血条/掉落来源**：`WorldAreas 1300` 的 `Bosses_MonsterVarietiesKeys = [9588]` 只有 `CleansingBoss`，`Monsters_MonsterVarietiesKeys = []`；客户端侧也没有把贤主作为刷怪行放进本场。她的“协助”是**脚本演出 + 光束资源 + 洞数 stat**（`read-in-build`）：
  - `MiscBeams 505` / `MiscAnimated 6414` = `CleansingBossMavenZap`（贤主光束资源）；
  - stat `cleansing_fire_maven_projectiles_to_destroy` 6→10（贤主每线打掉的陨石数）；
  - 台词：`MavenDialog 46 MavenSearingExarchEncounter` → `NPCTextAudio 12885–12899`；`47 MavenSearingExarchDefeated` → 12905–12919；`49 MavenInteractionWithSearingExarch` → 12937–12939；其中 12895/12896 = **"I shall aid my champion in this battle, if needed."**（“必要时我会助我的勇士一臂之力”），印证“贤主助玩家”。
- **不要混淆**：`MavenFight` / `MavenBoss`/`TheMaven` 是贤主自己作为 Boss 的竞技场（Absence of Mercy and Empathy）与战斗代码，**不是**焚界者这场；不要在焚界者修复中生成贤主 Boss 实体、给她血条/掉落或套用 `MavenBoss` 技能。
- **贤主的实体位置/模型未建立**：社区说“floating above the arena”，V3 字幕说“场外贤主的紫色光束”，V2 口述“贤主体积太大，站中间往上看会挡视野（暗示可见大体型模型）”。客户端只证明光束资源与开洞 stat，**没有本场贤主刷怪/位置记录**（`not-established`）。实现上只做“光束 VFX（`CleansingBossMavenZap`）+ 缺口逻辑”，光束起点先用场地外/上方占位常量并标 LOW，不生成可交互的贤主实体。

**核心陷阱（勿踩）**
1. `CleansingFireWall` **不是火焰墙**，是陨石线；火焰墙是 `SummonMovingFlameWall` + `PushMovingFlameWall`。
2. 语音绑定（`CDB.NPCTextAudio` Id 名 + `W`）：`Annihilation!` = `CleansingFireFirebug*`（12988–12990）→ 弹幕；`Incineration!` = `CleansingFireLantern*`（12991–12993）→ 灯（7396/7397）；`Cleansing!` = `CleansingFirePush*`（12994–12996）→ **推火墙**（`PushMovingFlameWall` 12183）；`Disintegration!` = `CleansingFireExtraA*`（13016–13018）→ **召火墙**（12182）；`The fires of a thousand suns!` = `CleansingFireEpicMagic*`（13007–13009）→ 陨石阶段。V1 把 `Cleansing` 标成冲刺是误标，**作废**。
3. Searing Rune 在 Wiki Skills 明列，但 **16 个 GE 中没有对应技能行**（无施放/数值绑定）。
4. 2022/2023 视频的转阶段血量（2/3、1/3、临死；84 50%/85 20%）是旧版本口述，**不可作 3.29 依据**。
5. 伤害数值的公开值均为**84 级表面值**；没有 85 级完整属性表。85 的加成只能按 85 级技能行与区域 Mod 推导，Uber 实际玩家承伤另受 70% 减伤（Mod 8721 → stat 16366）等影响。

---

## 0. 修复优先级总览

| 优先级 | # | 项目 | 当前实现 | 目标 | 置信度 |
|---|---|---|---|---|---|
| **P0** | 1 | `ExarchEffects` 完整性 | 12 个（漏 3628、12178–12181） | 16 个 GE 全量 | 高 |
| **P0** | 2 | 弹幕「Annihilation!」 | 仅 8250 `NoContact` 当陨石阶段开场；42 发/4563 完全未用 | 8250 施法 + 42 contacts×爆破 4563 + 追踪/三发（Uber） | 高（时序/数据）/中（范围） |
| **P0** | 3 | 陨石线阶段 | 4 波、7 轨、2 缺口、速度 15、滚动球近似 | 五档 `CleansingFireWall` 数据 + 8 marker 旋转算法 + 贤主（The Maven）光束开洞 | 中 |
| **P0** | 4 | 灯 Uber 收尾 | 无 10 s 火地、无 Buff 2063 | 7397 → 10 s 火地 + Cauterised Flesh（Buff 2063） | 高（buff/时长）/低（火地伤害） |
| **P0** | 5 | Searing Rune 减益时长 | Buff 2063 刷新 8 s | 离开后 10 s；补/核 stat 取值 | 高 |
| **P0** | 6 | 阶段门限 | 走默认 `[75, 50, 25]` → 3 次陨石阶段 | 见 §10 方案（建议基线 `[50]`+75 解锁灯，可配置） | 低-中（仅社区） |
| **P1** | 7 | 火焰墙时序/落点 | 朝玩家 25 格、push 后才移动、单墙 | `.ot` 朝向前方 + push contact 1.161 s 起移动 + 可叠墙 | 中 |
| **P1** | 8 | 冲撞斩 | 瞬移 + 固定 0.65 s/r=9 | 位移过程、contact 0.506 s、落地 0.833 s | 高（时序）/低（半径） |
| **P1** | 9 | 熔火牛头魔 | 未接线 | 仅 Uber、阶段开始召 1 只、常驻、`rage_01` 双砸 | 中 |
| **P1** | 10 | 符文机制细节 | 随机 3 圈、无移动、DPS=墙×0.43 | 保留近似但修 10 s/禁药/冷却；几何另列未决 | 中（机制）/低（数值） |
| **P2** | 11 | 普攻三段窗口 | 单次 `Swing(422)` | `attack_01` 锥形 + `attack_02` 两矩形窗口 | 高（窗口）/低（格换算） |
| **P2** | 12 | 表现/AI/环境 | 部分特效、无灯阶段变暗、无入场语音 | 按证据补 VFX、语音可选、CD 统一来源 | 中 |

---

## 1. 证据基线总表

| # | 中文名 | 英文名/语音 | 内部 ID（GE / 动作 / clip） | 关键时序 | 伤害基线（公开 84 表面值） | 异常/减益 | 置信度 |
|---|---|---|---|---|---|---|---|
| 1 | 普攻（镰刀连击） | Default Attack | 422 / `Melee` / `attack_01→attack_02` | 1500 ms；窗口见 §2.1 | 5604；75% 攻击伤害；75% 物→火 | 无显式；物理侧眩晕/流血低置信 | 高（时序）/低（异常） |
| 2 | 冲撞斩 | Dash Slash | 10553 `DTT…` → 7372 `GA…` / `DodgeForward` `dash_01` | 1333 ms；leave 333 / **contact 506** / land 833 | 5604；93.75%；50% 物→火；is_area_damage | 同上 | 高（时序）/中（几何） |
| 3 | 毁灭弹幕 | "Annihilation!" / Mortar | 8250 `EAS…` → 4563 `MMS…` / `SpellProjectileFire` `bug_barrage_01`；投射物 `CleansingBossBugBomb` | 4000 ms；**42 contact 1.500→3.550 s 每 50 ms**；CD 10 s；弹速 750 / 飞 833 ms / 触 753 ms | 每颗 1095–1642 物理+75%→火，+30% more，15% 火穿；Uber 每发 3 颗、spread 30→40、final −20%→+30% | **20% 点燃**（显式）；物理侧眩晕低 | 高（时序/数据）/中（范围） |
| 4 | 焚灯爆炸 | "Incineration!" | 8251 `EAS…` → 7396/7397 `GS…` / `SpellAreaOfEffectFire` `lantern_01` | 6000 ms；**唯一 contact 5.112 s**；0.888 s 收招；CD 22 s | 23191–34786 火；倍率 5.6；**圆心 +300%→×4**；不可格挡/闪避/抑制 | Uber：Buff 2063 + 10 s 火地；普通无 buff；点燃未建立 | 高 / 中（半径、火地） |
| 5 | 火焰墙 + 推墙 | "Disintegration!" / "Cleansing!" | 12182 + 12183 / `summon_flame_wall_01`、`push_flame_wall_01` | 召 2500 ms（contact 1.423）；推 2000 ms（contact 1.161）；CD 15 s / 1 s | 3308–4962 火（倍率 2.6）；Uber 行 ×2–3；推墙 0 伤 | 无显式点燃；伤害可多墙叠加（社区） | 高（时序）/中（几何） |
| 6 | 千日之火·滚雷陨石 | "The fires of a thousand suns!" | 12177–12181 / **无 clip**（挂 `teleport_idle`） | 2200 ms；CD 75 s；五档波间隔 2500/1500/1000/900/800 ms；移动延迟 2000 ms；贤主打掉 6→10（stat `maven_projectiles_to_destroy`） | 7122–10683 火；倍率 4.0；每线 20 颗；Uber 线数 16~18；常规 8~16 | **必定点燃**；不可格挡/闪避/抑制；`gauntlet_ruin_on_hit` 未解析 | 中 |
| 7 | 熔火牛头魔 | Summoned Molten Minotaur | 3628 → `SummonedSpecificMonsters` 593 → `CleansingFodder2Uber` 9550；profile 2114 | 召 1000 ms、CD 0；`rage_01` 2333 ms，slam **1.701 / 1.767 s**（66 ms 间隔），收招 0.566 s | 面板（84）：生命 7,938,297 / ES 21,979 / 伤害 2,394；3.18.1 狂暴砸击 −25% | 未建立（低） | 中 |
| 8 | 灼热符文 | Searing Rune（Searing Rune / Cauterised Flesh） | **无 GE**；Buff 2056 / 2063；`snake_rune.ao` | 无施放数据；试玩周期/运动未建立 | DoT 未发布；当前服务端 ≈ 火焰墙 DPS ×0.43（占位） | 站上：火 DoT+禁回血/盾（2056）；离开残留 10 s：−5% 最大火抗、位移冷却回复 −50%（2063） | 中高（机制）/低（数值与触发） |
| 9 | 传送 | Teleport | 无 GE；`teleport_start_01` / `teleport_01` / `teleport_end_01` | 2000 / 1866 / 666 ms；contact 0.917 / — / 0 | 0 | 无 | 中 |
| 10 | Boss 被动/阶段/场地 | — | 16 GE + `Mods`、`WorldAreas 1300`、`MapDeviceRecipes 60` | 无客户端阶段字段 | 84 级：生命 42,002,733 / ES 116,295 / 护甲 99,834；抗 火冰电 50%、混 30%；85 无完整表 | 动作速度下限 50%、眩晕后 4 s 免晕、不可击退、无尸体等 | 高（数据）/低（门限） |

---

## 2. 逐技能修复规格

### 2.1 普攻（Default Attack / `MeleeAtAnimationSpeedFireUnique` 422）

**证据**
- `.act`：`Melee = "attack_01" then "attack_02"`；`attack_01` 1500 ms；`attack_02` 接续。
- `.ao` `melee_data.damage_patterns`（`read-in-build`，C §6）：
  - `attack_01`：锥形 `Right`，半角 2.9496 rad≈169°，长 219.65、宽 23.12；命中窗口 **0.3743–0.4637 s**。
  - `attack_02`：两个镜像矩形（旋转 ±0.3316 rad≈±19°，180×240，横向偏移 ∓31）；窗口 **0.2737–0.3017 s** 与 **0.5029–0.5380 s**。
- 数据：stat set 435 `skill_physical_damage_%_to_convert_to_fire = 75`；`AttackSpeed 1500 ms`、`DamageSpread = 0`；公开伤害 **5604**、**75% 攻击伤害**；84 级攻击时间面板 1.005 s。
- `monster_melee_clocks` 的 `contact = NULL`（`clock = 1`），窗口只能靠 `.ao` 的 `melee_data`；**几何单位换算（美术单位→格）未建立**（R §24/C §41）。
- 异常：无显式点燃/流血/眩晕字段；物理部分是否触发眩晕/流血按通用规则（低置信）；无冰/电。

**现状（代码）**
- `EldritchBossFights.cs:1115–1120`：`distance <= Variety.AttackRange + 1 && now >= nextMelee` → `nextMelee = now + AttackMs/1000 + 0.35`；`Swing(player, FireUniqueMeleeEffect)`。**单次挥击**，无 `attack_02`、无三个 `melee_data` 窗口、无几何判定（走通用近战 swing 判定）。
- 转化/伤害由 `AtlasBosses.Attack` 的 stat 管线处理（75% 物→火已生效）。

**修复方案**
1. 保留单次近战基础循环与 75% 转化；将单一 `Swing` 改为**两段动作**：
   - `attack_01`：0.374–0.464 s 判定一次锥形区域（半角 169°、长 219.65、宽 23.12 美术单位）；未换算前，用**临时占位常量** `ExarchMeleeConeReachCells` / `ExarchMeleeConeHalfAngle` 并标 `TODO live`。
   - `attack_02`：在 `attack_01` 结束后广播并播放；0.274–0.302 s、0.503–0.538 s 各判定一次两个镜像矩形（±19°，180×240，偏移 31），每个窗口每人只命中一次。
   - 同一目标在多窗口/两段内是否可多次受击**未建立**；先按“每窗口独立命中、每窗口每人一次”实现并打日志验证。
2. `attack_01` 命中事件来自 `.ao` 窗口，不得用 `clip 长度 × 随机比例` 猜。
3. 不要把美术单位直接当格：先完成 `animation_default_attacks` 同源单位换算，未完成前只做占位并保留 `not-established` 注释。
4. 异常：**不添加**显式点燃概率；是否点燃由通用火伤规则/引擎决定；流血/眩晕不写死。

**验收**
- 日志出现 `attack_01` → `attack_02` 两段；窗口命中时间分别落在 0.374–0.464 / 0.274–0.302 / 0.503–0.538 s（±1 tick）。
- 两次挥击间隔≈1.5 s；单次伤害≈5604×75%（表面值）。
- 已知未决：几何格换算、多窗口叠hit规则。

---

### 2.2 冲撞斩（Dash Slash / 10553 → 7372）

**证据**
- 姿态 `DTTCleansingBossDashSlash`（10553）：CastTime **1333 ms** = `dash_01` 长度；CD **3 s**（组 36）；动作类 `DashToTarget`；槽 `DodgeForward`；clip `dash_01` 1333 ms。
- 事件（`.ao` + `monster_contact_clips` 双源）：`leave_ground@0.333 s` → **`contact@0.506 s`** → `hit_ground@0.833 s` → clip 结束 1.333 s；`FX_Dash@0.315`、`VO_AttackShort@0.558`（B §7.4）。
- 位移常量（stat set 10513）：`leap_slam_minimum_distance = 60`、`spell_maximum_action_distance_+% = −50`、`walk_emerge_extra_distance = 10`。
- 伤害本体 `GACleansingBossDashSlash`（7372）：`is_area_damage`、**50% 物理→火焰**、倍率 1.0；公开 **5604**、**93.75% 攻击伤害**。
- Wiki：`Dash Slash — Dashes and deal damage on contact. 50% of Physical Damage Converted to Fire.`（`W`）
- **未建立**：命中半径/形状（`GeometryAttack` 未命名列）、冲刺速度曲线/路径、`60` 等数据单位与格换算。

**现状（代码）**
- `EldritchBossFights.cs:1165–1174`：
  - 条件 `distance is > 14 and < 55`、`nextDashSlash = now + 13`（自设 13 s，非数据 3 s）。
  - `Swing(player, ExarchDashSlashCastEffect)` → `await Teleport(player, to, now)`（**瞬移**）→ `pending.Add((now + 0.65, to, 9, slash, FlameWallArt))`。
  - 与文档冲突：瞬移而非位移；命中 `0.65` 而非 `0.506`；半径 `9` 为自猜；特效借了 `FlameWallArt`；CD `13` 非 3 s。

**修复方案**
1. 移除 `Teleport` 与 `now + 0.65`：用位移过程驱动：
   - `castStart` 播放 10553（1333 ms 占体）；`t=0.333 s` 进入离地（可只做标记/无碰撞）；`t=0.506 s` 做一次 hit 判定；`t=0.833 s` 落地；`t=1.333 s` 结束。
   - 位移路径：从起点到“目标点”，在 0.333–0.833 s 间插值移动；目标点按 min 距离/最远距离规则约束（当前 `>14 && <55` 保留为占位，映射 `60 / −50% / 10` 待 live 校准）；不要瞬间改坐标。
2. 命中：`Attack(player, 7372)`，半径用显式占位常量 `ExarchDashHitRadius`（当前 9，注释 LOW，等 live/客户端进一步证据）；每个玩家一次；伤害由 7372 的 stat 提供（50% 物→火 / 93.75%）。
3. CD：改为数据 **3 s**（组 36）。但需注意与其它技能的调度/CD 组语义，先在配置中可调。
4. 特效：不再复用 `FlameWallArt`；使用 dash clip 自带 `FX_Dash` / 专门的 `dash_*` 美术（以 `.ao` 已证路径为准）。
5. 异常：不额外写死；物理部分通用眩晕/流血为低置信。

**验收**
- 30 fps 日志/录屏：boss 真正移动而非瞬移；命中事件在起手 +0.506 s（±1 tick）；结束 +1.333 s。
- 同一目标一次只吃一次 7372。
- 已知未决：命中半径、路径速度曲线、近战距离单位。

---

### 2.3 毁灭弹幕（"Annihilation!" Mortar / 8250 → 4563）— P0

**证据**
- 姿态 `EASCleansingBossBugBarrage`（8250）：Cast **4000 ms** = clip 长度（硬闭合）；CD **10 s**（组 2）；`EmptyActionSpell`；stat 集只有 `action_attack_or_cast_time_uses_animation_length`，**零伤害**；槽 `SpellProjectileFire` → `bug_barrage_01`。
- 节拍（`.ao` 事件 + `monster_stance_clips 9027` 42 元数组双源）：
  - `start_face@0.500`（参数 `{"data":"200 0","type":"StartFaceEventType"}`，追踪）→ **42 × `contact`：1.500→3.550 s，每 50 ms** → `end_face@3.566` → 4.000 结束。
  - 42 个 contact 位置两两不同，交替落在两条向 −Z 缓慢漂移的轨道（x≈−33 / +45）→ 推断双炮管交替（`inferred`）。
- 伤害本体 `MMSCleansingBossBugBarrage`（4563）：倍率 **2.33**，`is_area_damage`、`base_is_projectile`、**75% 物理→火**、**20% 点燃几率**、**15% 火焰穿透**；投射物 `Metadata/Projectiles/CleansingBossBugBomb`（`Projectiles` 1192）：速度 **750**、碰撞半径 **2**、10 种美术变体；`projectile_clips` 334：飞行 **833 ms** / 命中 **753 ms**，impact 行 NULL。
- 85 级行：`number_of_projectiles_override` **1 → 3**、`active_skill_damage_+%_final` **−20%→+30%**、`projectile_spread_radius` **30→40**、`active_skill_area_of_effect_radius_+%_final [50]`。
- Wiki：`Mortar — "Annihilation!" — casts a channelled version of Blazing Salvo that can turn while casting.`；Uber：`Mortar fires 2 additional projectiles per projectile fired.`
- V3（2026-11）：`喊“杀光”时连射三发穿火抗追踪球...保持横向绕圈就能全部甩开`；俯视图示三颗追踪球与横移规避。
- **未建立**：爆炸 AoE 半径；42 个 contact 坐标是 rig 本地美术单位，映射到世界坐标未建立；与 3 发齐射对应的“每 contact 是否有 3 颗”需 live 计数（客户端 override 3 支持“每 contact 投射物数=3”）。

**现状（代码）**
- `ExarchBugBarrageCastEffect = 8250`、`ExarchBugMortarEffect = 4563` 都在常量表（`AtlasBosses.cs:140,146`），但：
  - `EldritchBossFights.cs:1274–1276` 只在陨石阶段用 8250 `NoContact` 当开场姿态；
  - **4563 从未被 `Act()`/`Ticks()` 使用**；42 发出弹、追踪、爆炸、点燃、火穿全部缺失；
  - 陨石阶段近似球用的是 `bug_proj_01.ao` + 4563 伤害×1.45（L1076–1077、1301–1320），与 8250 本体无关。
- 结论：当前实现把“Enter Meteor phase 的起手”与“Annihilation 技能”混在一起，且是错误近似。

**修复方案**
1. 新建状态（如 `SealedBarrageCast`）：`StartAt`、`BornAt`、`NextContact`、`IsUber`、`Seq`。
2. 触发：常规循环中在距离允许时（当前 L1131 的条件可改）施放 `8250`，`NoContact = true`（4.0 s 零伤害），记录 `castStart`；`nextBarrage = now + 4.0 + 10.0`（Cd 由数据 10 s，具体闲置另见 §5 组 CD）。冷却、施法互相覆盖逻辑按现有 `SwingWith` 处理。
3. `Ticks` 中每帧检查：`contactTimes = 1.500 + 0.050*k (k=0..41)`（至 3.550）；到点触发一次出弹：
   - 目标/朝向：`start_face 0.5–3.566` 期间持续转向最近玩家（以 `200` 转向单位，单位语义未知，可先按"追踪目标"实现）；每次 contact 以当前目标位置/预测位置为瞄准，加 `projectile_spread_radius`（常规 30°/Uber 40° 或数据原值）扩散。
   - 投射物数：按 4563 在 boss 当前等级的 `number_of_projectiles_override` 读取（常规 1 / 85 级 3）；**不要硬编码 3**。
   - 生成投射物：`ExarchBugBombShot = ("Metadata/Projectiles/CleansingBossBugBomb", speed 750, collisionRadius 2, collisionCandidate 2, ...)`；飞行 833 ms、命中 753 ms（如现有 projectile 系统按速度算飞行，则用速度 750 + 距离自然得到；若需要定时 contact 用 753 ms 常数）。
   - 命中结算：`Attack(player, 4563)`（含 75% 物→火、+30% more、15% 火穿、20% 点燃 chance、Uber −20→+30% 规则由 stat 管线提供）；爆炸 AoE 半径用**显式占位常量** `ExarchBugBombBlastRadius`（标 LOW/未建立，不冒充已验证）。若现有投射物不支持追踪，用每 tick 朝目标限速转向实现，速度 750。
   - 每个 contact 的伤害按 4563 单独结算；命中玩家可多次吃（42 次 × N 发；复合叠加高，线上要关注性能：Uber 126 发/4 s）。
4. 移除陨石阶段 L1274–1276 用 8250 当开场的代码；陨石阶段开场改用自己的提示或正确语音。
5. 系统投射物定义：为 4563 在 `ProjectileFor`/`MonsterProjectile` 补明确映射，避免走入 fallback 拿错数据。
6. 异常：20% 点燃由 Attack 的 `Ailments` 管线按 stat 生效（需测试），15% 火穿从 stat 读取（若现有管线未自动穿透需补：穿透 15% Fire Resistance，仅该技能命中）；不额外加冻结/感电。

**验收**
- 日志：一次施放 4.0 s；42 次出弹间隔 50 ms，首 1.500 s、末 3.550 s；结束后 0.434 s clip 尾。
- 常规每 contact 1 颗、Uber（85 级）3 颗；投射物速度 750、命中≈0.75 s 后（按距离）。
- 单颗命中掉血符合 4563 表面值；点燃出现在约 20% 命中样本；15% 火穿可通过对比抗性伤害验证。
- 85 级时 42×3=126 颗性能/数量可接受；不出现 8250 零伤害姿态当开场。

---

### 2.4 焚灯爆炸（"Incineration!" / 8251 → 7396/7397）— P0

**证据**
- 姿态 `EASCleansingBossMurderLantern`（8251）：Cast **6000 ms** = `lantern_01` 长度；CD **22 s**（组 3）；零伤害；槽 `SpellAreaOfEffectFire`。
- 节拍：`lantern_01` 全程**唯一事件 `contact@5.112 s`**，之后 0.888 s 收招；无 start_face（不追踪）。
- 伤害 7396：倍率 5.6；`is_area_damage`；**不可格挡/闪避/抑制**（stat 18750 等）；**圆心 `voll_slam_damage_+%_final_at_centre=300` → ×4**；对玩家召唤物 −75%。公开值 **23,191–34,786 火焰**（84 表面值）。
- 7397（85 行/Uber）：同伤害，另加 `base_skill_effect_duration = 10000`（10 s），且 `GeometryAttack 926` 带 `BuffDefinition 2063 Cauterised Flesh`（`BuffValues [-50,-50]`）；常规 7396 不挂 buff。
- 形态（Wiki + V3）：`W`：蓄力短时间，释放极大火焰 AOE，无视 Block/Dodge/Suppression；**蓄力指示圈略大于实际命中范围**。V3：Boss 悬空聚拢金光 → 喊“烧光”引爆；示意图双圈，**圆心（内圈）四倍伤害**，`还会留十秒火地`；红斜线禁区/外圈；安全对策“平时贴着场地边缘拉扯，见聚光立刻冲出外圈，别脏中心”。
- 场景：`endgameprimordialboss3_lantern.env` `env_brightness 0.085→0.0`（灯阶段变暗，`read-in-build`）。
- **命中半径（已由数据表建立）**：7396/7397 的 `SkillID` 939/949 选择 `GeometryAttack` 行 **916/926**（`_row`），两行的 **`__col6 = 83`**。该列是圆形 AoE 半径（单位：格），与 `AukunaLightningLine`、`ExpeditionEgg`、`HarvestLanternSporeBlast` 等模块读取 `__col6` 作命中半径的用法一致，且 `league-encounters.md` 对 `GeometryAttack 425` 的 live 命中/未命中距离（10.0/12.4 格命中、16.0 格起未命中 vs `__col6=12`）验证过该列语义。旧值 13 来自多数行都带的默认列对 `__col9/__col10 = 13,13`，不是半径。
- **圆心区边界**：按引擎统一约定 `DamageMoreAtAreaCentre` 取半径的**内三分之一**（`Monsters.cs` `AreaHitLocked`：`Dist(position, aim) <= radius / 3`；`MercenaryCompanion.cs` 同），即 83/3 ≈ 27.7 格内 ×4。
- **仍未建立**：指示圈与命中圈具体比例；10 s 火地的伤害/频率/是否仅中心区域；普通版是否可点燃（行中无点燃概率）。

**现状（代码）**
- `EldritchBossFights.cs:1131–1151`：`nextAnnihilation` 控制；`explotion = level≥85 或 ItemRow 4185 ? 7397 : 7396`；`SwingWith(target, windup NoContact, 8251)`；`lantern` 记录 `now + 5.112`；`CannotBeBlocked...` 从 stat 取；`DamageMoreAtAreaCentre` 从 stat 取。
- `Ticks 1033–1047`：到点 `Effect(explosion.Where, LanternExplodeArt)`；`radius = 13`（硬编码）；`distance <= radius/3` 时按 `DamageMoreAtAreaCentre` 放大；`Hit(peer, attack, explosion.Where)`。
- 缺失与风险：
  1. **没有** 7397 的 10 s 火地；**没有** Buff 2063 施加；
  2. 半径 13 未标注来源且“指示圈略大于实际命中”未体现；
  3. `nextAnnihilation` 间隔 15 s（数据 22 s）；另注意 L1121–1129 火焰墙使用了变量名 `nextIncinerate`，与灯的 `nextAnnihilation`（8251/7396）命名易混，重构时一并改名；
  4. 内有 `DamageMoreAtAreaCentre`、从 stat；确认 `ArenaHazards.Stat(...)` 对 7396/7397 返回 +300（若是 percent 数值，直接 scale(1+300/100)=×4）。

**修复方案**
1. 时序保持：`8251` 施法 6000 ms；引爆时间 = 施法起 + **5.112 s**；之后 0.888 s 硬直（占体到 6.0 s）。冷却改数据 **22 s**（若组 CD 规则保留可配）。
2. 半径与圈层参数化：
   - `ExarchLanternHitRadius = 83`（`GeometryAttack` 916/926 `__col6`，格）；
   - `ExarchLanternCentreRadius = ExarchLanternHitRadius / 3`（引擎内三分之一约定）；中心伤害 ×(1+300%)=×4（数据 stat）；
   - 视觉指示圈半径单独常量 `ExarchLanternIndicatorRadius`，按 Wiki“略大于实际命中”设视觉比实际略大（例如 +10~20% 仅为表现，**不影响伤害判定**，注释未建立）。
3. Uber 判定统一 helper（同 §0）：`isUberExarchFight = area.Level >= 85 || MapRunOf(player)?.ItemRow == 4185`；选 7397。
4. Uber 命中处理（7397）：
   - 给命中玩家施加 Buff **2063** `ExarchCauterisedRow`，持续 **10 s**（`Buff.Seconds(10)`）。**实际服务器属性由 `AtlasBosses.PlayerStats` 读取 `state.SearingRuneUntil > now` 注入**（`BaseMaximumFireDamageResistancePct −5`、`TravelSkillCooldownSpeedPlusPctFinalFromFireRune −50`）；BuffDefinitions 2063 `IsRecovery = 0`，`BuffRows.WireValues` 不会把 `BuffValues [-50,-50]` 发给客户端，别把数值塞 packet——`GeometryAttack 926` 的 `[-50,-50]` 只说明客户端/表来源。
   - 生成 **10 s 火地**（独立 hazard，半径沿用命中圈占位；伤害/频率/是否仅中心区域数据未建立 → 设 `ExarchLanternFireGroundDps` 占位常量，显式 LOW，上传前必须实机标定或默认关闭开关由 live 决定）。记录到 `lanternFireGrounds` 清理列表。
   - 普通版 7396：**不**施加 2063、不生成 10 s 火地（客户端行无 buff，时长字段只在 7397）。
5. 文案/表现（可选 P2）：进入灯阶段时把区域 env 亮度降至 0（客户端 `.env` 已有），离开/结束恢复；播报台词可配置。
6. 异常：不额外加点燃（除非后续 live 证实）；`Cauterised Flesh` 机制说明：−5% 最大火抗、Travel 技能冷却回复 −50%、离场后持续 10 s（W/V2/V3；Buff 2063）。

**验收**
- 施法起 5.112 s 命中（非 6.0 s）；6.0 s 后 boss 才能接下一动作。
- 距中心 ≤83/3≈27.7 格的玩家伤害 = 边缘 ×4（±舍入）；≥83 格不命中；边缘命中对照公开 23,191–34,786 表面值（按引擎缩放验证）。
- 不可格挡/闪避/抑制：用带格挡/闪避的测试角色验证命中不被免伤/不被闪避。
- Uber 命中后玩家面板：火焰最大抗 −5%（或对应 −50 值）、Travel 技能冷却回复 −50%，持续 10 s；离开区域仍保持；普通版无此效果。Uber 场上出现 10 s 火地并可被 `OnCleanup` 清理。
- 已知未决：10 s 火地数值与频率、是否叠加/是否中心限定。

---

### 2.5 火焰墙 + 推墙（"Disintegration!" 12182 / "Cleansing!" 12183）— P1

**证据**
- **召墙** `SummonMovingFlameWall`（12182）：CastTime **2500 ms** = `summon_flame_wall_01`（2500 ms）；CD **15 s**（组 36）；槽 `SpellProjectileUpwardFire`；事件 `start_face@0`（`0 0`）、`end_face@1.400`、**`contact@1.423 s`**；`is_area_damage`，倍率 2.6；公开 **3308–4962 火焰**；85 级行 ×2–3 → 约 **6,616–14,886**（推算）；动作类 `0x1412cfac0`：变体 3 每帧跑路径求值并把 2 个 float 写入 `+0x354`，有 803 B wire 包（字段序未闭合）。
- **推墙** `PushMovingFlameWall`（12183）：CastTime **2000 ms** = `push_flame_wall_01`（2000 ms）；CD **1 s**（组 36）；槽 `SpellProjectileUpwardCold`；**`contact@1.161 s`**；stat set 全空、**0 伤害**；动作空壳（与 `SummonSpecificMonsters` 同构，只做移动）。
- 落点锚点：`.ot` `on_effect_event_end_face_for_SummonMovingFlameWall = { SetTargetLocation( GetLocation() + RotateLocation( [0, -25] ) ); }`；单位是 **25° 还是 25 单位** 二义（R §9 #11；按 face 语义读作偏 25° 属 `inferred`）。
- V3（2026-11）：`第二招是横贯半场的平推火墙 / 他喊灰飞烟灭 在身前拉起高墙 / 紧接着喊净化一切 朝你平推过来 / 千万别顺着火墙往后退进死角 / 趁火墙刚立起 直接位移穿到他背后 不仅绝对安全 还能白打四秒输出`；示意图：墙在 Boss 与玩家之间横贯约半场；安全区在 Boss 背后扇形。
- V2（2023-05）：85 时火墙“非常的长，最多 5 条，能站在两条甚至四条中间同时受伤”（旧版口述，可作多墙/重叠参考）。
- 数据：接触 1.423/1.161 为硬值；其他（墙长/宽/速度/寿命/重叠伤害）**未建立**。
- 命名定论（高）：`Cleansing! = Push`（`CDB.NPCTextAudio` 12994–12996 `CleansingFirePush*` + `W`）；`Disintegration! = Summon/Flame Wall`（13016–13018 `CleansingFireExtraA*`）；V1 的“Cleansing=冲刺”作废。

**现状（代码）**
- `EldritchBossFights.cs:1121–1130`：`nextIncinerate = now + 10`（自设 10 s）；`summon = Attack(…12182)`；`SwingWith(… NoContact)`；`origin = Layout.Near(ArenaHazards.Toward(pos, playerAt, 25))`（**朝玩家 25 格**）；`direction = playerAt - pos`；`flameWall = new(...)` 单个字段。
- `StepFlameWall`（L1214–1259）：
  - `CreateAt = now + summon.Seconds`；到点创建 `FlameWallArt`；
  - `if (wall.PushAt == 0 && (IsShielding || now < wall.CreateAt + 0.8)) return;` → 召墙后**额外等 0.8 s**；
  - `SwingWith(push …, NoContact)`，`PushAt = now + push.Seconds`（**2.0 s 后**才开始移动）；
  - `now < PushAt` 直接 return → **push 的 contact 1.161 s 被忽略**；
  - 之后 `elapsed >= 3` 移除（3 s 寿命）；速度 `12 cells/s`；伤害判定 `|along|<=3 && |perp|<=14`（7×28 格带），每个 wall 每个玩家只命中一次（`Contacts`）；伤害源 `Attack(12177)`。
- 与证据差距：
  1. 起点不是 `.ot` 的 `RotateLocation([0,-25])`，而是“toward player 25”；
  2. 召墙后起了 `0.8 s` 无依据延迟；
  3. 推墙的 **contact 1.161 s** 没用来启动移动；移动在 2.0 s 后，与“白打 4 s”不合（2.5+1.161≈3.66 s 更贴 4 s）；
  4. CD 10 s 非 15 s / 推 1 s；
  5. 只能存在 1 面墙（单字段），不能重叠；
  6. 召墙自身 `contact 1.423 s` 没有判定；
  7. `ExarchFireWallShot` 常数（Count 5 / Spread 0.7）与 `CleansingFireWall` 20 颗/线严重不符（当前无代码用它出弹，但定义会误导）。

**修复方案（分两层：必做 / 待校准）**

**A. 必做（证据直接）**
1. 引入墙列表 `List<FlameWallState> flameWalls`（允许并存/重叠；从单 `flameWall` 字段迁移；清理/中断遍历全部移除）。
2. 场次数据：`Direction` 固定在召墙时按 Boss→目标（玩家）方向；`CreateAt = castStart + 2.5`；`PushStartAt = CreateAt`（紧接 Push，不插 0.8 s）；`PushContactAt = PushStartAt + 1.161`；**在此刻开始移动墙**并结算接触事件；移动时长先保留 `3.0 s`、速度 `12 cells/s`（占位，LOW）。
3. 施法体：召墙 2500 ms（`Attack 12182`，走 `NoContact` 并由墙自身/1.423 s contact 判定结算，避免通用 swing 在错误位置命中）；显式在 clip 的 `contact@1.423 s` 做召墙接触判定（见下）；推墙 2000 ms `NoContact`（0 伤害，CD 参考 1 s/15 s）。
4. 起点：实现 `ExarchFlameWallOrigin(boss, target)`，依 `.ot` 语义用 Boss 朝向/目标方向的局部向量 `[0,-25]` 旋转；**保留一个明确 TODO**：若实机/坐标验证显示是“前方 25 格”而非“偏 25°”，替换该 helper；禁止再写 `Toward(pos, playerAt, 25)` 冒充 `.ot`。
5. 判定带：保留 `along ≤ ±3`、`perp ≤ ±14` 作为初始近似（约 7×28 格≈半场宽，与“横贯半场”一致）；每个墙对每玩家一次命中；伤害 `Attack(12177)`（按 boss 等级选行，85 自动 ×2–3）。若后续 live 证实持续 tick 或召墙 1.423 也命中，再改。
6. 召墙 `contact @1.423 s`：在召墙 clip 的该时刻对当前墙带/或目标点做一次 `12177` 判定（先启用但记录日志，若实机不支持则开关关闭），不要忽略 contact 事件。
7. CD：`nextFlameWall = now + 15`；推 CD 1 s 记录进注释（是否连续每 1 s 推一次未建立，先单次推进按现有移动模型）。
8. 语音/台词：不改代码；若后续加 VO，按 `CDB.NPCTextAudio` 的 `Disintegration`/`Cleansing` 绑定点。

**B. 待校准（不得静默定死）**
- 墙宽/长度：当前 7×28；V3 仅“横贯半场”。待 live 截图量。
- 移速/寿命：12 cells/s、3 s 无数据；V2 说有多墙（最多 5），寿命需 live 测。
- 推墙 CD 1 s 与 2 s clip 的叠加方式（是每 1 s 重复施放推还是 2 s 一推），`not-established`；先按一次推。
- 召墙 contact 1.423 s 是“墙体出现命中”还是别的判定，`inferred`；做成可关开关。

**验收**
- 完整序列时间轴：`t0` 召墙起手 → 1.423 s 召墙 contact 判定 → 2.5 s 召墙结束 → 立即 2.0 s 推墙起手 → 2.5+1.161=3.661 s 墙开始移动 → +3 s 结束。Boss 在这约 4.5 s 内处于占体（验证“白打约 4 秒”）。
- 玩家在 Boss 背后扇形不被墙扫到；墙朝玩家方向直线推进；两名玩家时可各吃一次。
- 允许两次施放后两墙并存，重叠区玩家被两墙各命中一次（若按 B 校准就是叠加）。
- 起点来自 `.ot` helper；日志记录 `Direction` 与 `Origin` 以核对。

**实施（2026-12-22 第四轮，live 验证通过）**
- 客户端真正生成的墙体节点由 `SummonMovingFlameWall` 动作类（`0x1412cfac0`）在 end_face 后创建（`0x141494470` → 13 个 `Metadata/Effects/SleepableEffect`，每次施放 13 个且从不清理：只有动作 variant 3/4 才移动/删除，而 0x01ab 无法携带这些字段）。Frida 抓包（`_research/exarch-wall-debug/`）：服务端 `flame_wall.ao` 对象建删成对、旧对象内存已释放；41 个客户端节点残留是满屏火的根因。
- 最终实现：不再施放 12182（起手与推墙均用无节点的 12183），墙面由服务端 37 段 `flame_wall.ao` `PermanentServerEffect` 拼成（`AnimatedFlags=8+bit0`、`AnimationId=1` = `loop` clip；`AnimationId=0` 是 rig preset 不渲染），半长 42 格（总长 84 格，用户要求 3 倍）、厚 ±3；推墙起 13.66 s 时对每段发一条 `0x1ba MoveTo`（3 s 滑行 36 格 = 12 格/s），`EndAt` 用 `RemoveEffect`（0x01a8+0x02bd 成对）删除全部段落。`AtlasBossFight.RemoveEffect` 改为 `SendWorldDestroy` 修复了 awake 特效无法删除的问题（同样惠及灯爆炸、符文、护盾等）。

**实施（2026-12-22 第三轮，已被第四轮取代）**
- 用户实测旧实现两处缺陷：①只召唤不推出；②火墙出现后不消失。旧 `StepFlameWall` 依赖 `IsShielding`/`CreateAt+0.8` 闸门且把 `PushAt = now + push.Seconds(2.0)` 当移动起点（未用 push contact 1.161 s），推墙动作若未启动则 `PushAt` 恒为 0、墙永不进入移动/结束分支；单字段 `flameWall` 也导致无法并存。
- 重写为 `List<FlameWall> flameWalls` + 统一 `StepFlameWalls`，时间轴全部锚定动作开始：召唤 `startedAt` → `ContactAt = +1.423`（生成墙体 `flame_wall.ao` + 可选首次接触判定 `ExarchFlameWallContactHits=true`）→ `+2.502` 立即 `SwingWith(12183 NoContact)` 推墙 → 推墙 `actionStarted + 1.161` 开始以 12 格/s 向目标方向平移 3 s（每 0.2 s 步进、更新墙体位置并做 7×28 格带判定，每墙每玩家一次）→ `EndAt` 强制 `RemoveEffect` 并从列表移除。`MoveAt/EndAt` 有基于召唤起点的兜底，推墙包被拒也不会滞留。
- 伤害源从错误的 `12177`（陨石线）改为 `12182`（召墙自身：3308–4962；85 行 ×2–3 ≈ 6,616–14,886）。CD 10→15 s；`nextIncinerate` 更名 `nextFlameWall`。`OnIntermissionAborted` / `OnCleanup` 清理全部墙与特效。
- 新日志：`FlameWall summon started` / `FlameWall raised at ...` / `FlameWall push ordered` / `FlameWall push started ... wall moves a-b` / `FlameWall hit ... phase=contact|sweep ...` / `FlameWall expired at ...`。
- **根因（2026-12-22 20:12 修复）**：墙“不消失/不移动”的真因不在墙逻辑，而在 `AtlasBossFight.RemoveEffect`：它用裸 `0x02bd RemoveObject`（`SendWorldRemoval`）删 `EffectObject`，而 `EffectObject` 是创建在唤醒区里的 awake `PermanentServerEffect`；客户端对 awake 对象的裸 `0x02bd` 只会把它放进 leave-wake 列表、不会立即销毁（`InstanceProtocol.cs` 注释：`0x02bd` 是 sleeping 对象的安静移除，retail 用 mid-frame `0x01a8 DestroyObject` + end-of-frame `0x02bd RemoveObject` 成对发送）。所以每次 `Effect()` 建出来的 `flame_wall.ao` 都留在客户端，沿推墙路径堆成一面“固定不动且永不消失”的巨大火墙。诊断轮把墙特效临时换成 `lantern_explode.ao`、日志打出每步 `fx=0x...`，截图里看到的是同一批从未被删掉的 `lantern_explode` 沿路径堆叠（不是技能加了爆炸）。修复：`RemoveEffect` 改调 `SendWorldDestroy(peer, effect)`（0x01a8+0x02bd 成对，唤醒态 OnDestroy）；该修复同时让灯爆炸 `lantern_explode.ao`、符文、盾等所有 `AtlasBossFight` 特效在到期/清理时真正消失。墙特效恢复 `flame_wall.ao`，移动步进 0.2→0.1 s。

---

### 2.6 千日之火·滚雷陨石（"The fires of a thousand suns!" / `CleansingFireWall` 1–5）— P0

**证据（表）**
- 五档 `GrantedEffects`：12177–12181；CastTime **2200 ms**；CD **75 s**；`Animation = NULL`（不播 Boss clip；起手时 `.ot` 在 `root_jntBnd` 挂 `on_act_teleport_idle.ao` ×2）；倍率 **4.0**；公开伤害 **7122–10683 火焰**。
- 共同 Flags/Stats：`Hits always Ignite`、`cannot be blocked or dodged or suppressed`、`base is projectile`、`apply_gauntlet_ruin_on_hit`、`trigger spawners time between min ms [500] / max ms [1500]`、`levelRequirement 83`。
- 每档数值（`CDB`）：

| 档 | GE | `delay_between_spawns` (ms) | 重复/波数 | 每线投射物 | `move_delay` | `maven_projectiles_to_destroy` | CD 组 |
|---|---|---|---|---|---|---|---|
| 1 | 12177 | 2500 | 8 | 20 | 2000 ms | 6 | 2 |
| 2 | 12178 | 1500 | 12 | 20 | 2000 ms | 7 | 3 |
| 3 | 12179 | 1000 | 16 | 20 | 2000 ms | 8 | 4 |
| 4 | 12180 | 900 | 17 | 20 | 2000 ms | 9 | 5 |
| 5 | 12181 | 800 | 18 | 20 | 2000 ms | 10 | 6 |

- 反编译 `CleansingFireWall`（`0x141a3e440`，`E §4.1`）：
  - 构造要求 **恰好 8 个 marker**（`& ~7 == 0x40`），否则打日志 `"Not enough markers for Cleansing Fire Wall!"` 并中止；
  - 8 marker 环、相邻 **90°（π/2）**；随机起点 `[4,7]` 且不与上一段相同；
  - 段间基础 **0.25 s**；state 2 等待 `0x3d5e/1000`（= `delay_between_spawns`）再放下一段；state 6 等待 `0x3d5f/1000`（= `maven_projectiles_to_destroy` 的值，6–10）后发射并转 state 7；`repeat_count` 来自 base-action 字段 `+0x2d4`（未完全命名）；
  - 每段实体 `Metadata/Projectiles/CleansingFireWall`（由数据 spawn）。
  - **未调和**：stat 名“要摧毁的投射物数”在代码中当 dwell 秒数使用；`20 projectiles/line` 与 8 marker/段计数如何组成整条线未闭合。
- 形态/规则：
  - `W`：`Fires of a Thousand Suns/Rolling Meteors — becomes invulnerable, unleashing 4~16 lines... The Maven will destroy 4~10 Rolling Meteors per line... always Ignites, bypasses all Block, Dodge, Spell Suppression.`（`The Maven`＝贤主）；Uber：`Rolling Meteor Walls range from 16 to 18 lines, rather than 8 to 16.`（同页 Skills 的 4~16 与 Uber 的 8~16 小矛盾，记冲突）。
  - `W` 版本史：3.17.1 该阶段免疫伤害；3.18.0 陨石碰撞体积加大；3.18.1c 规避/命中按每次伤害实例独立判定（非一次定全程）；3.21.1 不可格挡修复；3.20.1c 阶段死亡重进镜头修复；3.24.0/3.28.0 碎片等入口变更（详见 `W`）。
  - `V2`：场景有“像贪吃蛇的符文地板”（§2.8），陨石阶段 Grand；`V3`：火球无视格挡/法术压制、必定点燃；三条：贤主紫光打碎处=天然缺口、横竖两排同时封路时贴十字交点等错开半秒斜穿、法术图腾/寒冰墙放身前撞碎火球开路；`V4`：骷髅群阻挡、紫白光束与爆炸在群边缘。
  - 客户端 + 社区：stat `cleansing_fire_maven_projectiles_to_destroy` 6→10（贤主每线打掉颗数）+ `MiscBeams 505` / `MiscAnimated 6414` `CleansingBossMavenZap`（贤主紫束 VFX）+ `MavenDialog` 46/47/49 与台词 12895/12896 “I shall aid my champion…”；V2/V3/V4 画面/示意图均见紫白光束从场外/上方打掉陨石。**注意：这是客户端 stat/资源 + Wiki 文本 + 视频证据，不是 3.18.0 补丁内容**（3.18.0 只提到陨石碰撞体积变大、火墙/近战增强等）。
- **未建立**：档位（1–5）在何时被选中；`20` 颗与 marker 数量关系；`gauntlet_ruin_on_hit` 效果；单颗命中 AoE 半径；`trigger_spawners` 用途；阶段 HP 门限；火墙/陨石可被召唤物/图腾/Frost Wall 挡下并产生 AOE 爆炸（Wiki Strategy；V3/V4 佐证方式一致但无客户端字段）。

**现状（代码）**
- `EldritchBossFights.cs:1261–1328`：`Intermission` 进入即：
  - `meteorPhase=true`；`Shield(true)`；`Teleport(Stage)`；公告；
  - 播放 8250 当开场（错，见 §2.3）；
  - 之后固定 **4 波**（`meteorWave < 4`），每波 `SpawnMeteorWave(horizontal = wave%2==1)`；
  - `SpawnMeteorWave`：`lanes=7`、间距 9、随机 2 个缺口、速度 15 cells/s、持续 4.4 s；每 lane 生成一个 `bug_proj_01` 球（`Effect` 0.7 缩放 1.35）；滚球每 0.35 s 移动、半径 5.5 命中用 `Attack(4563)`×1.45；命中即移除并 `bug_impact.ao`。
- 缺失：12178–12181 不在 `ExarchEffects`；`CleansingFireWall` 五档全部未用；8-marker 逻辑、20 投射物/线、每档波数/间隔/move_delay/贤主打洞、always ignite/cannot_block 等均未接；3 次阶段反复 4 波近似；无牛头魔；无贤主光束；无 `gauntlet_ruin`。
- 注意：`ExarchFireWallShot` 定义为 `CleansingFireWall, speed 400, Count=5, Spread=0.7`（`AtlasBosses.cs:390–391`）与数据（每线 20 颗）不符；要么修正要么停用，避免误导。

**修复方案**
1. 将五档全部加入 `ExarchEffects`（12178–12181），并新增 `ExarchMeteorEffects = [12177..12181]`。
2. 陨石阶段重写为**档位驱动**（不再固定 4 波 7 轨）：
   - `tier` 选择：**未建立**；先做成可配置策略，默认提案：常规在 1–3 档、Uber 在 3–5 档或 4–5 档中选择（按"常规 8–16 线、Uber 16–18 线"与组 2–6）——推荐默认：`normal: 1..3`，`uber: 4..5`（或首轮固定 tier1/tier4，注释为占位）；**必须写 TODO/live 观测日志**；不要硬编码唯一档。
   - 从该档 GE 读 stats：`delay_between_spawns`、`repeat_count`、`number_of_projectiles_override`(20)、`move_delay`(2000)、`maven_projectiles_to_destroy`(6–10)、CD 75 s；不要手写 8/12/16/17/18 常量（除非做 fallback）。
   - 8 marker 环：以场地中心 `Stage(player)` 为圆心，8 个方向间隔 45° 放置 marker（对应反编译“8 marker 90° 相邻”的环形槽）；随机起点 `[4,7]`，之后每段随机非连续；每段经 `0.25 s + delay_between_spawns` 推进，`repeat_count` 次；每次生成 `20` 颗 `Metadata/Projectiles/CleansingFireWall` 沿该段方向/径向推进（`move_delay 2000 ms`；具体方向/几何依 live 与 `ExarchFireWallShot` 校准）。若 `20` 颗实现成本高，可先复用现有 projectile 系统并显式记 `not-established`。
   - `dwell` 值冲突：客户端代码把 `maven_projectiles_to_destroy` 当秒数（6–10 s）停留；文档标为冲突，先在实现中区分 `ExarchMeteorDwellSeconds`（来自该值）与 `mavenDestroyCount`（同值），或只走 `repeat_count` 与 `delay_between_spawns` 时间轴，别把冲突伪装成已解。建议实现以可观测时间轴为准：每段间隔 `delay_between_spawns`（数据较稳），不额外插 6–10 s 停留，除非 live 显示阶段持续 6–10 s 间隔。
   - **贤主（The Maven）缺口**：每条线开始时（或生成瞬间）由贤主摧毁 `maven_projectiles_to_destroy` 颗（6–10），在线上随机位置留缺口；播 `CleansingBossMavenZap`（`MiscBeams` 505 / `MiscAnimated` 6414）光束视觉。`V3` 说紫光打碎处=天然缺口；`V4` 观察到紫白光束反复。**实现边界**：不生成贤主 Boss 实体/血条/掉落，只做光束 VFX（起点用场外/上方占位常量，标 LOW）+ 缺口逻辑；详见开头“术语澄清”。
   - 命中：每颗 `CleansingFireWall` 投射物按 `Attack(12177/…档)` 结算：`always ignite`、不可格挡/闪避/抑制（从对应 GE stats 读）、伤害 7122–10683（按档/等级插值由 Attack 管线给）、倍率 4.0；每次命中实例独立判定（3.18.1c）。
   - `apply_gauntlet_ruin_on_hit`：**未解析**；在 `Attack` 或命中去重处留 TODO 开关（默认不施加未知 debuff），日志提示。
3. 阶段本身：`Shield(true)` 保持（3.17.1 免疫 + Wiki）；`Teleport` 至场地中心保持；阶段期间允许玩家在场地走位，结束后 `Shield(false)`、`EndIntermission`。
4. 星际阶段不要播 8250 起手；Boss 采用 `on_act_teleport_idle` 视觉（已有 `TeleportArt` 相关常量可复用/核对）。
5. 失败/清理：`OnIntermissionAborted`/`OnCleanup` 清理所有 meteor 投射物/球、恢复盾与状态。
6. 格挡/召唤物：若现有物理系统支持“投射物碰撞单位/图腾/冰墙”则让陨石投射物与 minion/totem/frost wall 正常碰撞并在被摧毁时 AOE 爆炸（Wiki Strategy）；如暂不支持，至少在文档/测试中标 TODO，不要假装已实现。

**验收**
- 阶段开始 Boss 进入免疫并获得盾；阶段结束盾消失并继续下一阶段。
- 日志显示所选档位、`repeat_count`、每段间隔、每段生成 20；总时间轴与数据一致（或明确记录的近似）。
- 每颗陨石命中可触发点燃（必定）；带格挡/闪避/法术抑制的角色仍被命中。
- 贤主光束出现（`CleansingBossMavenZap`）且每条线被移除的颗数 = 该档 `maven_projectiles_to_destroy`（6–10）——或至少 `mavenDestroyCount` 统计日志一致；场上不出现可交互的贤主 Boss 实体/额外血条/掉落。
- 注意：`MavenDialog` 台词（12885–12939）与 `NPCTextAudio` 可用于播报/演出，但是否播放不影响机制；若接入，必须引用**贤主**的台词而非焚界者（两者是不同实体）。
- 性能：18×20=360 颗/次上限，需求评估 tick 与网络实体开销。
- 已知未决：档位选择、20 与 marker/8 关系、dwell(6–10s) 冲突、gauntlet ruin。

---

### 2.7 熔火牛头魔（Molten Minotaur / `SSMUberExarchMinotaur` 3628）— P1

**证据**
- GE 3628 `SSMUberExarchMinotaur`：CastTime **1000 ms**，CD 0（组 36）；stat：`number_of_monsters_to_summon [1]`、`alternate_minion [610]`、`summoned_monsters_are_minions [1]`、`minion_dies_when_parent_dies [1]`、`minion_dies_when_parent_deleted [1]`、`monster_no_drops_or_experience [1]`。
- 召唤链：`ActiveSkills` 500 `summon_specific_monsters_on_target` → ActionTypes 292 `SummonSpecificMonsters`（50489）→ `SummonedSpecificMonsters` 593 → `MonsterVarieties` **9550 `CleansingFodder2Uber`**。
- 动画 profile 2114：`Idle idle_01 1666`、`Run run_01 1500`（footstep@0/743）、`Melee attack_01 1666`、`ChangeToStance2 rage_01 2333`（**slam@1.701 / 1.767 s**，间隔 66 ms）、`TakeHit flinch_01 500`、`Death death_01 1666`（remove_collidability@0.150）。
- 面板（84 级公开）：Minion Life **7,938,297** / ES 21,979 / Damage **2,394**。
- Wiki：`Summons a Molten Minotaur minion at the start of each Rolling Meteor phase that persists throughout the fight until it is killed.`；版本史 3.18.1 `Reduced the damage of Molten Minotaur's enraged slam attack by 25%.`
- V3：`第四招是85级专属的熔火牛头魔 / 普通版没有它 / 85级躲石也不消失 / 全程追着你 / 重锤砸地 / 伤害够高就在转阶段前优先秒掉它 / 秒不掉就先引去角落 骗出重锤硬直 立刻折返去空场躲球`；V2 同向“不要让他拍第三下”。
- 未建立：伤害类型、AI 招式冷却/距离、是否受玩家嘲讽目标影响；这些需现有 Monsters AI 或 live 观测。

**现状（代码）**
- `ExarchEffects` 未含 3628；`SearingExarchFight` 无召唤逻辑；`Intermission` 无牛头魔生成/清理；当前整场无此单位。
- 客户端 profile 2114 的动画已读回（B §12）。

**修复方案**
1. `AtlasBosses.ExarchEffects` 增加 3628；新常量 `ExarchMinotaurSummonEffect = 3628`、`ExarchMinotaurUberVariety = 9550`。
2. 仅在 Uber 判定（§0）为真且进入**每个** Rolling Meteor 阶段时召唤 **1** 只：
   - 走现有 `SummonSpecificMonsters` 通用路径或直接 `SpawnMonster`（按项目现有 Atlas boss summon API；保持 `summoned_monsters_are_minions`、`minion_dies_when_parent_dies/deleted`、无掉落/经验）。
   - 召唤位置：上次 V2 口述“跟玩家当时位置有关（附近）”；V3 图示牛头魔贴身追；不能定死；选当前最近玩家附近或 Boss 旁，标 placeholder。
   - 持续整场：不随阶段结束 despawn；仅在死亡、Boss 死亡/arena cleanup 时移除；重复阶段再次召唤会累计多只（V2 说可同时两只）→ 列表管理。
   - Cast 使用 3628（1000 ms）或直接先播召唤动作；注意 3628 CD 0，可每次阶段触发。
3. 行为/AI：
   - 若通用怪物 AI 不支持 profile 2114，则做小型 controller：追击最近玩家（Run 1500 ms / 速度按 Variety 默认），近战 `attack_01`（1666 ms），狂暴 `rage_01` 2333 ms，在 1.701 s 与 1.767 s 两次 slam 生效；随后 0.566 s 收招（1.767→2.333），可被别人利用。
   - 伤害：用 9550 variety 的 Attack/技能行（若表内有）或 minion 面板 2394 作为占位；狂暴砸击按 3.18.1 减伤 25%（若行未内置则乘 0.75）；类型未知→低置信注释，先依 Variety/客户端数据取。
   - 目标：最近玩家；被击杀后不计掉落/经验。
4. 生命/ES 走 MonsterCatalog 生成，不手填面板（84 级公开值仅用来核对）。
5. 清理：`OnCleanup`、`OnIntermissionAborted`（不删，阶段本身持续；仅 arena 结束删）与 Boss 死亡时移除。

**验收**
- 非 Uber（84 级/普通入口）：整个战斗不出现牛头魔。
- Uber 第一次陨石阶段开始召 1 只；场上存活至被击杀；跑过阶段结束仍在；Boss 死亡消失；重新进本清场。
- `rage_01` 两次 slam 时间差 66 ms（1.701 / 1.767），并留有 0.57 s 收招；伤害比普通 state 低/符合数据。
- 无掉落、无经验；不抢走 Boss 血条/不生成额外 bar。
- 已知未决：AI 冷却/索敌、数值类型与减伤是否重复应用。

---

### 2.8 灼热符文（Searing Rune）— P0（机制修正）/未决（数值）

**证据**
- `W`：Skills 明列：`Searing Rune - Tiled rune patterns move across the arena causing players standing on them to receive two debuffs:`
  - `Cauterised Flesh: You have -5% maximum Fire Resistance and your Travel Skills have 50% reduced Cooldown Recovery Speed. Persists for 10 seconds after moving off.`
  - `Searing Rune: Deals Fire Damage over time and prevents recovery of Life or Energy Shield. Applies while standing on the rune.`
- BuffDefinitions（`CDB`，`A §9.3`）：
  - 2056 `cleansing_fire_snake_debuff` / `SearingRune`：`"You are taking Fire Damage and cannot recover Life or Energy Shield."`；Stats 2022 `base_fire_damage_taken_per_minute`、1936 `cannot_recover_life`、7958 `no_energy_shield_recovery`；`GrantedStats [2022,1936,7958]`。
  - 2063 `cleansing_fire_snake_secondary_debuff` / `CauterisedFlesh`：`"You have lower maximum Fire Resistance and your Travel Skills have less Cooldown Recovery Speed"`；Stats 944 `base_maximum_fire_damage_resistance_%`、16248 `travel_skill_cooldown_speed_+%_final_from_fire_rune`；`GrantedStats [944,16248]`；由 Uber 灯 `GeometryAttack 926` 引用（`BuffValues [-50,-50]`）。
- 资源：`CleansingFire/ao/snake_rune.ao`、`epk/snake_debuff_player.epk`（`.pet` 在腿骨/头骨，`SnakeDebuff.loop.ogg`）；`snake_rune.ao` 有 `idle_on`/`on`/`off` 与 `LoopRune` 声音（B §7.5/§7.6）。
- 归属与触发：**16 GE 无对应技能**；成就 376 `…WithSearingRune`；16 个 GE 均被引用（无孤儿）→ 无法通过 `GrantedEffects` 绑定；Wiki 明确列为 Boss 技能；T17 地图同名 hazard 是另一个系统（Wiki D §9）。
- V2（2023 视频口述）：`符文像贪吃蛇，前面出一格后面收一格，1秒4格，6格长；85 变16格一条、最多80块；重叠时占用变小`；`踩上去禁疗禁回盾，离开立刻移除（Searing Rune）；Cauterised Flesh 残留 10 秒 −5% 最大火抗、位移技能 CD 翻倍`。
- V3（2026-11）：`满地亮起的圆形火符文`；`站在发光符文上 生命药剂彻底失效`；`哪怕蹭一下也会挂十秒烧灼之躯`；`降低火焰抗性上限`；`位移冷却变慢整整一半`；示意图 5 个圆形砖呈十字 + 1 块空砖（示意，不可当数量）。
- **未建立**：DoT 每秒伤害、施放 cadence、tile 几何/移动速度（各版本口述不同：6→16 格是旧版口径，当前未知）、是否与 Boss 阶段绑定。

**现状（代码）**
- `EldritchBossFights.cs:1153–1164`：`nextRunes = now + 12`，`runes.Count < 8` → 每次在目标玩家周围半径 12 的随机角度放 **3 个** `SnakeRuneArt` 点，持续 **14 s**。
- `InsideRune`：`Distance(at, rune.Where) <= 6`（半径 6 圆）。
- `UpdateRune`（L1185–1210，**同时被 `MapSearingRunes.cs` 的 `SearingRunes` 伏击复用**）：
  - `inside && !state.OnSearingRune` → 设 Buff **2056**（离开清除）；`state.SearingRuneUntil = now + 8`；`inside` 且 `entered || runeTickDue` → 设 Buff **2063** 时长 **8**（`U68: Buff.Seconds(8)`）。
  - 离开且超过 `SearingRuneUntil` 才清 2063 → **8 秒而非 10 秒**；
  - **未显式传 BuffValues [-50,-50]**：检查 `BuffRows.LoadGameData` 得 2063 `IsRecovery = 0`，wire 不携带 Values；实际属性数值在 `AtlasBosses.PlayerStats` 中按 `SearingRuneUntil` 写死 −5% / −50，已生效（不必改 packet）——但值/时长需实机核对；
  - `Ticks` 中每 0.5 s 对 inside 玩家造成 DoT：`Attack(player, 12177).Damage.MaxTotal × 0.43` 的 Fire DoT（占位值，L1061–1066）。
  - `nextRunes` 无条件 12 s 周期，不区分是否在正确阶段/施法动作。
- `MapSearingRunes.cs:8–57`（`Stat.MapExarchTraps` → `UberMapExarchDaemon` 10308 伏击）：复用 `UpdateRune` 与 `ExarchFireWallEffect × 0.43` DoT、半径 6、14 s；`Leave/Retire` 清除 2056/2063 并刷新属性。
- 现状与证据差距：10 s 时长错（8 s）；访问 stat 取值待验；"生命药剂彻底失效"应来自 2056 `cannot_recover_life`（需验证生命药剂/偷取/命中回复是否全部被拦，还是仅 flasks）；符文应“成片/十字/蛇形移动”现为 3 个圆形；DoT 数值未建立（占位）。

**修复方案**
1. **P0 数值修正**：
   - 常量 `ExarchCauterisedSeconds = 10`；`UpdateRune` 中 `now + 8` → `now + 10`，`Buff.Seconds(8)` → `Buff.Seconds(10)`。只要触碰一次（`inside` 首次）就应在最后离开后保留满 10 s（当前以最后一次 inside tick 为起点即符合）。
   - Buff 2063：实际数值走 `AtlasBosses.PlayerStats`（`SearingRuneUntil > now` → 最大火抗 −5、位移冷却 −50），Buff 行只负责图标；**不要**依赖 `BuffValues` packet（2063 `IsRecovery=0`，wire 不携带）。需核对的只是 `SearingRuneUntil` 的 10 s 时长与清除/刷新时序。
   - Buff 2056 仅 inside 时施加；离开立即清除（符合 "Applies while standing"）；确认 `cannot_recover_life` 让生命药剂不可用；能量护盾不可回复。
   - 共用 `UpdateRune` 的 `MapSearingRunes` 同步得到 10 s 修正。
2. **P1 生存/清理**：`OnCleanup/Leave/Retire` 清 2056/2063、重置 `OnSearingRune=false`、`SearingRuneUntil=0`（现有已做，核对新字段）。
3. **P1 几何/移动**（近似 → 待校准）：
   - 保留现有 `InsideRune` 半径 6 作为占位并明确注释 LOW；数据无 tile 半径；
   - 视频/ Wiki 说“tiled patterns move across arena”，V2 说蛇形移动 6→16 格；但当前没有客户端 tile 数据。二选一实现：
     - 方案 A（保守）：保留周期生成 3 圈（12 s/14 s）近似，只修 P0；在文档标明几何 LOW；
     - 方案 B（可玩性）：实现蛇形 tile 链（长度/速度作为配置常量：`ExarchRuneSegments`、`ExarchRuneSpeedCellsPerSec`），仍标低置信，按 V2 旧值 6 格/4 cells/s 仅作初始猜测（不得当已验证）。
   - 推荐先 A，待更多 live 录屏量出当前版本的形状/数量后再做 B。
4. **DoT 数值**：保留 `×0.43` 占位但抽成单一常量 `ExarchRuneDpsScaleOfFireWall = 0.43`，注释 LOW/未建立；不在没有依据下改成看似精确的数。
5. **归属/触发**：没有 GE 前不发 `GrantedEffect` 事件；`nextRunes` 周期 12 s 保持为不可验证配置。Wiki 将其列为 Boss 技能但客户端 GE 无绑定——在代码注释/文档中保留此冲突，不宣称已从客户端闭合。

**验收**
- 踩符文瞬间出现 2056（火 DoT / 不能回血/回盾），离开立刻消失。
- 踩一次后离开：2063 仍保留 10.0 s（±0.1），期间面板显示最大火抗 −5%、位移技能冷却回复 −50%（若引擎面板不显示则用位移技能 CD 实测 2 倍）；之后自动消失。
- 生命药剂在符文上无法使用（2056 生效）；DoT 每 0.5 s 一跳（按现有 tick）。
- `UberMapExarchDaemon` 的 `MapSearingRunes` 同步验证 10 s/减益无回归。
- 已知未决：tile 数量/形状/速度/半径、DoT 数值、触发周期、生命药剂是否完全禁用还是仅回复。

---

### 2.9 传送（Teleport / ChargeStart–Charge–ChargeEnd）

**证据**
- 三个 clip：`teleport_start_01` 2000 ms、`contact@0.917 s`；`teleport_01` 1866 ms、无事件；`teleport_end_01` 666 ms、`contact@0 ms`。挂 `on_act_teleport_idle.ao`（B §7）。
- 无 GE、无伤害 stat、无 debuff。
- 客户端把它用在 `CleansingFireWall` 起手（`root_jntBnd` scale 2 上挂 `on_act_teleport_idle.ao`）以及通用位移。

**现状（代码）**
- `SearingExarchFight` 在 `Intermission` 进入时 `await Teleport(player, Stage(player), now)`（L1268）；`DashSlash` 也用 `Teleport`（必须删，见 §2.2）。

**修复方案**
- 保留用于陨石阶段“传回场地中心”的表现；如有服务器 `Teleport` 帮助函数可沿用；此技能不产生伤害/异常。
- 严格区分：`Teleport` 不是 Dash Slash，禁止在冲刺斩里调用。

**验收**
- 陨石阶段开始 Boss 位于中心；无额外伤害；无位置异常（尤其重进/断线后）。
- 冲刺斩不再调用 Teleport（见 §2.2 验收）。

---

## 3. 被动、数值与阶段框架

### 3.1 身份与被动（高置信，勿破坏）
- `CleansingBoss`（`MonsterVarieties 9588`）/ `CleansingBossGauntlet`（9589）同构。16 GE 全被引用，无孤儿；5 个技能 CastTime == clip 长度（4000/6000/1333/2500/2000）。
- 防御/状态（`CDB`）：动作速度下限 50%（`Mod 4686`）；眩晕结束后 4 s 免晕（`23585`）、眩晕中不可再晕；免疫击退；无尸体；`DamageSpread = 0`；抗性 火冰电 50%、混 30%；`MovementSpeed 37`、`AttackSpeed 1500 ms`、`ObjectSize 4`、攻击距离 4–20。
- 公开 84 级面板：生命 42,002,733 / ES 116,295 / 护甲 99,834 / 闪避 12,180 / 伤害 2,823 / 法术 4,213 / 命中 1,076 / 攻击时间 1.005 s / 经验 145,750 / 异常阈值等（R §2）。**没有 85 级完整表**；不要把 84 级生命当 Uber 血量。
- 场地/入口：`WorldAreas 1300 MapWorldsPrimordialBoss3`（Absence of Patience and Wisdom）；普通 84，Uber 同场 85；Boss 列表仅 9588、小怪池空；4×4 单块地形（无圆形舞台；V3 的俯视圆是示意）。
- 入口：`MapDeviceRecipes 60` 4× `Blazing Fragment`（ItemRow 4185）——3.28.0 起从 5 改 4（`W` `Blazing_Fragment` 版本史 + `CDB` 一致）。Uber 场 Mod `8721` → stat 16366 怪物受到 −70% 伤害；常规场 Mod 7490 无经验/死亡不掉经验（`W` 3.26 也记载无经验增减）。
- 注意：`ExarchEffects` 需补齐 16 个（当前漏 3628、12178–12181）；修改 `AtlasBosses.cs:540–542`。

### 3.2 阶段门限（低-中置信，必须显式配置）
- **客户端数据**：`MonsterVarieties` 无 `MonsterSegmentsKey`、无多段表字段；`.ais` 不存在；AI 全在服务端。→ 任何 HP 百分比门限都是外部推断。
- **社区**：maxroll：>75% 基础套件；<75% 增加 Lantern Explosion；<50% 增加 Rolling Meteor Wall（`D` §3）；poecurrency 称千日之火约 20% 触发（与 maxroll 51% 冲突）。
- **旧视频**：V1（2022）称 3 转阶段 2/3、1/3、临死（3.17 时代）；V2（2023）称 84 级 50% 解锁滚雷、85 级 20% 解锁滚雷；另一处说 84 在 50% 解锁；`V2` 口述 "75 秒出一次球"；版本差异明确，不可直接搬。
- **当前实现**：`Monsters.cs:1498–1499` 对 atlas boss 调 `AtlasBosses.Phases`；`AtlasBosses.cs:484–495` 焚界者落入默认 `new([75, 50, 25])` → **3 次 `Intermission`（每次都跑陨石阶段）**；且 75/25 触发陨石没有依据；75 应只是“解锁灯入循环”，50 才应触发陨石阶段（社区口径）。
- **建议基线（标 中/低置信，配置化）**：
  - `AtlasBosses.Phases` 增加 `IsSearingExarch(variety)` 分支，返回**单一 50% 门** `new([50])`（用于陨石阶段 Intermission）。
  - 在 `SearingExarchFight` 中用 `Act/Ticks` 跟踪 `boss.Life / MaxLife ≤ 0.75` → `lanternUnlocked = true`（75 不起无敌/传送，只把灯加入常规循环）。
  - 不实现 25% 门（无来源）。保留 switch/常量 `ExarchPhaseThresholds` 便于 live 推翻后恢复 `[75,50,25]` 或 `[50]`。
  - 若实机（live）证明多阶段/不同门限，再按日志修正；文档注明此处是整个修复中**置信度最低的逻辑决策**。
- 另外：`Intermission` 里的 `Announce("CLEANSING FIRE! ...")` 可保留/改中文不影响逻辑；`Shield(true)` 版本 3.17.1 免疫已确认。

### 3.3 AI 调度与冷却（现状 vs 数据）
- 现状的 `next*` 全为自设：`nextIncinerate=10`（召墙）、`nextAnnihilation=15`（灯）、`nextDashSlash=13`、`nextRunes=12`。数据 GrantedEffectsPerLevel 冷却：Melee —；弹幕 10 s（组 2）；灯 22 s（组 3）；冲撞 3 s（组 36）；召墙 15 s（组 36）；推墙 1 s（组 36）；陨石 75 s（组 2–6）；牛头 0（组 36）。
- 修复时把冷却改成数据驱动（至少把 15/22/3/10 对齐）；但“组冷却”的实战含义（同组技能是否共享 CD、是否被 AI 优先级覆盖）未建立——先按每技能独立 CD 并对齐数值，保留配置开关；AI 轮转优先级与目标选择证据不足，维持现有“近战→召墙→灯→符文→冲撞→追逐”结构，只替换数值与阶段解锁条件（灯需 75% 解锁、陨石阶段居中）。
- 注意 `Act` 中 `now >= nextIncinerate && distance <= 50` 等距离阈值是自定，无数据支持；可保留为可调配参并注释。
- 性能：修复后 Uber 最多 126 发/弹幕 + 18×20=360 陨石投射物 + 常驻牛头；需分批/限流，避免每 tick 创建大量实体。

---

## 4. 修改文件清单

| 文件 | 变更 |
|---|---|
| `Modules/Core/Game/Monster/AtlasBosses.cs` | 常量补全（3628、12178–12181）；`ExarchEffects` 16 项；调整/停用 `ExarchFireWallShot` 误导定义；新增弹幕追_shot、minotaur 及注释；`Phases` 增加 `IsSearingExarch → new([50])`；集中 `IsUberExarchFight` 帮助函数。 |
| `Modules/Core/Game/Monster/EldritchBossFights.cs` | `SearingExarchFight` 重构：弹幕状态机（42 contacts + 4563 投射物/爆炸）、灯半径参数化 + Uber 10 s 火地/Buff 2063、火焰墙列表与时序、陨石档位 + 8 marker + 贤主光束开洞（不生成贤主实体）、牛头魔召唤/清理、符文 10 s/stat 值、Dash 非瞬移 0.506、近战窗口 P2、阶段解锁/门限。 |
| `Modules/Core/Game/Monster/Monsters.cs`（如需） | 若阶段解锁 75% 不入 `LifePhases`，不改；只依赖 `AtlasBosses.Phases` 分支。 |
| `Modules/Core/Game/World/MapSearingRunes.cs` | 共享 `UpdateRune` 自动获得 10 s 修正；确认 `Leave/Retire` 清 2063；如符文几何升级同步。 |
| 资源/配置（无需改 `data/`） | 仅用已证 `.ao`；新增常量均为代码内配置；不要提交游戏文件/测试文件。 |

---

## 5. 明确不做（证据不足/禁止臆造）

1. **不**给普通灯 7396 加 Cauterised Flesh/10 s 火地（只有 7397 行有 `duration 10000` 与 Buff 2063）。
2. **不**把 Searing Rune 说成 16 GE 之一；不要在 `GrantedEffects` 伪造绑定。
3. **不**给 Searing Rune 写死精确 DoT/半径/移动参数；0.43 只是占位，改参数前必须标注低置信。
4. **不**把陨石档位 1–5 的“选择条件”写死为已证；`maven_projectiles_to_destroy` 的“秒 vs 数量”冲突保持未调和。
5. **不**用美术单位直接当格写普攻/冲刺几何；没有换算前用占位常量。
6. **不**把 84 级公开面板当 Uber（85）数值；Uber 伤害按 85 行 stat + 区域 mod。
7. **不**把 `CleansingFireWall` 当火焰墙；不把 V1 的 `Cleansing=冲刺` 当映射。
8. **不**给 `apply_gauntlet_ruin_on_hit` 编造 Buff/效果；只留 TODO/日志。
9. **不**把 V1/V2 旧版本门限（2/3、1/3、临死；84 50/85 20）直接实现到 3.29。
10. **不**宣称已实现“陨石被召唤物阻挡爆炸”，除非现有实体碰撞系统实测支持（Wiki 有此规则，但服务器实体/碰撞覆盖不足）。

---

## 6. 验证计划（实现后按序执行）

1. **编译与现有套件**：build；Data/Core/Gateway 三套件保持通过（不提交 tests；`tests/` 维护者专用）。
2. **Unit/局部**（临时本地）：时间轴常量、Buff 时长 10 s、`IsUber` 判定、Projectile count 1↔3、命中/免疫标志。
3. **实机（PCL2 / live）**：
   - 进入普通 84 与 Uber 85 各 1 次；打开日志抓 `SearingExarch` 前缀。
   - 技能逐一验证表（见各节验收）：重点计时与 Buff/减益面板；Uber 火地/牛头魔/陨石缺口/三发弹幕。
   - 死亡重进、断线重连、`IntermissionAborted` 后无残留盾/火球/火墙/牛头魔。
4. **性能**：陨石峰值与弹幕 126 发时的帧时间/网络包量；实体回收（`OnCleanup`）。
5. **回归**：`MapSearingRunes`（UberMapExarchDaemon 伏击）与 `MapAmbushes` 不回归；其他 Atlas Boss 的 `Phases` 默认行为不变（仅 Exarch 分支）。
6. **Live 观测清单**（结束后回填本文件/`REPORT` 状态）：
   - 阶段门限实际触发 HP（确认 50% 还是其它）；
   - 陨石档位实际被哪一档使用（日志）；
   - 灯命中半径（与指示圈像素比）；
   - 火焰墙起点/宽度/寿命/移速；
   - 冲刺命中半径与路径；
   - 符文移动几何与 DoT 数值；
   - 牛头魔 AI/伤害类型/面板数值。

---

## 7. 证据索引（速查）

- `R` §0 方法/证据档、§2 面板、§4 技能表、§5 流程、§6 小怪、§8 Uber、§9 冲突/缺口
- `A` §4 GE/冷却/数值、§7 几何、§8 Mods、§9 规则/成就/Buff
- `B` §2 `.act`、§6 `melee_data`、§7 `SoundEvents/on_act_*`、§12 小怪、§11 slot→skill
- `C` §20 13 clips 总表、§21 三条时间线、§24 `attack_01` 无 contact、§30 16 GE↔clip、§31 投射物、§33 小怪
- `E` §4.1 `CleansingFireWall` 反编译（8 marker、90°、0.25 s、0x3d5e/0x3d5f）
- `D` Wiki 旧取（含阶段/冲突）— 已被 `W`（2026-12-22 抓取原文）补齐 Skills/Strategy/Uber/版本史；本项目新增 `F-video-frames.md`、`EXARCH_REPAIR.md`（本文件）
- `W`：`The_Searing_Exarch`、`Absence_of_Patience_and_Wisdom`、`Blazing_Fragment`、`The_Searing_Exarch_(quest)`、`Incandescent_Invitation`、版本页（3.17.1/3.18.1c/3.20.1c/3.21.1）
- `V1` 2022 攻略（仅视觉；命名误标）、`V2` 2023 长片（旧口述）、`V3` 2026-11 拆解（机制图/文案）、`V4` 2026-09 召唤师（陨石+骷髅+紫光）
- 代码：`EldritchBossFights.cs:972–1352`、`AtlasBosses.cs`（常量 140–149/331–332/390–391、Phases 484–495、ExarchEffects 540–542、Attack ~810–930）、`Monsters.cs:1498–1499`、`MapSearingRunes.cs`、`MapAmbushes.cs:21,43`

---

## 8. 实施进度

### 2026-12-22 · P0-1 焚灯爆炸（Incineration!）首轮

- `AtlasBosses.cs`：`ExarchEffects` 补齐 16 个 GE（新增 `ExarchMinotaurSummonEffect=3628` 与 `ExarchFireWall2Effect..5Effect=12178..12181`）。
- `EldritchBossFights.cs`：
  - 集中灯常量：`ExarchLanternHitRadius=13`、`ExarchLanternCentreRadius=Hit/3`、`ExarchLanternContactSeconds=5.112`、`ExarchLanternCooldownSeconds=22`、`ExarchLanternUberFireGroundSeconds=10`、`ExarchLanternCauterisedSeconds=10`、`ExarchLanternUberFireGroundRadius=Hit`、`ExarchLanternUberFireGroundDpsScale=0.10`（后三个几何/伤害值为 LOW 占位，待 live 标定）。
  - 新增 `IsUberExarchFight(player)`（`Area.Level >= 85` 或 `ItemRow 4185`），7396/7397 选择与灯逻辑共用；灯冷却 15 → **22 s**。
  - Uber 7397 命中后：`ApplyLanternCauterised` 设置 `SearingRuneUntil = now + 10` 并施加 Buff 2063（服务器属性由 `AtlasBosses.PlayerStats` 注入 −5% 最大火抗 / 位移冷却回复 −50%，Buff 行作图标）；同时生成 10 s 火地（每 0.5 s tick，DPS = 爆炸攻击 `MaxTotal × 0.10` 占位，记录 `[gateway] [SearingExarch] … Uber Incineration fire ground …` 日志）。
  - 普通 7396：不施加 2063、不生成火地；`OnCleanup` / `OnIntermissionAborted` 清理 `lantern` 与全部火地 exposure。
  - 火地仅在预测 DPS `MaxTotal * 0.10 > 0` 时生成；离开火地范围移除该玩家的 exposure；死亡/离开/宽限期跳过。
- 验证：`dotnet build GameServer.slnx` 成功（0 警告 0 错误）；**未实机验证**（尚待 live：5.112 s、圆心 ×4、CI 22 s、Uber 10 s 火地+减益、普通无减益）。

### 2026-12-22 · P0-1 焚灯爆炸 第二轮（伤害数值 / 时序 / 半径）

- **伤害管线**（`AtlasBosses.Attack`）：Exarch 原本走 `HitDamage(effect, rank)`，FloatStats `[1476,1477]=[0.8,1.2]` 被当 permyriad 用，得到 14–31 的假伤害；新增 Exarch 分支走 `InterpolatedSpellDamage(catalog, effect, level)`（`GolemData.TrySkill` 按 `BaseEffectiveness 5.6`、`IncrementalEffectiveness 0.0625` 缩放并计算 1476/1477 的等级插值）。85 级：暴击面 MaxTotal **37,354**，圆心 ×4（stat 3027 `+300` 已确认命中）**149,416**；边缘 24,903–37,354（84 级 23,191–34,786，与公开资料一致）。
- **时序**：引爆时刻从“发动作前的 `now + 5.112`”改为以 `SwingWith(..., actionStarted:)` 的动作开始时间 `startedAt + 5.112 s` 为锚（客户端日志 `Incineration action started ... explosion at ...`）。2026-12-22 19:37:49 live：动作 19:37:43.963 → 命中 19:37:49.079（差 5.116 s），且随后 19:37:50 客户端暂停（角色被 149,416 打死）；时序已对齐。
- **半径**：`ExarchLanternHitRadius 13 → 83`（`GeometryAttack` 916/926 `__col6=83`），`ExarchLanternCentreRadius` 改为 `83/3`（引擎内三分之一约定，撤回上一轮按 V3 示意的 ×2/3）。之前 13 只命中贴脸目标，19:33 两次测试玩家距爆心数十格全部漏判，表现为“彻底没伤害”。新增 `Incineration blast at (...) r=83 centreR=27.7 watchers=N` 日志 + 原有 `Incineration hit ... dist=... centre=... damage=...`。
- **火地半径**：`ExarchLanternUberFireGroundRadius = 83`（沿用爆炸圈；DPS `MaxTotal × 0.10` 仍为 LOW 占位）。
- 验证：`dotnet build Modules/Core/Game/Game.csproj` 成功，Gateway 19:43:03 热重载 Game 模块成功。**待 live 复测**：83 格内命中（边缘/圆心伤害）、83 格外不命中、10 s 火地每 0.5 s tick 伤害与 10 s Buff 2063。

> **测试优先级（用户 2026-12-22 确认）**：**以 85 级 Uber 为完整形态优先测试；84 级只是 85 的删减版**，只做回归冒烟（不单独调 84 数值）。技能实现按“85 完整行为 + 用 Uber 开关/85 技能行剥离出 84 子集”设计：85 使用 7397、弹幕 3 发/contact、陨石 16~18 线、火墙 ×2–3、牛头魔 + 区域 Mod 8721；84 使用 7396、弹幕 1 发、无牛头魔、无 Buff 2063/10s 火地。灯的逻辑已按此分支，后续技能保持同一原则。

### 2026-12-22 · 火墙 / 毁灭弹幕 / 滚雷陨石（本 PR 已实现部分）

- **共通基础设施**：
  - `AtlasBossFight.Effect` 新增 `animationId`（写 `AnimatedFlags=8, AnimationId`，启动 `.ao` 的指定 clip）与 `height`（Positioned `Flags0=0x04` + `AnimationWord/AnimationValue` 固定世界 z）。
  - `AtlasBossFight.RemoveEffect` 改走 `SendWorldDestroy`（`0x01a8 DestroyObject` + `0x02bd RemoveObject`）：bare `0x02bd` 对 awake 的 `PermanentServerEffect` 会被客户端推迟，循环 `.ao` 留在场上。
  - `MonsterSwingCore` / `SwingWith` 新增 `onActionStarted(startedAt, seconds, seq, action)` 回调，技能时序以真实动作开始时刻为锚。
  - `ExarchEffects` 补全为 16 个 GE（MonsterVarieties 9588 `GrantedEffectsKeys` 顺序），新增 `ExarchMeteorEffects`、`ExarchMinotaurSummonEffect=3628`、`ExarchFireWall2..5Effect=12178..12181`。
- **焚灯爆炸（§2.4）**：命中半径 83（GeometryAttack 916/926 `__col6`）、圆心 `83/3`、5.112 s contact、22 s 冷却、Uber 10 s 火地 + Buff 2063；伤害走 `InterpolatedSpellDamage`（`AtlasBosses.Attack` 的 Exarch 分支）。
- **火焰墙（§2.5）**：起手改为 12183 `NoContact`（12182 会在客户端留下无法清理的 `SleepableEffect` 节点，且 `0x01ab` 无法携带 variant 3/4 自定义字段）；0.5 s 停顿后 `0x1ba MoveTo` 3 s 推进，速度 24 格/s；37 段 `flame_wall.ao`（`AnimationId=1`）铺满 84 格宽、±3 格厚，起点 25 格；到点后 `SendWorldDestroy` 全部清掉；推进开始前 Boss 不移动。
- **毁灭弹幕（§2.3）**：8250 4 s 施法，1.5 s 起每 50 ms 一次共 42 contact；每个 contact 读 4563 的 `number_of_projectiles_override`/`projectile_spread_radius`（普通 1 发 / Uber 3 发），沿 0.833 s 飞行到 5.5 格爆破半径命中；落地爆炸美术按 5 格/0.2 s 去重、缩放 0.55、寿命 0.45 s。
- **滚雷陨石（§2.6）**：档位取 `CleansingFireWall 1–5`（12177–12181），普通 1–3 档 / Uber 3–5 档；每线 20 颗 `maven_orb*.ao`（`AnimationId=1` 为 idle 动画含红色日轮光环），仅正交四向、速度 30 格/s、间距 9 格、半径 5.5 格、横跨半场 ±95 格；玩家触碰即移除并爆炸；贤主替身 `TheCollector.ao` 悬停场心上空（z=-230、scale 0.85、`flying_idle_01`/`flying_spellcast_projectile_01`，平滑转向），按批随机选 60 格内的球以 `BeamEffectObject` Row 505 从 `R_palm_tips`/`L_palm_tips` 点对点击碎（0.14 s 光束、洞数取 `cleansing_fire_maven_projectiles_to_destroy`）。
- **竞技场刻痕与 Boss 隐身**：阶段开始创建真实 `CleansingFireArenaRune` 对象（`arena_glow.ao`，rotation π，height -125.625，`Awake`，先 `active=0` 再 0.25 s 后 `0x2bc` 置 `active=1`）；同时 `SetWorldHidden(true)` 藏起焚界者，阶段结束后 `boss.Walk.Teleport(场心)` + `SetWorldHidden(false)` 传送回来。

### 未修复 / 占位（本 PR 明确遗留）

- 阶段门限仍走默认 `[75, 50, 25]`（建议基线 `[50]` 未定）；无入场/阶段语音，灯阶段环境变暗未做。
- Searing Rune：仍 8 s（应 10 s 离开后）、DPS = 火墙 ×0.43 占位、半径 6 占位、无移动几何。
- Dash Slash（7372）：仍瞬移 + 0.65 s / r=9 占位；contact 0.506 s 与落点 0.833 s 未做。
- Uber 熔火牛头魔（3628 `SummonedSpecificMonsters 9550`）未接线。
- 普攻 `attack_01`/`attack_02` 两段窗口未做（仍单次 Swing 422）。
- 毁灭弹幕占位：爆破半径 5.5 格、散射按扇形近似、瞄准玩家当前位置，42 个 contact 坐标未做美术双轨映射。
- 陨石阶段占位：档位选择为随机策略、每线 20 颗与 “8 marker / 90°” 关系未闭合、单颗半径 5.5 / 速度 30 / 半场 95 / 间距 9 均为 LOW 标定值；`gauntlet_ruin_on_hit` 未解析；dwell 6–10 s 冲突未解；贤主仅为视觉替身（无实体/血条/掉落），高度 -230 与缩放 0.85 为标定值。
- 火焰墙占位：84 格长、±3 格厚、24 格/s、3 s 寿命、起点 25 格、0.5 s 停顿均为标定值；因 12182 客户端动作会留下无法清理的 `SleepableEffect`，起手动画改用 `push_flame_wall_01`（12183）；`ExarchFlameWallContactHits` 可切换 1.423 s 的墙体首段接触命中。
- 灯爆炸占位：10 s 火地 DPS = `MaxTotal × 0.10`；指示圈与命中圈比例未定。
- 未运行 `dotnet build GameServer.slnx` 与测试套件；仅验证 `Modules/Core/Game/Game.csproj` 编译与 live 客户端表现。
