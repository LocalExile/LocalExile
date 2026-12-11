# 灭界者（The Eater of Worlds / 蓝王）：完整机制、战斗流程、技能表与动作动画特效

Build **3.29.3c**（release，build 327984），客户端 `F:\LXClient\Game.patched.exe`，数据表 `data/client.db`（1,000 张表）、资源层 `F:\LocalExile-RE-Database\data\re.db`、反编译层 `data/decomp.db`（111,572 个函数）。网络侧与社区侧证据单独标注。

证据等级沿用项目四档：
`read-in-build`（客户端自己的表/文件里读到的行）、`read-in-disassembler`（反汇编/反编译体里读到的指令，带 VA）、
`inferred-from-caller`（只看到调用点）、`not-established`（证据不足，写明缺什么）。

---

## 0. 先订正命名：灭界者 = The Eater of Worlds，不是贤主

这一条必须先说，因为任务标题里的两个词互相印证了同一个结论，而**内部代号完全不同**：

| 中文 | English | 内部 metadata | 竞技场 | 竞技场内部 Id |
|---|---|---|---|---|
| **灭界者**（社区「蓝王」） | **The Eater of Worlds** | `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss` | Absence of Symmetry and Harmony | `MapWorldsPrimordialBoss4` |
| **焚界者**（社区「红王」） | The Searing Exarch | `.../CleansingMonsters/CleansingBoss` | Absence of Patience and Wisdom | `MapWorldsPrimordialBoss3` |
| **贤主**（台服「释界」） | The Maven | `Metadata/Monsters/MavenBoss/TheMaven`（模型族 `TheCollector`） | Absence of Mercy and Empathy | `MavenBoss` |

依据：

- poedb 的中文怪物页 `/cn/The_Eater_of_Worlds` 标题就是 **灭界者**（`灭界者 传奇 /9`、`灭界者 异界天赋树 /6`）；`/cn/The_Maven` 的标题是 **贤主**（`贤主 传奇 /13`，其邀请函是 `贤主之邀：恐惧` = Maven's Invitation: The Feared）。`read-in-build`（poedb 镜像，见 `notes/F-wiki-eater.md`）。
- 中文社区把红蓝两王分开叫：`红王/焚界者` 与 `蓝王/灭界者` 是成对出现的（同上笔记）。
- 客户端自己的数据把三者放在同一个族里，靠目录区分：`AtlasInvaders/ConsumeMonsters`（Eater）、`AtlasInvaders/CleansingMonsters`（Exarch）、`MavenBoss/`（Maven）。`read-in-build`。
- 灭界者的**全部特效资源都在 `.../AtlasofWorldsBosses/TheTangle/` 下**——他不是自己成神，他侍奉「缠结」（The Tangle）；而焚界者侍奉「净化之火」（Cleansing Fire），这一点在 `.ot` 的 `extends` 链和 `epk` 路径里是一手证据（§6）。

> 因此本报告正文写**灭界者（蓝王）**；贤主（The Maven）作为**对照附录**保留（§11），因为那套数据在这次调查里已经完整取到，而两者的战斗框架（ruleset、boss bar、`.ot` 状态机）恰好可以互证。

---

## 1. 他是什么，从哪里进

### 1.1 身份

| 项 | 值 | 来源 |
|---|---|---|
| 变体 Id | `Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss` | `MonsterVarieties`，`read-in-build` |
| 显示名 | `The Eater of Worlds` | 同上 |
| 对象类型 | `.../ConsumeBoss.ot` → `extends "Metadata/Monsters/AtlasInvaders/AtlasInvaderBossBase"` → `AtlasInvaderMonsterBase` → `Monsters/Monster` + `BossLight` + `BossLifeBar` | `.ot` 文件，`read-in-build` |
| 模型/动画 | `.../ConsumeBoss.ao`、`.../ConsumeBoss.act` | `MonsterVarieties.ACTFiles/AOFiles` |
| 体型 | `ObjectSize = 4`，标签 `large_model` | `MonsterVarieties` / `Tags` |
| 标签 | `eldritch, eldritch_pinnacle_boss, unique_map_boss, melee, cleaving_weapon, flesh_armour, is_unarmed, fast_movement, physical_affinity, red_blood, not_str, not_dex` | `TagsKeys` → `Tags`，`read-in-build` |
| 经验倍率 | ×2.00 | `ExperienceMultiplier` |

`AtlasInvaderBossBase.ot` 只加两件事（`read-in-build`，全文 524 字节）：

```
Life  { corpse_usable = false }          # 不留尸体
Stats { set_additional_life_scaling_index = 8 }
```

`set_additional_life_scaling_index = 8` 指向 `AdditionalLifeScaling` 的 `IntId 8` = **`PrimordialBossLifeScalingPerLevel`**——这是灭界者血量规模的真实来源（§4.1），也是他和贤主（用 `set_monster_uses_map_boss_difficulty_scaling = 1`）在数值路径上的分岔点。

`AtlasInvaderMonsterBase.ot` 再给两件事：

```
BaseEvents { set_is_primordial_influenced = true }
Stats      { map_related_item_drop_chance_+%_final_from_league = -70 }
```

即：整个「原始侵略者」族（灭界者 / 焚界者 / 黑星 / 无尽饥饿）都带 primordial 影响，且掉落在联盟表里被扣 70%。

### 1.2 四个「原始侵略者」竞技场（客户端里就写死在同一组）

| `WorldAreas.Id` | 名字 | 等级 | 里面的 Boss |
|---|---|---|---|
| `MapWorldsPrimordialBoss1` | Seething Chyme | 83 | The Infinite Hunger |
| `MapWorldsPrimordialBoss2` | Polaric Void | 83 | The Black Star |
| `MapWorldsPrimordialBoss3` | Absence of Patience and Wisdom | 84 | The Searing Exarch |
| **`MapWorldsPrimordialBoss4`** | **Absence of Symmetry and Harmony** | **84** | **The Eater of Worlds** |

全部 `IsMapArea = 1`，`Bosses_MonsterVarietiesKeys` 各自只有一个变体（灭界者那行是 `[9590]`）。`read-in-build`。

**关键结构事实**：这个竞技场里 `Monsters_MonsterVarietiesKeys` 是空表——**没有小怪池**。场上除 Boss 之外的一切（触手、潜行球、大触手）都由 Boss 自己的技能召唤出来，或者是以「object」形式生成的场景物。这解释了为什么他的战斗看起来是「纯技能搏斗」而不是「清怪 + Boss」。

---

## 2. 数值面板（可复算，不抄社区数）

### 2.1 血量：可复算的链路，和一个 3.93 倍的缺口

概率一句话：`read-in-build` 的表值可以复算，**但复算结果与公开数据差 3.93 倍，这一条本文标为未解决**（见 §4.0 与 §9#5），不做调和。

```
DefaultMonsterStats[DisplayLevel=84].MonsterLife = 16,265
MonsterVarieties.LifeMultiplier               = 1,400  (%)   -> ×14.00
PrimordialBossLifeScalingPerLevel[Level=84].MoreLife = 4,500 (%) -> ×46.00
------------------------------------------------------------------
客户端链路给出的单只实例 = 16,265 × 14.00 × 46.00 = 10,474,660
```

等级 83 作对照：`15,319 × 14.00 × 16.50（MoreLife 1550）= 3,538,690`。

**公开数据（poedb / poewiki）给的是单池 `41,121,557` 生命 + `227,710` 能量护盾**，且明确写着**没有多血条、没有回血、没有狂暴**（`notes/F-wiki-eater.md` §3、§5）。

两者比值 `41,121,557 ÷ 10,474,660 = 3.93`。这个 3.93 我**无法用客户端表解释**，列一下试过的路：

| 假设 | 结果 | 结论 |
|---|---|---|
| 4 条血条各 10.47M | 41.9M，差 1.9% | **不可采**：公开数据明确否认多血条（§3） |
| `PrimordialBossLifeScalingPerLevel` ×46 + `AtlasUberMonsterLifeScalingPerLevel` ×3.75（84 级） | 39.3M，差 4.5% | 接近，但 Uber 表只在 Uber 难度生效，而 41.12M 是常规难度 |
| 同上但取 **85 级**基准（若 `MonsterLife(85) ≈ 17,269`） | **41.7M，差 1.4%** | 目前**最接近**的组合；仍与「常规难度不该吃 Uber 表」矛盾，故只记为候选 |
| 改用 `MonsterMapBossDifficulty`（+2046%）而不是 primordial（F-skills 的路线） | 4.89M | 也自洽，但灭界者的对象类型**没有** `set_monster_uses_map_boss_difficulty_scaling`（那是贤主的），故不采 |
| 某个 LifeScaling 表单独解释 | 27 张表全查过，84 级没有一张能给出 ×180.6 | 否 |
| `EnergyShield` 侧反推 | `16,265 × 14 = 227,710` **恰好等于公开的 ES 值** | **这说明 poedb 的 ES = 生命基准 × LifeMultiplier，未乘 primordial**；而生命乘了 |

最可能的解释是**还有一层不在客户端表里的生命放大**（官方服务端自己叠的），而 `227,710` 这一项恰好把「未叠那一层」的值暴露了出来。要钉死它需要一次 wire 捕获（怪物的 `0x2bb` 创建包里的 max life 字段），本文没有做，因此：**`not-established`**。

> 附带一条同样重要的否定结论：`MonsterSegmentsKey` 是 NULL，客户端**没有**任何「把血切成段」的记录；`Stats` 表里也没有 `boss_bar_segments` 这类 stat。所以「四条命」在客户端侧**没有任何支撑**，只有公开数据里的「单池」说法——两者都指向同一个结论：这不是贤主那种多血条 Boss。

### 2.2 每击基础伤害

```
DefaultMonsterStats[84].Damage = 821.73
MonsterVarieties.DamageMultiplier = 300 (%)  -> ×3.00
每击基础 = 2,465.2
```

`MonsterTypes[3115 = AtlasInvadersConsumeBoss]`：`DamageSpread = 0`（**伤害没有随机浮动**，固定值）, `Accuracy = 100`, `Armour = 0`, `Evasion = 0`, `EnergyShield = 100`。

### 2.3 抗性与异常

`MonsterTypes.Resistances = 36` → `MonsterResistances[36 = MapBossSuper]`：

| 难度档 | 火 | 冰 | 电 | 混沌 |
|---|---|---|---|---|
| Normal | 15 | 15 | 15 | 7 |
| Cruel | 30 | 30 | 30 | 20 |
| **Merciless（异界）** | **50** | **50** | **50** | **30** |

`AilmentThreshold` = 294（`MonsterVarieties` 列，单位是「生命百分比」，与贤主同为 504 的同一列口径）。
`corpse_usable = false`：不留尸体，不能被尸体类技能利用。

---

## 3. 技能表：32 个 granted effect，一个不多

灭界者的 `MonsterVarieties.GrantedEffectsKeys` 正好 32 项；`Gauntlet` 变体再多 5 项。下表是**完整清单**，顺序即数据顺序。
（列：GE 行号 / ID / 施法时间 ms / 冷却 ms / 数据驱动倍率 `BaseEffectiveness` / 动作类）

| # | GE | Id | Cast | CD | BaseEff | ActionType |
|---|---|---|---|---|---|---|
| 1 | 420 | `MeleeAtAnimationSpeedUnique` | 1000 | 0 | 0 | Melee |
| 2 | 10554 | `DTTConsumeBossDash` | 1200 | **8000** | 1.0 | DashToTarget |
| 3 | 10555 | `DTTConsumeBossDashSlam` | 4000 | 0 | 1.0 | DashToTarget |
| 4 | **7381** | **`GSConsumeBossDisintegrateBeam`** | 2500 | **7000** | **6.0** | GeometrySpell |
| 5 | 8269 | `EASConsumeBossOmegaTentacles` | 4333 | **10000** | 1.0 | EmptyActionSpell |
| 6 | 10250 | `GTConsumeBossTentacleDonut` | 1000 | 0 | 1.0 | GeometryTrigger |
| 7 | 3608 | `SSMAtlasInvadersConsumeBossTentacles` | 1000 | 0 | 1.0 | SummonSpecificMonsters |
| 8 | 8257 | `EASConsumeBossBonked` | 2000 | 0 | 1.0 | EmptyActionSpell |
| 9 | 7383 | `GSConsumeBossDashSlam` | 1000 | 0 | **5.1** | GeometrySpell |
| 10 | **7392** | **`GSConsumeBossSlam`** | 4000 | **10000** | **5.55** | GeometrySpell |
| 11 | 12193 | `ConsumeBossDoomLaser` | 1000 | 0 | 1.15 | SingleGroundLaser |
| 12 | 3626 | `SSMAtlasInvadersConsumeBossMegaTentacles` | 1000 | 0 | 1.0 | SummonSpecificMonsters |
| 13–17 | 10259–10263 | `GTConsumeBossTentaclePattern1..5` | 1000 | 0 | 1.0 | GeometryTrigger |
| 18 | 11442 | `DoLiterallyNothing` | 1000 | 0 | 0 | DoNothing |
| 19 | 9887 | `SOConsumeBossBigTentacle` | 1000 | 0 | 1.0 | SpawnObject |
| 20 | 7400 | `GAConsumeBossTentacleSlam` | 1000 | 0 | 1.0 | GeometryAttack |
| 21 | 8271 | `EASConsumeBossSummonStalkerOrbs` | 1000 | **20000** | 1.0 | EmptyActionSpell |
| 22 | 9888 | `SOConsumeBossBigTentacle2` | 1000 | 0 | 1.0 | SpawnObject |
| 23 | **7402** | **`GSTangleUltimateNuke`** | 1000 | 0 | **10.0** | GeometrySpell |
| 24 | 7403 | `GAConsumeBossTentacleSlamRetract` | 1000 | 0 | 1.0 | GeometryAttack |
| 25 | 7404 | `GAConsumeBossTentacleSlamEmerge` | 1000 | 0 | 1.0 | GeometryAttack |
| 26 | 10251 | `GTConsumeBossTentacleDonutUber` | 1000 | 0 | 1.0 | GeometryTrigger |
| 27 | 10264 | `GTConsumeBossTentaclePatternUber` | 1000 | 0 | 1.0 | GeometryTrigger |
| 28 | 9889 | `SOConsumeBossBigTentacleUber` | 1000 | 0 | 1.0 | SpawnObject |
| 29 | 10265 | `GTConsumeBossTentacleRuckusUber` | 1000 | 0 | 1.0 | GeometryTrigger |
| 30 | 8273 | `EASConsumeBossUberBeam` | 2730 | **7000** | 1.0 | EmptyActionSpell |
| 31 | 7382 | `GSConsumeBossDisintegrateBeamTriggered` | 2500 | 0 | **6.0** | GeometrySpell |
| 32 | 7401 | `GAConsumeBossTentacleSlamSmall` | 1000 | 0 | 1.0 | GeometryAttack |

`Gauntlet` 变体追加 5 项：`12502 / 12504 / 12493 / 12496 / 12497`（同一 Boss 的「试炼场」难度增量，见 `data/eater-skills.json`）。

**第一条结构性发现**：普通变体和 Uber 变体**共用同一张表**——Uber 专用的四招（`TentacleDonutUber`、`TentaclePatternUber`、`BigTentacleUber`、`TentacleRuckusUber`、`UberBeam`）就写在基础变体的技能表里。也就是说「Uber 难度」在这个 build 里**不是另一只怪**，而是同一只怪被服务器/规则集允许使用哪一档技能。`read-in-build`。

### 3.1 还有 9 条「孤儿」技能行——数据里有，没人挂

同族还有这些 `GrantedEffects` 行存在，但**没有任何 `MonsterVarieties` 的技能表引用它们**（`read-in-build`，全表扫过）：

| GE | Id | 施法 | 备注 |
|---|---|---|---|
| 7380 | `GSConsumeBossPizzaSpin` | 1000 | **「披萨旋转」有独立技能行** |
| 10246 | `GTConsumeBossPizzaSpin` | 1000 | 同上的 trigger 版 |
| 10247 | `GTConsumeBossWallSpawn` | 1000 | **「长墙」图样**（Uber） |
| 10248 | `GTConsumeBossWallDestroy` / 9726 `EGConsumeBossWallDestroy` / 9885 `SOConsumeBossWall` | 1000 | 墙的生成/销毁三件套 |
| 8270 | `EASConsumeBossOmegaTentacleSlam` | **2166** | 欧米茄的砸击段 |
| 596 / 597 | `ConsumeBossTentacleSlap1/2` | 1000 | 触手小怪自己的拍击（75% 转闪电，倍率 0） |
| 5739 | `CGEConsumeBossOrbDrippings` | 1000 | 潜行球的**地面滴落**：`ground_lightning_art_variation=5`、AoE **−50%** |

这 9 条几乎全是**没写进任何变体技能表的**——包括维基说的 Uber「长墙」图样（`GTConsumeBossWallSpawn`）。
这正好解释了 §3 那条结论：**Uber 的额外图样不是靠变体行，而是运行时授予**；同时也说明「查 `MonsterVarieties.GrantedEffectsKeys` 就到手了全套」是错的，还得扫一遍无主的 GE 行。

`read-in-build`（`data/eater-actions.json` 的 `resolved_chain` 与 `notes/H-actions-eater.md`）。

---

## 4. 逐技能：机制、几何、动作、特效、伤害

伤害口径：`每击 = 2,465.2 × BaseEffectiveness`（减伤前、单体、非暴击）。
其中 `BaseEffectiveness` 是**非宝石技能**的伤害倍率列（`GrantedEffectStatSets.BaseEffectiveness`）——同一族的宝石技能用的是
`GrantedEffectStatSetsPerLevel.DamageEffectiveness`（如 Fireball = 20000），而 Boss 技能的 `DamageEffectiveness` 全是 0，
所以**用错了列会得到「全部技能 0 伤害」的错误结论**（这个坑在贤主那一轮真实踩过，见 `notes/C-skills.md` §0）。

**给持续型技能加一条口径**：光束/激光这类**按秒结算**的招式，`BaseEffectiveness` 是**每秒**的倍率而不是每击的倍率。
因此 §4.1 的 14,791 应读作「站在光束里每秒吃 1.48 万（减伤前）」，不是「每帧一下」。区分依据是动作类：
`GeometrySpell` 的一次判定 vs 带持续时间的 beam 通道——**逐招哪一种是 `inferred`**，数据里没有直接标记。

几何/计数口径：**代码里没有这些数字**——见 §5，它们来自 (a) granted effect 的 constant stats，(b) 服务器的 wire 数据。凡是只有 (b) 能给的，本文写 `not-established`。

### 4.0 伤害的两个口径，以及为什么两者差最多 3 倍

| 招式 | 公开的解析值（poedb，84 级技能行，**未乘** Boss 300%） | 本文 `BaseEffectiveness` 链路 | 差 |
|---|---|---|---|
| 解体光束 | **5,815 – 17,446** 闪电 | 14,791 | 落在区间上部 ✅ |
| 球体重击（Slam） | **11,814 – 35,441** 闪电 | 13,682 | 落在区间下部 ✅ |
| 缠结核爆（单元素） | **72,482 – 108,723** 冷 / 同样 72,482 – 108,723 闪电 | 24,652 | **低 3 倍** ❌ |
| 末日激光 | **244.8 – 734.5** 闪电/次 | 2,835 | 高 4 倍 ❌ |
| 触手重击 | **135.63%** 攻击伤害（Emerge 87.5% / Retract 44.84% / Small 43.75%） | 2,465 | 口径不同 |

**为什么会有这个差**：真正的每击伤害在 `GrantedEffectStatSetsPerLevel.BaseResolvedValues`（一个两元素数组，例如 `MavenProjectile [3086, 9257]`），它索引到一张**没有随本次抽取落地的表**（1,000 张表里没有 ResolvedValues 这张），所以本地无法把它解析成伤害数字；`BaseEffectiveness` 只是「基础伤害 × 倍率」的粗口径，对某些招式（核爆）明显偏小、对另一些（持续型激光）明显偏大。

**因此本报告的力量排序以公开解析值为准，`BaseEffectiveness` 只作为「同一招式在不同 Boss 之间的相对权重」使用。** 这一条本身也是个发现：**在只有客户端表的情况下，想复算 Boss 单发伤害是不成立的**，必须拿到 `BaseResolvedValues` 的解析表（或 wire 捕获）。`read-in-build` + `not-established`。

### 4.1 解体光束（Disintegrate Beam）—— 他的招牌

| 项 | 值 | 证据 |
|---|---|---|
| GE | `GSConsumeBossDisintegrateBeam` / `...Triggered` | `read-in-build` |
| 施法 | 2,500 ms | `GrantedEffects.CastTime` |
| 冷却 | **7,000 ms** | `GrantedEffectsPerLevel.Cooldown` |
| 倍率 | **BaseEffectiveness 6.0** → 14,791 /击 | `GrantedEffectStatSets` |
| 附加 | `shock_minimum_damage_taken_increase_% = 30`（感电最少 +30% 承伤） | constant stats |
| Triggered 版 | 额外 `active_skill_area_of_effect_radius_+%_final = 50`（范围 +50%） | constant stats |
| 动画 | `SpellAreaOfEffectLightning = "beam_01"` + 特效 `TheTangle/ao/on_act_beam_blast.ao`（槽↔招式对应 `inferred`，见 §6.1；但该槽的特效名直译就是「光束爆炸」，且 Uber 版是同 clip 的 `view_of`） | `ConsumeBoss.act` |
| 视觉挂点 | 共享状态 `beam` 把 `TheTangle/ao/mega_beam_orb.ao` 挂到骨骼 **`death_beam`**，缩放 **0.55** | `ConsumeBoss.ot` `client.StateMachine` |
| 声音 | `SetMegaBeamSoundParam( MegaBeamSize, arg1 )` —— 光束尺寸是全局音频参数 | `ConsumeBoss.ot` `Functions` |

这是全篇最扎实的一条：**光束不是从头上射出来的，是从背部 `death_beam` 骨骼上的 `mega_beam_orb` 发射的**，`0.55` 缩放决定了那个球的视觉大小。`read-in-build`。

`beam` 状态机有三档（`create_state_beam_1/2`、`on_state_beam_1/2/3`），分别播放 `mega_beam_orb` 的 `start` / `idle` / `end`——即「起手 → 持续 → 收束」。`read-in-build`。

### 4.2 触手重击（Tentacle Slam）—— 五连几何

四个同类 GE，全部 `75% 物理转闪电`（`skill_physical_damage_%_to_convert_to_lightning = 75`）：

| GE | 角色 | 倍率 | 伤害/击 |
|---|---|---|---|
| `GAConsumeBossTentacleSlam` | 触手砸下 | 1.0 | 2,465 |
| `GAConsumeBossTentacleSlamEmerge` | 触手从地里**冒起**的那一下 | 1.0 | 2,465 |
| `GAConsumeBossTentacleSlamRetract` | 触手**收回**的那一下 | 1.0 | 2,465 |
| `GAConsumeBossTentacleSlamSmall` | 小触手版 | 1.0 | 2,465 |

「冒起 / 砸下 / 收回」拆成三个独立 GE，意味着**一次触手动作在数据上是三段伤害判定**——躲开砸下但站在触手根部会被「冒起」和「收回」各打一次。这是很少被写进攻略、但数据里非常明确的一条。`read-in-build`。

### 4.3 触手图样（Tentacle Patterns）—— 五张固定图案

`GTConsumeBossTentaclePattern1..5`（+ `PatternUber`）全部是 `GeometryTrigger`、`CastTime 1000`、无冷却、无 constant stats。
`GTConsumeBossTentacleDonut`（+ `DonutUber`）是「甜甜圈」——中心安全、环上判定。
`GTConsumeBossTentacleRuckusUber` 是 Uber 场的「全场骚动」。

**这些 GE 里没有任何计数或半径**。图案本身由 (a) `GeometryTrigger` 的几何描述符（服务端下发）或 (b) `Geometry` 表行决定。§5 会把这条讲穿：这就是「为什么在代码里找不到 6 道触手」的原因。

### 4.4 大触手（Big Tentacle）—— 以「物体」而不是「怪」生成

`SOConsumeBossBigTentacle` / `...2` / `...Uber` → `ActionType = SpawnObject`。
即这些触手**不是怪物**，是场景物体（`SpawnObject`），所以它们没有 `MonsterVarieties` 行、没有血量、不进战斗统计。与 `SSMAtlasInvadersConsumeBossTentacles`（`SummonSpecificMonsters`，召唤真怪）是两条不同的路。

`SSM...` 的 constant stats 给了召唤半径的真实口径：
`number_of_monsters_to_summon = 1`、`summon_specific_monsters_radius_+% = -90`（触手）/ **`-99`（巨型触手）**——即巨型触手的落点几乎就在目标脚下。

**这一条有两个坑，两者都踩过并纠正了：**

1. `alternate_minion` 的值是 `SummonedSpecificMonsters.**Id**`，**不是 `_row`**。按 `_row` 去查会得到「骷髅弓箭手」这种完全无关的行（我第一次就是这样查错的）。按 `Id` 查：`590 → 触手（MonsterVarieties 9592）`、`608 → 巨型触手（9593）`。`read-in-build`（`notes/F-skills-eater.md` §6）。
2. 被召唤的触手**随父体死亡、不掉落、不给经验**，且自 3.22.1d 起小触手的伤害**记在灭界者名下**（所以「复仇火焰」这类反伤会打到他本体，邀请函的「唯一 Boss 伤害」词缀也吃得到）。`read-in-build`（poewiki，同上笔记 §4.1）。

**第 3 个坑（这一步才发现的，纠正一个常见误解）**：被召唤的触手**自己不打伤害，而且是个限时道具**。

```
ConsumeBossTentacle.ot:
   base_deal_no_damage = 1        # 它自己不造成任何伤害
   DiesAfterTime 10.0f            # 10 秒后自动消失
   每个非攻击 .act 动作都指向 idle_underground_01
```

也就是说：触手是**「限时 10 秒、自身零伤害」的载体**，真正打人的是挂在它身上的几何判（`GAConsumeBossTentacleSlam*`，伤害记在 Boss 名下）。`read-in-build`（`notes/G-animation-eater.md`）。

**而且它的判定盒是可以读出来的**（这条能直接用于服务端实现）：

```
epic_slam_01 的 melee_data = Rectangle 138 × 427.746
              active t = 0.4699 → 0.4809   （≈11 ms 的有效窗口）
ConsumeBossTentacleObject.ot: scale = 225
```

**138 × 427.7 的矩形、11 毫秒的生效窗口**——这就是「为什么躲在触手侧面就没事，站在正面就被砸」。`read-in-build`（`.ao` 的 `Melee.melee_data`）。

### 4.5 冲撞与冲撞重击（Dash / Dash Slam）—— 位移也是伤害

| GE | 施法 | 冷却 | 倍率 | 伤害 |
|---|---|---|---|---|
| `DTTConsumeBossDash` | 1200 | **8000** | 1.0 | 2,465 |
| `DTTConsumeBossDashSlam` | 4000 | 0 | 1.0 | 2,465 |
| `GSConsumeBossDashSlam` | 1000 | 0 | **5.1** | **12,573** |

`leap_slam_minimum_distance = 60`、`spell_maximum_action_distance_+% = -40`：他不能近距离起跳，且施法距离被压到 60%。
动画：`DodgeForward = "dash_01"`、`DodgeBack = "dash_slam_01"` —— 注意**他借用的是「闪避」动画槽**，这就是为什么战斗里他像在贴脸翻滚。`read-in-build`。

### 4.6 重击（Slam）

`GSConsumeBossSlam`：Cast 4,000 ms、**冷却 10,000 ms**、倍率 **5.55** → **13,682 /击**。
动画 `SpellAreaOfEffect = "epic_slam_01"`、`GroundSlam = "slam_01"`。
4 秒前摇是全套技能里最长的一档，是「可站桩输出窗口」的数据依据。`read-in-build`。

### 4.7 末日激光（Doom Laser）

`ConsumeBossDoomLaser`：Cast 1,000、倍率 1.15 → 2,835 /击；`base_secondary_skill_effect_duration = 2500`（地面效果存在 2.5 s）、`active_skill_base_radius_+ = 10`（基础半径 +10 单位）、对玩家召唤物 −65%。
动作类 `SingleGroundLaser`——**单条地面激光**，与解体光束（从身上发的）不同：这条是从地面发出的。`ConsumeBoss.ot` 里对应一个 action event：
```
Functions { EndGroundLaser = { DispatchActionEvent( end_ground_laser ); } }
```
即「激光结束」是客户端认识的一个具名事件，会直接派发到动作层。`read-in-build`。

### 4.8 缠结终极核爆（GSTangleUltimateNuke）

Cast 1,000、倍率 **10.0** → **24,652 /击**（本文最高单发）、`active_skill_area_of_effect_radius_+%_final = 40`、对玩家召唤物 −95%。
名字里就是 **Tangle**（缠结）——他侍奉的那位。这条与 `ChangeToStance3 / pizza_spin_*` 系列动画是同一段（§6.2）。`read-in-build`。

### 4.9 潜行球（Stalker Orbs）

`EASConsumeBossSummonStalkerOrbs`：Cast 1,000、**冷却 20,000 ms**（20 秒，全套第二长）。
客户端里存在专属于它的变体 `ConsumeBossStalkerOrbUberMaps__`（`MonsterVarieties`，`MonsterTypesKey 1155`）——**一张地图难度一张球表**，Uber 场用另一套球。`read-in-build`。

### 4.10 欧米茄触手、被砸（Bonked）、空动作

- `EASConsumeBossOmegaTentacles`：Cast **4,333 ms**、冷却 **10,000 ms**。4.333 秒这个非整数前摇是数据里的原值，不是笔误。
- `EASConsumeBossBonked`：Cast 2,000。「被砸」在数据里是一个**独立技能**，不是受击动画槽。
- `DoLiterallyNothing`：字面意义的空动作。它是**填充技能**——AI 需要一个「什么都不做」的合法选项来占位（常见于需要固定节拍的状态机）。`read-in-build`。

---

## 5. 为什么在代码里找不到「几道触手」——动作类全是空壳

这是本次逆向最重要的一条方法论结论，直接决定了报告能写多细。

对三个 Maven 招牌动作做过完整核对（`notes/D-actions.md`）：

- `resource_link.implemented-by.to_va` **不是构造函数**，是虚表第 0 槽 = **标量删除析构**。每个函数体都是
  `destroy member; destroy base; if (flags & 1) operator delete;`。锚点（`mov edx,<HASH16>`）是逐字节正确的，但它指向的函数里没有逻辑。**类的身份只能从虚表拿。**
- 22 个 Maven 招牌招式里，只有 3 个在 `ActionTypes`（1,351 行）里有行；其余 19 个、以及 `Beam` / `BeamBarrage` / `CircleSlam` / `SpellProjectile` / `MemoryGame` 这些泛型名，**在 `ActionTypes` 和 `ActiveSkills` 里都不存在**。灭界者同理：他用的 `GeometrySpell` / `GeometryTrigger` / `GeometryAttack` / `SingleGroundLaser` / `SpawnObject` / `SummonSpecificMonsters` / `DashToTarget` 全是**少数几个泛型动作类**。
- 因此：**招式之间的差异不在代码里，而在数据里。** 具体是三处：
  1. granted effect 的 constant stats（本文 §4 全部已取）；
  2. `Geometry*` 描述符——由服务器随技能下发（`not-established` 到字段级）；
  3. 少数全局限定（如 `maven_rotating_beams_speed = 16`、`base_skill_effect_duration = 10000`）。

能读到的代码常量确实存在，但都是「泛型机制」，例如（`read-in-disassembler`，VA 见 `notes/D-actions.md`）：

- 旋转光束：节拍 **1.0 s**（`0x141bc1f60` 处 `fVar13 + 1.0` 补充计时器）；抖动 **±20.0°**（`((f+f)-1.0)*20.0`）；**一道固定 −100.0°**（`0xc2c80000`）；缩放 **54.347824**（`0x4259642c`）；记录步长 0x30；对象 0x360 字节。**而「几道光束、每道多少度」是服务器包**，在 `0x141bc2610` 里反序列化（`u32 +0x338`、`u32 +0x33c`、`byte +0x358`、`byte +0x359`、`byte beamCount`，随后 `beamCount × (u32 +0x28, u32 +0x2c)`）。把「6 道 60°」写进文档就是编造。
- 蓄力光束：**单道 −110.0°**（`0xc2dc0000`），缩放 **108.69565** = 恰好 2× 旋转光束的 54.347824；重复周期 **0.5 s**（`+ 0.5`）。
- 记忆游戏：**每 1.0 s 消费一个 4 字节符号**（向量在 `+0x318`），用尽时进入标记 `0x36`(54) 的结构体；**图案从不在这里生成，是回放 wire 数据**。

这条结论可以安全地推广到灭界者：他 32 个 GE 里 23 个是 `Geometry*` / `SpawnObject` / `Summon*`，他们的几何参数同样在数据与 wire 层，不在二进制里。

**灭界者那一轮的 11 个动作类，读下来是 9 个纯空壳**（`notes/H-actions-eater.md`）：

- `GeometryTrigger` 只是把对象 `0x3c8` 字节清零（18 次零写 + 1 次容器初始化）；`SummonSpecificMonsters` 分配 `0x318` 只写两个虚表指针；`EmptyActionSpell` 分配 `0x348` 同理。
- **只有两个类真的把数据变成数字**：
  - `SingleGroundLaser` 构造时读 `stat(0x168)/1000.0 → +0x350`、`stat(0xcb2)/1000.0 → +0x348`（毫秒转秒），并把 `bool stat(0x7b1) → +0x34e`；
  - `DashToTarget` 读 `stat(0x19e2) → +0x320`，**不除以 1000**（所以是距离/速度，不是时长）。
  这两处是「数据跨进代码」的全部。
- **几何在逐类 `.dat` 表里**：`GeometryAttack` 1,360 行、`GeometryTrigger` 490、`SpawnObject` 151、`SingleGroundLaser` 13、`GeometryChannel` 35——而且大多数几何列**还没有列名**（`__colN`），所以 `TentacleDonut` 的半径、`Pattern1..5` 的数量与角度**读不出来**（`not-established`，缺的是列语义 + wire 捕获）。
- **命中时点由动画事件驱动**，不是逐帧结算：RTTI 串直接给出入口 `Actions::GeometryAttackBase::Execute(Animation::StandardEvent const&)`、`Actions::SpawnObject::SpawnNewObject(Animation::StandardEvent const&)`、`Actions::SingleGroundLaser::FrameMove(float)`、`GeometryAttackBase::Deserialise(BufferStreamIn&)`。**所以「每帧掉血」的模型是错的，判定发生在 clip 的具名事件上**（这与本项目 `monster-ai-and-combat.md` 的结论一致）。
- 一条阴性结论：`strings "ConsumeBoss"` **0 命中**——这个 Boss 在代码里**没有标识符**，所有搜索都必须走数据表，不能走字符串。

---

## 6. 动作与动画：`.act` 表逐行，特效逐条

### 6.1 `ConsumeBoss.act` 全文（2,422 字节，`read-in-build`）

```text
animated_object "Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss.ao"
{
    Idle  = "idle_01";                 Run = "run_01";
    TakeHit = "flinch_01";
    Death = "death_01" effect ".../TheTangle/ao/on_act_death.ao" "animate";

    Melee = "attack_01";  then "attack_02";

    SpellAreaOfEffect          = "epic_slam_01";
    SpellAreaOfEffectLightning = "beam_01"      effect ".../TheTangle/ao/on_act_beam_blast.ao" "animate";
    SpellAreaOfEffectCold      = "beam_uber_01" effect ".../TheTangle/ao/on_act_beam_blast.ao" "animate";

    DodgeForward = "dash_01";          DodgeBack = "dash_slam_01";
    GroundSlam   = "slam_01";

    ChangeToStance3 = "pizza_spin_start_01" effect ".../TheTangle/ao/on_act_pizza_start.ao" "animate";

    stance stance2 { Idle = "entrance_idle_01";  ChangeToStance1 = "entrance_01"; }
    stance stance3 { Idle = "pizza_spin_loop_01";
                     ChangeToStance1 = "pizza_spin_end_01";
                     SpellBuff       = "pizza_spin_stunned_end_01"; }
}
movement_speed 600
action_set monster
```

逐条解读：

| 动画槽 | clip | 对应技能 | 说明 |
|---|---|---|---|
| `SpellAreaOfEffectLightning` | `beam_01` + `on_act_beam_blast.ao` | **解体光束** | 用「闪电 AOE」槽装光束 |
| `SpellAreaOfEffectCold` | `beam_uber_01` | **Uber 光束** | 同一套特效、另一段 clip |
| `SpellAreaOfEffect` | `epic_slam_01` | `GSConsumeBossSlam` | 4 s 前摇 |
| `GroundSlam` | `slam_01` | 触手/地面重击 | |
| `Melee` | `attack_01` **then** `attack_02` | `MeleeAtAnimationSpeedUnique` | 两段连击，第二段接在第一段之后 |
| `DodgeForward` / `DodgeBack` | `dash_01` / `dash_slam_01` | 冲撞 / 冲撞重击 | **借用闪避槽** |
| `ChangeToStance3` | `pizza_spin_start_01` | 终极（缠结核爆） | 见 6.2 |
| `stance stance2` | `entrance_idle_01` / `entrance_01` | 入场 | `Stance = stance2`，即出生就在 stance2 |
| `stance stance3` | `pizza_spin_loop_01` / `pizza_spin_end_01` / `pizza_spin_stunned_end_01` | 终极循环 | **`SpellBuff` 槽装的是「转完自己被晕」** |

**这张表的证据等级必须说清楚**：`.act` 里的槽名是动画系统自己的词（`SpellAreaOfEffectLightning`、`DodgeForward`…），而灭界者的 32 个 GE 里**只有 `Melee` 一个**的 `ActionType.Id` 与 `.act` 槽名逐字相同（`Melee`）。其余 31 个用的是泛型动作类（`GeometrySpell` / `GeometryTrigger` / `SpawnObject` / `EmptyActionSpell` / `GeometryAttack` / `CastGroundEffect` …），这些名字**在任何 `.act` 里都不出现**。

所以「哪个槽对应哪一招」是**按语义最接近的槽推断**的（`inferred`，逐行理由见 `notes/G-animation-eater.md` §2），不是读出来的字段。其中 G 笔记明确把 **`GSConsumeBossSlam` / `GSConsumeBossDashSlam` 列为未定**（候选 `SpellAreaOfEffect`=`epic_slam_01` / `GroundSlam`=`slam_01` / `DodgeBack`=`dash_slam_01`），需要实机捕获才能钉死。
表里只有三类是硬证据：①`ChangeToStance3` / `stance3` 与 `.ot` 的 `on_*_pizza_spin_*` 事件互相锁死；②`SpellAreaOfEffectLightning` 的特效名就是 `on_act_beam_blast`（光束爆炸）；③`Melee` 槽名逐字匹配。

`movement_speed 600`：`.act` 自己也带一条移动速度，而 `MonsterVarieties.MovementSpeed` 是 40。
两者**不是同一个量纲**（贤主的 `.act` 同样是 `movement_speed 318` 而表里 40，独立复现），所以不能直接说「跑了 15 倍快」。
能确定的是：这个 Boss 的动画集明确声明了一个较高的移动速率，且变体行同时带 `fast_movement` 标签。`read-in-build`；两者的换算关系 `not-established`。

### 6.2 「披萨旋转」（pizza spin）—— 硬编码的招式名

数据里他的终极段叫 **pizza_spin**：`pizza_spin_start_01` → `pizza_spin_loop_01` → `pizza_spin_end_01`，失败/结束分支是 `pizza_spin_stunned_end_01`（自己被晕）。三处配套证据：

1. `ChangeToStance3` 播 `pizza_spin_start_01`，并带 `on_act_pizza_start.ao`（起手特效）。
2. `.ot` 的 `client.Animated` 里：`on_event_teleport_out_for_pizza_spin_start_01` → 播 `TheTangle/ao/teleport_out.ao`；`on_event_teleport_in_for_pizza_spin_start_01` → `teleport_in.ao`。**起手时他先瞬移**（动画里烤进去的 `teleport_out`/`teleport_in` 事件）。
3. `on_end_pizza_spin_end_01` 与 `on_end_pizza_spin_stunned_end_01` 都执行
   `DetachAllOfType( 'TheTangle/ao/mega_beam_orb.ao' )` —— **旋转阶段用的是同一颗 `mega_beam_orb`**，结束后把它拆掉。也就是说「披萨」= 那道光束绕着身体转一圈。
4. 音频：`on_start_ChangeToStance3` 触发 `ConsumeBossUltimateRandom` 语音组。
5. **时间轴可以逐点读出来**（`.ao` 的具名 marker，`read-in-build`，`notes/G-animation-eater.md`）：

```
pizza_spin_start_01 的 marker：
   teleport_out  1.074 s
   teleport      1.085 s
   teleport_in   1.099 s
   pizza_slice   1.988 s   ← 开始「切」的时刻
   spawn_orb     2.570 s   ← 光球出现
```

这就是「先瞬移（1.07–1.10 s 之间三连）→ 1.99 s 起手切→ 2.57 s 出球」的完整节拍；三个 teleport marker 挤在 25 毫秒内，说明那是一次**视觉切换**而不是位移。

所以：**「披萨旋转」不是社区黑话，是客户端动画名**；它的机制是「瞬移 → 起手 → 光束环绕循环 → 收束 → 自身眩晕」的五段式，且**全程与解体光束共用特效对象**。

另外两条从 `.act`/`.ao` 读出来、容易搞错的细节：

- **`beam_uber_01` 不是一段独立 clip**，它是 `view_of "beam_01"` 且 `view_exclude_event = "StandardEvent"`——Uber 光束与普通光束**共用同一段骨骼动画**，差别在事件与几何。这解释了为什么 Uber 光束能「追踪并重复两次」而动画没变。
- **他的死亡爆散借用的是焚界者的包**：`on_event_adddeathepk` 与 `on_spawned_dead` 都挂 `CleansingFire/epk/boss_death.epk`（净化之火那一支）。族内共用资源，不是数据错误。

### 6.3 声音与灯光（`ConsumeBoss.ot`，`read-in-build`）

- 语音四组：`ConsumeBossIntroRandom`（`emerge` 状态）、`ConsumeBossGenericAttackRandom`（`pizza_spin_end_01` 结束）、`ConsumeBossUltimateRandom`（进入 stance3）、`ConsumeBossDefeatedRandom`（死亡）。
- 灯光函数：`CreateLightOn/Off`、`TurnLightOn/Off`，挂 `TheTangle/ao/boss_light.ao` 到 `aux_light_attach`，播 `light_idle_on/off`、`light_on/off`。
- 全局音频参数：`GlobalAudioParamEvents { life_percent_param = "TangleLifePercentage"; life_percent_is_boolean = true; }` —— **血量百分比直接驱动音频**（低血变化音）。
- 受击/死亡特效：`on_event_adddeathepk` → `CleansingFire/epk/boss_death.epk`（注意：借用的是**净化之火**的死亡包，族内共用）；`on_spawned_dead` 同时卸掉 `ConsumeBossJellyHeld.ao`（他身上那层「果冻」外壳）。
- `Preload` 里有一项很值得注意：`TheTangle/ao/maven_zap.ao`、`TheTangle/ao/maven_boss_explode.ao` —— **灭界者的动画集里预载了以贤主命名的特效**。这与 §11 的对照（两者共享 `AtlasofWorldsBosses` 资源树）一致，也是「为什么有人把灭界者和贤主混为一谈」的一个技术侧旁证。

### 6.5 召唤物自己的动画表——触手其实不动

`ConsumeBoss.act` 之外，同目录还有 8 张 `.act`（`data/eater-animations.json` 收了 9 张，含 Boss 本体）。最有信息量的是触手：

```
consumebosstentacle.act
  Idle / Run / Emerge / TakeHit / Death  = "idle_underground_01"   ← 五个状态共用同一段
  Melee      = "attack_01"
  OffMelee   = "attack_02"
  HeavyStrike= "epic_slam_01"
```

**触手没有「冒出来」和「死」的动画**——`Emerge`、`Death`、`TakeHit` 全都指向 `idle_underground_01`。也就是说它从头到尾都是「地下待机」这一段，可见的出土/砸下**完全靠特效与几何**（`GAConsumeBossTentacleSlamEmerge` / `…Retract`），不是靠骨骼动画。这是「为什么触手看起来像贴图冒出来」的机制解释，也说明**给触手逐段写动画是白费力气**。

潜行球更极端（4 个状态）：

```
consumebossstalkerorb.act
  Idle / Run = "idle" ;  Emerge = "start" ;  Death = "end"
```

球只有 start / idle / end 三段，符合它「生成→飘→爆」的行为，且 `CGEConsumeBossOrbDrippings` 才是它真正的地面效果（`ground_lightning_art_variation=5`、AoE −50%）。`read-in-build`。

### 6.4 特效资源树（目录即证据）

`metadata/effects/spells/monsters_effects/atlasofworldsbosses/` 下按 Boss 分目录。灭界者那支是 **`TheTangle/`**，而且不止一支（`notes/G-animation-eater.md` §1，`read-in-build`）：

| 目录 | 文件数 | epk / pet / ao / trl | 角色 |
|---|---|---|---|
| `thetangle/` | **152** | 6 / 81 / 40 / 8 | 本体、光束、触手砸击、甜甜圈预警、场地 |
| `tangled_minions/` | 42 | 3 / 15 / 15 / 3 | 他的杂兵（水母类） |
| `touching_tentacle_orb/` | 25 | 4 / 12 / 7 / 1 | **潜行球**（`EASConsumeBossSummonStalkerOrbs`） |

关键实体文件（都在 `thetangle/ao/`）：

```
on_act_beam_blast.ao   on_act_death.ao        on_act_pizza_start.ao
mega_beam_orb.ao       teleport_out.ao        teleport_in.ao
boss_light.ao          beam_hit.ao            death_grd.ao
maven_zap.ao           maven_boss_explode.ao
```

而贤主那支是 `Maven/`，含 `brain/`（122 项）、`buffs/`（88）、`memory_game/`（39）、`rotating_fbb/`、`carpet_bomb_01/`、`platform_epk/`、`sun/`、`moon/` 等。**两条资源树几乎不交叉**——除了 `maven_zap.ao` 这种族内预载项。`read-in-build`（`ggdump list` 目录清单）。

---

## 7. 战斗流程与阶段

### 7.1 客户端有什么、没有什么

灭界者的 `.ot` 状态机总共只有这些（`read-in-build`，`ConsumeBoss.ot` 全文）：

```
StateMachine { define_shared_state = "emerge; beam;" }
Functions    { EndGroundLaser = { DispatchActionEvent( end_ground_laser ); } }
Actor        { basic_action = "ChangeToStance1"; basic_action = "ChangeToStance3"; }
```

**没有 `life_threshold`，没有相位枚举，没有阶段切换规则。** 对比贤主的脑（`MavenBrainBoss.ot`）里有
`emerged; life_threshold; bodyfx; pause_orbit; fast_turning; shield; despawn; envoy_shield; flappy_bird;` 九个共享状态，
灭界者这边只有两个。

结论（同时也是本项目一贯的定性）：**阶段序列是服务器规则，客户端只被通知。** 客户端能表现的是
「入场」（`emerge`）、「光束开着」（`beam`）、「进终极姿态」（`ChangeToStance3`）这几种**现象级**状态，
而不是「第 2 阶段」。

### 7.2 阶段：不是多血条，是一池血 + 一个会重复的「末日相位」

公开数据（poewiki raw + maxroll）给出的是**阈值解锁 + 循环相位**，不是贤主那种「血条打空回满」。逐条：

| 条件 | 会发生什么 | 证据 |
|---|---|---|
| 进场 | 平台对面走过来才接战（有入场走位段） | maxroll（`notes/F-wiki-eater.md` §3） |
| **>~90% 血** | **只用普攻**：脚下生三根触手砸向当前位置 | maxroll |
| **<~90% 血** | 解锁**解体光束**（"Perish!"）、**球体重击**（"Hunger!"）、**触手重击**（"Writhing mass!"）与游荡的**恐惧球** | maxroll |
| **<75% 血** | **末日相位（Doom Phase）**进入轮转，此后反复出现；起手语音 "Inescapable doom!" | maxroll |
| 末日相位中 | Boss **瞬移到场地中央、无敌且不可选中**，对着玩家引导**末日激光**（AoE 持续增长，叠 `Inescapable Doom` 承伤 debuff） | poewiki |
| 同时 | 场上刷出**贤主的紫色球体**；站在每颗球的光圈里约 1 秒就能点亮它 | poewiki + maxroll |
| **全部点亮（约 20 秒窗口）** | 贤主打断他的引导，相位结束 | poewiki / maxroll |
| **失败** | 他播完引导，语音 "All will be devoured!"，**全场核爆**（§4.8） | maxroll |

```mermaid
flowchart TD
    A[入场走位] --> B{当前血量}
    B -->|> 90%| C[仅普攻：三根触手砸落点]
    C --> B
    B -->|< 90%| D[技能池解锁<br/>解体光束 / 球体重击 / 触手重击 / 恐惧球]
    D --> E{血量 < 75%?}
    E -->|否| D
    E -->|是| F[末日相位 Doom Phase<br/>瞬移中央 + 无敌 + 引导]
    F --> G[场上刷出贤主紫球]
    G --> H{20 秒内点亮全部?}
    H -->|是| I[贤主打断 → 回到技能池]
    H -->|否| J[All will be devoured<br/>GSTangleUltimateNuke 全场]
    I --> D
    J --> K[死亡]
```

**这套模型与客户端数据的三处吻合**（这才是我敢把它写下来的原因）：

1. `emerge` / `beam` 两个共享状态正好对应「入场」与「光束通道」；
2. `ConsumeBoss.ot` 里 `Functions { EndGroundLaser = DispatchActionEvent( end_ground_laser ) }` —— **「激光被外力结束」在客户端是一个具名事件**，与「贤主打断他的引导」是同一件事的客户端侧；
3. 「瞬移到中央」在 `Maven` 一侧有对应实现：`TeleportMavenToCentre`（CastTime 2500，`Actor { on_effect_end_TeleportMavenToCentre = ChangeStance(default) }`）。

> **没有**客户端证据的部分：90% / 75% 两个阈值、20 秒窗口、球体数量。这些是服务器规则；客户端的 `StateMachine` 只有 `emerge; beam;`，`Stats` 里也没有任何 `phase` 相关 stat（`Stats` 表里 `%boss%` / `%phase%` 全查过，只有 `map_spawn_two_bosses` 这类地图词缀）。标记：阈值与窗口 `not-established`（客户端侧）/ 有公开出处（社区侧）。
>
> 同时明确否掉三个常见误解：**没有回血**、**没有狂暴计时**、**没有「四血条」**——`MonsterSegmentsKey` 全 NULL，公开数据也写的是单池。

**Uber 难度对流程的改动**（poewiki raw）：末日相位**永远刷满球数**；**引导阶段本身就会出触手重击**；球体重击范围更大；触手图样换成「长墙 / 六角星」；解体光束换成会**追踪并额外重复两次**的 `EASConsumeBossUberBeam`（2.73 s）。

### 7.3 技能释放决策（数据能支撑的部分）

```mermaid
flowchart TD
    A[服务器选技能 / 下发 GE] --> B{动作类型}
    B -->|Melee| C[attack_01 then attack_02]
    B -->|GeometrySpell| D{哪一招}
    D -->|DisintegrateBeam| E[beam_01 + mega_beam_orb<br/>死亡光束骨骼 0.55 缩放]
    D -->|Slam 4s| F[epic_slam_01]
    D -->|TangleUltimateNuke| G[切 stance3 → pizza_spin]
    B -->|DashToTarget| H[dash_01 / dash_slam_01<br/>最小起跳距离 60]
    B -->|SingleGroundLaser| I[地面激光 2.5s<br/>结束时派发 end_ground_laser]
    B -->|SpawnObject| J[大触手=场景物<br/>无血条]
    B -->|SummonSpecificMonsters| K[触手=真怪<br/>半径 -90% / -99%]
    B -->|EmptyActionSpell| L[光球/欧米茄/潜行球<br/>含 Bonked 与 DoLiterallyNothing]
```

### 7.4 一条完整循环（把数值串起来）

```mermaid
sequenceDiagram
    participant S as 服务器规则集
    participant C as 客户端
    S->>C: 选 GE（如 GSConsumeBossDisintegrateBeam）
    C->>C: 查 GrantedEffects → ActiveSkills → ActionTypes
    C->>C: 播 SpellAreaOfEffectLightning = beam_01
    C->>C: 状态 beam → 挂 mega_beam_orb 于 death_beam
    Note over C: 2.5s 起手 → 光束持续 → on_act_beam_blast 命中特效
    S->>C: 几何描述符（角度/半径/光束数）随技能下发
    C->>C: 命中结算（解析值 5,815–17,446 闪电；粗口径 6.0 × 2,465 = 14,791，见 §4.0）
    S->>C: 冷却计时 7s 内不再选它
```

---

## 8. 协议层：战场特效怎么来的

灭界者没有自己的 ruleset 行，但他的族有；同时贤主的 `MavenBossFightRules`（`Rulesets` 第 112 行）是本次顺手确认的、可直接类比的机制（`read-in-build` + `read-in-disassembler`）：

- `Rulesets` 表第 111/112/113 行分别是 **`MavenProvingGroundRules` / `MavenBossFightRules` / `MavenCaptureBossRules`**。
- `MavenBossFightRules` 的处理函数 `0x141731a60`（3 字节读 + 4 个 f32）已反编译：

```
byte0 = 子 id
  0 : byte 状态; f32 -> +0x5c ; f32 -> +0x60 ; f32 -> +0x64 ; f32 -> +0x68 ; +0x6c = +0x68 ; +0x58 = 状态
  1 : FUN_141fcf450(this+0x40)            ; 停环
  2 : +0x64 = 0x3d20d97c (= 0.0392699f) ; +0x58 = 2 ; +0x6c = 0   ; 起环（默认半径）
```

  即 `S→C 0x02c9` 的语义是：**`u8 子id` +（子 id 0 时）`u8 状态, f32×4`**，子 id 1 = 停环、2 = 起环且带一个写死的默认半径 **0.0392699**。`read-in-disassembler`（VA 0x141731a60）。
  消息本体：`S→C 0x02c9` 在 instance 连接、s2c、已实现（`DataId`），`S→C 0x001e` 是 `EventId`（承载 `"maven_boss_start_rings"` / `"maven_boss_stop_rings"` 字符串）——见 `Agents/docs/protocol/21-hideouts.md:1062`。

- 对灭界者而言，同族的 `AtlasPrimordialBossInfluenceRules`（`Rulesets` 第 99 行）用 `S→C 0x001f` + `0x02c9` 子 id 0 携带 6 组 `(u8 count, count × (u16 Mods.HASH16, compact-int))` 驱动祭坛 HUD 追踪器（同上文档 1059 行）。**灭界者战斗的「场上有几个触手/会不会出黑星」这类信息走的是同一族规则集通道，而不是他自己的状态机。**

> 这条是本节的价值：解释了为什么「在他身上找不到阶段数据」——**阶段与场地编排走规则集（ruleset）与专用 S→C 消息，客户端只留表现层状态。**

---

## 9. 证据总表：每条结论的来源与档位

| # | 结论 | 档位 | 出处 |
|---|---|---|---|
| 1 | 灭界者 = The Eater of Worlds = 蓝王；贤主 ≠ 灭界者 | `read-in-build` | poedb `/cn/The_Eater_of_Worlds`、`/cn/The_Maven`（`notes/F-wiki-eater.md`） |
| 2 | metadata `ConsumeMonsters/ConsumeBoss`，32 个 GE | `read-in-build` | `MonsterVarieties` |
| 2b | `ConsumeBossGauntlet` 的 5 个额外技能是**Kalguur Admiral 喷泉组照抄**（`KalguurAdmiralGeyserDamage` 等） | `read-in-build` | `notes/F-skills-eater.md` §2 |
| 3 | 竞技场 `MapWorldsPrimordialBoss4`，84 级，无小怪池 | `read-in-build` | `WorldAreas` |
| 4 | 血量走 `PrimordialBossLifeScalingPerLevel`（index 8），84 级 MoreLife 4500 | `read-in-build` | `.ot` Stats + `AdditionalLifeScaling` + 该表 |
| 5 | 客户端链路给出 10,474,660 单实例；公开 41,121,557（**3.93 倍缺口未解决**） | `read-in-build` + `not-established`（缺口） | §2.1 算术与候选表 |
| 5b | 公开的 ES `227,710` **恰好 = 16,265 × 14**，即「未乘 primordial 那一层」 | `read-in-build` | §2.1 |
| 6 | 每击基础 2,465.2；DamageSpread 0 | `read-in-build` | `DefaultMonsterStats`/`MonsterTypes` |
| 7 | 抗性 50/50/50/30（Merciless） | `read-in-build` | `MonsterResistances[36]` |
| 8 | 每招的 Cast/CD/倍率/constant stats | `read-in-build` | `GrantedEffects*` |
| 9 | 光束从 `death_beam` 骨骼、`mega_beam_orb`、0.55 缩放发出 | `read-in-build` | `ConsumeBoss.ot` |
| 9b | 「招式 → `.act` 动画槽」的对应：**只有 `Melee` 是逐字匹配**，其余按语义推断；`GS*Slam` / `GS*DashSlam` 明确未定 | `read-in-build` + `inferred` | §6.1、`notes/G-animation-eater.md` §2 |
| 9c | 触手是「零伤害 + 10 秒限时」的载体；判定盒 138 × 427.746、生效 11 ms | `read-in-build` | `.ot`/`.ao`，§4.4 |
| 10 | 「披萨旋转」= 瞬移→起手→光束环绕→收束→自晕 | `read-in-build` | `ConsumeBoss.act` + `.ot` |
| 11 | 触手砸下分「冒起 / 砸下 / 收回」三段判定 | `read-in-build` | 三个 `GA*` GE |
| 12 | 大触手是场景物（`SpawnObject`），不是怪 | `read-in-build` | `ActionType` |
| 13 | 触手召唤半径 −90% / 巨型 −99% | `read-in-build` | constant stats |
| 14 | 客户端没有阶段状态机，只有 `emerge` / `beam` | `read-in-build` | `ConsumeBoss.ot` |
| 15 | 动作类为空壳，几何在数据+wire | `read-in-disassembler` | `notes/D-actions.md`，VA 0x141bc0be0/0x141bc1f60/0x141bc2610 等 |
| 16 | `S→C 0x02c9` = `u8 子id[,u8 状态,f32×4]`，起环默认半径 0.0392699 | `read-in-disassembler` | VA 0x141731a60 |
| 17 | 阶段模型：一池血 + 90%/75% 阈值解锁 + 会重复的末日相位 | 阈值/窗口 `not-established`；相位描述有公开出处 | §7.2（poewiki raw / maxroll） |
| 18 | 每道触手的确切坐标/数量、球体数量 | `not-established` | 走 `Geometry*` 描述符 + 服务器规则，需 wire 捕获 |
| 19 | Uber = 同一只怪换技能档（同表含 Uber 五招，无独立变体驱动） | `read-in-build` | §3 表 + `MonsterVarieties` |
| 20 | 全族**没有任何弹体**（`MonsterProjectile*` / `MonsterMortar` 零命中） | `read-in-build` | `notes/F-skills-eater.md` |
| 21 | 触手召唤的 `alternate_minion` 指向 `SummonedSpecificMonsters.Id`（590→触手 9592、608→巨型 9593） | `read-in-build` | 同上 §6 |
| 22 | 潜行球不靠技能表统计生成，靠 `TableMonsterSpawners[2691] ConsumeBossStalkerOrbSpawner → [9594]` | `read-in-build` | 同上 |

**本报告明确没有做的事**：没有实机截帧（未起客户端）；没有 wire 捕获（因此 §7.2 的阶段→技能映射只能标推断）。
这两件事是仅剩的两个能显著提高确定性的手段。

---

## 10. 一页速查（给玩家）

- **蓝王 = 灭界者 = The Eater of Worlds**，不是贤主。他被「缠结」操控，特效树全在 `TheTangle/` 下。
- **一池血，不是多血条**：公开数据 `41,121,557` 生命 + `227,710` 能量护盾；不打他时护盾会回满（所以别roll「最大生命转额外护盾」的邀请函词缀）。
- 50/50/50 三抗、30 混沌抗；**伤害无浮动**（`DamageSpread 0`），所以是「固定数×倍率」，不是掷骰。
- 血量门：**>90% 只会普攻**（脚下三根触手）；**<90%** 才会用光束/球体重击/触手重击/恐惧球；**<75%** 开始进**末日相位**。
- 末日相位＝他瞬移中央、无敌、引导末日激光，场上刷贤主紫球——**站圈点亮全部（约 20 秒）**就能让贤主打断他；失败就是全场核爆。
- 最痛的三个数（poedb 解析值，未乘 Boss 300%）：**缠结核爆 7.25 万–10.87 万 冷 + 同样多的 电**（必感电、必冻结、**不可格挡/闪避/抑制**）＞**球体重击 1.18 万–3.54 万**＞**解体光束 0.58 万–1.74 万**（且几乎必定感电、感电最少 +30% 承伤）。
- 末日激光的伤害其实很小（244–734/次），**威胁是它的范围在长、并且叠 `Inescapable Doom` 承伤**——别站着不动。
- 最长前摇：重击 4.0 s、欧米茄触手 4.333 s —— 这两段是输出窗口。
- 触手一次动作打三次（冒起 87.5% / 砸下 135.63% / 收回 44.84% 攻击伤害），**站根部会连吃**。
- 他的「冲刺」借用的是**闪避动画槽**，所以看起来像贴脸翻滚；`leap_slam_minimum_distance = 60` 意味着他不会零距起跳。
- 时间轴上写死的只有 CD：光束 7 s、重击 10 s、欧米茄 10 s、冲撞 8 s、潜行球 20 s。
- Uber（85 级，4 个碎片）：末日相位**永远刷满球**、**引导期就出触手**、光束**会追踪并重复两次**、触手图样变「长墙 / 六角星」、全场「怪物受到伤害减少 70%」。

---

## 11. 附录：贤主（The Maven）——同名混淆的另一半

因为任务标题的用词与官方译名冲突，这套调查顺手把贤主整族也取全了。**若原意是贤主，本节即是那份数据**；若原意是灭界者，本节作为对照，用来证明两人在框架上同源而数值路径不同。

### 11.1 结构与流程

| 项 | 贤主 | 灭界者 |
|---|---|---|
| metadata | `MavenBoss/TheMaven`（模型 `TheCollector`） | `ConsumeMonsters/ConsumeBoss` |
| 竞技场 | `MavenBoss`「Absence of Mercy and Empathy」84 | `MapWorldsPrimordialBoss4`「Absence of Symmetry and Harmony」84 |
| 场上 Boss | **两个**：`TheMaven` + `MavenBrainBoss`（脑） | 一个 + 召唤物 |
| 血量路径 | `set_monster_uses_map_boss_difficulty_scaling = 1`（84 级 +2046%） | `set_additional_life_scaling_index = 8`（×46） |
| 阶段 | 服务端规则集；客户端脑有 9 个共享状态（含 `shield`/`pause_orbit`/`fast_turning`） | 客户端只有 2 个（`emerge`/`beam`） |
| 关键协议 | `Rulesets 112 MavenBossFightRules` + `S→C 0x001e/0x02c9` 环 | 同族规则集通道 |

贤主的血：`16,265 × 17.55 × (1+2046/100)` = **6,125,773**（第一阶段）；狂怒变体 `3240` → **11,309,120**；合计 **17.43M**。脑 `3600` → 12.57M 但 `.ot` 里 `set_cannot_die = 1`（打不死，只负责表演）——这条是 `read-in-build`，也是「为什么攻略说打本体不打脑」的数据依据。

### 11.1b 三条从贤主那边拿到、可以反过来解释灭界者的结论

1. **竞技场是三层同心环，靠 ruleset 事件开关。** `mavenplatform_base.ot` + `_1/_2/_3` 三个环，各自带 `TriggerableBlockage` 与共享状态 `forcefield`（`corrupt.epk` / `uncorrupt.epk`），**内环 `start_blocked = true`**（开局是封的）。脑的 `Functions { StartRings/StopRings = DispatchRulesetEvent(maven_boss_start_rings / stop_rings) }` 就是开关它们。`read-in-build`（`notes/E-phases.md`）。
   → 这直接解释了 §7.2 里「末日相位要站圈点亮球」为什么是场地机制而不是 Boss 技能：**场地本身有可开关的环**。
2. **客户端的相位机是空的。** `thecollectorbase.ot` 里是字面意义的 `StateMachine {}`，整条 `extends` 链扫 `set_state`/`set_shared_state` **0 命中**；`MonsterConditionalEffectPacksKey` 为 None（9 条条件行全是 Heist / IceSapling 之类，无 Maven 行）→ **客户端里没有狂暴条件**。这和灭界者完全同构。
3. **变体切换的那一刀只有一招之差。** `9018 TheMaven`（1755、MTK 2984）vs `9019 TheMavenEnraged_`（3240、MTK 2985），三个 `.ot` 桩全是 142 字节、全部 extends 同一个 `TheCollectorBase`，`.act`/`.ao`/`TagsKeys` 完全一致——**技能差集只有一个**：`11734 MavenRotatingBeams`（狂怒）与 `11735 MavenRotatingBeamsBackwards`（试炼场）。而且两者都解析到**同一个** `ActiveSkill 1696 maven_rotating_beams` / `ActionType 1099`，**所以「反向」纯粹是服务器侧**。`read-in-build`。
   → 关键反面证据：`TheMavenEnraged` 在 `client.db` 里**只**出现在 `MonsterTypes 2985`、`MonsterVarieties 9019` 和 3 张项目派生表；**没有任何区域、刷怪表、召唤表、OnDeath 边指向它**。所以「她怎么从普通变狂怒」在客户端**没有边**（`not-established`）；而同族的轨道核心 `9023` 是**在同一个技能表里同时给了 `Explode` 与 `ExplodeEnraged`**——两种模式客户端都有，本体用换变体、小怪用原地切。
4. **修正一条常识**：地图支援版贤主（`9026/9027/9029`）确实 `MovementSpeed 0` + 无血条，但 `9028 TheMavenMapSupporter` 是 `MovementSpeed 40`、`ObjectSize 2` 的**另一个变体**（不同 `.act`）。而且她是**在地图 Boss 还活着的时候在场**（治疗/护盾/注魔/削弱/衰变都只有在 Boss 活着时才有意义），「打完才出现」不成立——打完发生的是**见证记录**。`MavenDialog` 第 18 行名字就叫 `MavenWitnessPhaseTransition`，客户端给一句「相位转换」的台词留了名，却没有转换数据。

### 11.2 贤主的技能与动画（已取全）

- 本体 20 招、狂怒 21 招、试炼 22 招；脑 16 招；轨道核心 5 招；虚空沙核心 2 招；地图支援版 12 招。
- **旋转光束只在狂怒/试炼变体里**（`MavenRotatingBeams`，1 万 ms 冷却、10 s 持续、`maven_rotating_beams_speed = 16`）——**这是「进入狂怒阶段才出现横扫光束」的一手数据证据**。
- 记忆游戏三档（`MavenMemoryGame` / `2` / `3`），冷却 **60 秒**，`upheaval_number_of_spikes = 3`，持续 12 s。
- 脑的招牌：`MavenBrainIonCannon`（倍率 **25.0**，全场最高）、蓄力光束（倍率 0.06，单道 −110°，重复 0.5 s）、弹幕三档、减速弹。
- `TheCollector.act` 26 个动画；记忆游戏段是 `memory_start_01 → memory_channel_chill_01 → memory_chill_to_angry_01 → memory_channel_angry_01 → memory_finish_01` 五段。
- `MavenBrainBoss.act` 21 个动画：`SpellAreaOfEffect = ion_cannon_01`、`SpellProjectile = epic_barrage_01`、`SpellProjectileFire = epic_beam_01`。
- 特效：`Maven/` 树 500 路径（231 `.pet` + 74 `.ao` + 56 `.mat`），配色纯青 `(0,1,1,1)` × 946 发射器实例，`AdditiveBlend` × 319；脑心爆炸光束 0.00 s 起 → 3.96–4.48 s 爆发（约 4 s 引导）。

明细见 `notes/C-skills.md`（1,607 行）、`notes/B-animation.md`（1,721 行）、`notes/D-actions.md`、`data/skills.json`、`data/animations.json`。

---

## 12. 工作产物与复算方式

| 文件 | 内容 |
|---|---|
| `notes/F-wiki-eater.md` | 灭界者：维基侧（305 行，201 条，逐条带 URL） |
| `notes/F-skills-eater.md` | 灭界者：技能与数值表（448 行） |
| `notes/G-animation-eater.md` | 灭界者：动画与特效（9 张 `.act`、201 个特效资源） |
| `notes/H-actions-eater.md` | 灭界者：11 个动作类、逐类分类与未定项 |
| `notes/A-wiki.md` | 贤主：维基侧（命名订正的原始出处） |
| `notes/B-animation.md` | 贤主：动画与特效（1,721 行，110 个动画） |
| `notes/C-skills.md` | 贤主：技能与数值（1,607 行，163 个技能实例） |
| `notes/D-actions.md` | 动作类空壳的方法论结论（两族共用） |
| `notes/E-phases.md` | 贤主：竞技场、相位、召唤图（903 行） |
| `data/eater-skills.json` | 灭界者：32/37 个 skills + 推导值 |
| `data/eater-animations.json` | 灭界者：`{"act","effects","files"}` |
| `data/eater-actions.json` | 灭界者：11 个动作 + 38 行解析链 + `not_established` |
| `data/skills.json` / `animations.json` / `actions.json` / `phases.json` | 贤主：同结构 |

**复算方式**（不需要客户端也能重跑）：

```bash
# 1) 技能表与推导值
python F:/LocalExile-RE-Database/Tools/re/out/maven/dump_eater.py     # -> eater-skills.json / F-skills-eater.md
# 2) 动画与特效（先 dotnet build ggdump）
dotnet run --no-build --project F:/LocalExile-RE-Database/scripts/re/ggdump -- Client <out> \
  "metadata/monsters/atlasinvaders/consumemonsters/consumeboss.act"   # 其余路径见 G 笔记 §1
# 3) 动作类
python -I -X utf8 F:/LocalExile-RE-Database/scripts/re/re_db_decomp.py src <VA>   # VA 见 H 笔记 §1
# 4) 数据库门禁（本次已跑，均通过）
cd F:/LocalExile-RE-Database && python -I scripts/re/re_db.py check && python -I scripts/re/re_db.py golden
```

**门禁状态**：`check` → `the database agrees with its sources`；`golden` → `all 38 question(s) answer what the documents say`。

**下一步能显著提高确定性的两件事**（本文所有 `not-established` 都归到这两条）：

1. **Wire 捕获**一次完整战斗（`0x2bb` 创建包给出真实 max life；动作的几何描述符给出触手/光束数量与角度）——能一次性填掉：血量 3.93 倍缺口、甜甜圈/图案半径、相位阈值与球数。
2. **起客户端实机截帧**（`scripts/dev/live.ps1` + `probe.py`）——能验证「披萨旋转」的视觉呈现与触手的出土表现，这些目前只有 `.act`/`.epk` 的名字作为间接证据。
