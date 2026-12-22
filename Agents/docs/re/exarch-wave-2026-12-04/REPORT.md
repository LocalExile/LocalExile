# 焚界者（The Searing Exarch / 社区「红王」）：完整机制、战斗流程、技能表、动作与动画特效

Build **3.29.3c**（release，build 327984）· 客户端 `F:\LxClient\Game.patched.exe` · 数据表 `F:\local exile\data\client.db`（1000 张已解码表）· 资源层 `F:\LocalExile-RE-Database\data\re.db` · 反编译层 `data/decomp.db`

证据四档沿用项目纪律，**每一条结论都标一档**：

| 等级 | 含义 |
|---|---|
| `read-in-build` | 客户端自己的表 / 文件里**读出来的行或字面**（带表名 + `_row`，或文件路径 + 原文） |
| `read-in-disassembler` | 反汇编 / 反编译体里读到的指令（带 VA + 锚点字节） |
| `inferred-from-caller` | 只看到调用点 / 只由别的数据推出，没直接读到 |
| `not-established` | 证据不足，**写明缺什么** |

派生量（毫秒除 1000 等）在表里标 **`derived`**，与被读到的原值分开。

---

## 0. 先说方法：这次比上一轮（灭界者）多了一把钥匙

灭界者那一轮（`Agents/docs/re/atlas-boss-wave-2026-12-04/REPORT.md`）最诚实的一句话是它的 §6.1：
`.act` 的**槽名 ↔ 招式**对应关系只能「按语义最接近**推断**」，因为 32 个 GE 里只有一个（`Melee`）
的 `ActionType.Id` 与 `.act` 槽名逐字相同。那一轮把这件事标成 `inferred`。

**焚界者不一样。他的招式与动画槽是硬链接的，有两条独立证据同时指向同一个槽：**

```
通路一（数据）：GrantedEffects.Animation  →  Animation._row  →  Animation.Id
通路二（文件）：CleansingBoss.act 里那个槽名下的 clip
```

`GrantedEffects.Animation` 是一个**行号**，指向 `Animation` 表；而 `Animation.Id` 这个字符串**就是**
`monster_contact_clips.pool` 与 `.act` 里用的槽名。三条表 / 文件在同一个字符串上闭合，没有哈希、没有猜测：

| GrantedEffect | `_row` | `Animation` 行号 | `Animation.Id` | `.act` 槽名 | 该槽下的 clip |
|---|---|---|---|---|---|
| `EASCleansingBossBugBarrage` | 8250 | 24 | `SpellProjectileFire` | `SpellProjectileFire` | `bug_barrage_01` |
| `EASCleansingBossMurderLantern` | 8251 | 32 | `SpellAreaOfEffectFire` | `SpellAreaOfEffectFire` | `lantern_01` |
| `DTTCleansingBossDashSlash` | 10553 | 86 | `DodgeForward` | `DodgeForward` | `dash_01` |
| `SummonMovingFlameWall` | 12182 | 28 | `SpellProjectileUpwardFire` | `SpellProjectileUpwardFire` | `summon_flame_wall_01` |
| `PushMovingFlameWall` | 12183 | 29 | `SpellProjectileUpwardCold` | `SpellProjectileUpwardCold` | `push_flame_wall_01` |

`read-in-build`（`GrantedEffects`、`Animation`、`monster_contact_clips`、`CleansingBoss.act` 四处一致；
原始 `.ao` 里 8 个带事件的 clip 共 **54 个事件**与数据表**逐个时间点相同**，见 §5.3）。

**而且顺着这条链落下一个更硬的闭合**：这 5 个 effect 的 `GrantedEffects.CastTime` 与 clip 长度**逐一相等**

| effect | CastTime | clip 长度 |
|---|---|---|
| BugBarrage | 4000 ms | 4000 ms |
| MurderLantern | 6000 ms | 6000 ms |
| DashSlash | 1333 ms | 1333 ms |
| SummonMovingFlameWall | 2500 ms | 2500 ms |
| PushMovingFlameWall | 2000 ms | 2000 ms |

两张互不相干的表 5 次给出同一个数字。**结果**：这些招式没有「拉伸」，也没有 slow span，
所以客户端那条非线性播放模型退化成了恒等 —— **命中时刻 = clip 里的 contact 毫秒数**，
可以直接当秒数读。这就是本报告能给出「第 5.112 秒炸」这种精度的原因。

---

## 1. 身份：焚界者 = The Searing Exarch，内部代号 `CleansingBoss`

### 1.1 三个「原始侵略者 / 异界入侵者」不要混

| 中文 | English | 内部 metadata | 竞技场 | 竞技场 Id |
|---|---|---|---|---|
| **焚界者**（社区「红王」） | **The Searing Exarch** | `Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss` | **Absence of Patience and Wisdom**（无耐亦无智） | `MapWorldsPrimordialBoss3` |
| 灭界者（社区「蓝王」） | The Eater of Worlds | `.../ConsumeMonsters/ConsumeBoss` | Absence of Symmetry and Harmony | `MapWorldsPrimordialBoss4` |
| 贤主 | The Maven | `Metadata/Monsters/MavenBoss/TheMaven` | Absence of Mercy and Empathy | `MavenBoss` |

依据：中文名「焚界者」与竞技场「无耐亦无智」由 poedb 中文页给出（`https://poedb.tw/cn/The_Searing_Exarch`）；
内部 metadata 与竞技场绑定在本机客户端表里直接读到 —— `WorldAreas` 行 **1300** 的
`Bosses_MonsterVarietiesKeys = [9588]` 只指向 `CleansingBoss`。`read-in-build`。

> 注意：**贤主（Maven）在这场战斗里确实会出现**，但不是在 `Bosses_MonsterVarietiesKeys` 里 ——
> 她是在陨石阶段的**脚本演出**，见 §4.7 与 §6。这是本报告唯一一处「数据 + 社区 + 内部命名」三方吻合的机制。

### 1.2 Boss 本体（`MonsterVarieties` 行 9588）

| 字段 | 值 |
|---|---|
| `Id` | `Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss` |
| `Name` | `The Searing Exarch` |
| `MonsterTypesKey` | **3114** |
| `ACTFiles` / `AOFiles` | `CleansingBoss.act` / `CleansingBoss.ao` |
| `AISFile` | `.../CleansingBoss.ais` —— **但 GGPK 里没有任何 `.ais` 文件**（见 §8.4） |
| `MovementSpeed` | **37** |
| `ObjectSize` | 4 |
| `MinimumAttackDistance` / `MaximumAttackDistance` | **4 / 20** |
| `ExperienceMultiplier` | 200 |
| `DamageMultiplier` | **260** (%) |
| `LifeMultiplier` | **1430** (%) |
| `AttackSpeed` | **1500** ms |
| `Stance` | **`stance2`**（出生就在 stance2，见 §5.1） |
| `AilmentThreshold` | **301** |
| `BossHealthBar` | **1** |
| `MonsterSegmentsKey` | **NULL** |
| `GrantedEffectsKeys` | 16 项，见 §3 |
| `ModsKeys` | `[4134, 4686, 23585, 32441]` |
| `HASH16` | 60609 |

`read-in-build`（`MonsterVarieties._row 9588`）。

`CleansingBossGauntlet`（行 **9589**）是**逐字节克隆**：同 `.act`、同 `.ao`、同 contact profile 2129、
同 16 个 granted effect，唯一差别是 `ModsKeys` 多一项 `4121`。`read-in-build`。

### 1.3 对象类型继承链（`read-in-build`，文件全文）

```text
CleansingBoss.ot
  extends "Metadata/Monsters/AtlasInvaders/AtlasInvaderBossBase"
      extends AtlasInvaderMonsterBase → Metadata/Monsters/Monster
                                     + Metadata/Monsters/BossLight
                                     + Metadata/Monsters/BossLifeBar
```

`AtlasInvaderBossBase.ot`（524 字节）只加两件事：

```
Life  { corpse_usable = false }          # 不留尸体，尸体类技能用不上
Stats { set_additional_life_scaling_index = 8 }
```

`AtlasInvaderMonsterBase.ot`（490 字节）再加：

```
BaseEvents { set_is_primordial_influenced = true }
StateMachine { define_shared_state = "visible;" }
Stats { map_related_item_drop_chance_+%_final_from_league = -70 }
```

即：整个原始侵略者族带 primordial 影响，且联盟掉落表里被扣 **70%**。`read-in-build`。

---

## 2. 竞技场、入口与进不去的门

### 2.1 常规战：Absence of Patience and Wisdom

| 项 | 值 | 来源 |
|---|---|---|
| `WorldAreas._row` | **1300** | `read-in-build` |
| `Id` / `Name` | `MapWorldsPrimordialBoss3` / `Absence of Patience and Wisdom` | 同上 |
| `Act` / `AreaLevel` | 11 / **84** | 同上 |
| `TopologiesKeys` | `[1854]` → `EndGamePrimordialBoss3_1` | 同上 |
| 地形 | `.dgr` = `Metadata/Terrain/EndGame/MapAtlasPrimordial/PrimordialBoss3/Graphs/primordial_boss_3.dgr` | `read-in-build` |
| **`TSIFile`** | **空**（这一族**没有 `.tsi` / `.rs`**，与贤主/其他图不同） | `read-in-build` |
| `Bosses_MonsterVarietiesKeys` | **`[9588]`**（只有焚界者一个） | 同上 |
| **`Monsters_MonsterVarietiesKeys`** | **`[]`（空表）** | 同上 |
| `IsMapArea` / `IsUniqueMapArea` | 1 / 1 | 同上 |
| `EnvironmentsKey` | 750 | 同上 |
| `ModsKeys` | **`[7490]`** = `MapCannotGainOrLoseExperience` | 同上 |
| 载入图 | `Art/Textures/Interface/LoadingImages/KaruiEndgameTown.dds` | 同上 |

**结构性事实（`read-in-build`）**：这个竞技场**没有小怪池**。场上除 Boss 之外的一切 ——
陨石、火焰墙、贤主、以及 Uber 的熔岩牛头人 —— 要么由 Boss 自己的技能召唤，要么是脚本 / 场景物。
这直接解释了为什么这场战斗看起来是「纯招式搏斗」而不是「清怪 + Boss」。
它同时也是「加怪」这件事在客户端侧**没有任何支撑**的证据：想加小怪必须走技能，
不能在竞技场表里塞。

场上的 `Mods` 行 **7490** 已解出：`map_player_lose_no_experience_on_death = 1` +
`map_no_experience_gain = 1` —— 即**死亡不掉经验、击杀不给经验**。
这与 poewiki 的描述逐字一致。`read-in-build` + `[WIKI]`。

### 2.2 ⚠ 重要更正：Uber **不是另一个竞技场**，是同一张图换个等级

本条更正了第一版的两处结论，并把 §9 的两个冲突直接解掉。**`MapDeviceRecipes` 表把三种入口写得很清楚**（`read-in-build`）：

| `MapDeviceRecipes._row` | `Id` | 消耗物 | `WorldArea` | **`AreaLevel`** | `Mods` |
|---|---|---|---|---|---|
| **49** | `CleansingFireBossQuest` | `[4679]`（任务版） | **1300** | **83** | `[]`（`QuestFlag` 987） |
| **50** | `CleansingFireBoss` | `[4680]` | **1300** | **84** | `[]` |
| **60** | **`UberBossExarch`** | **`[4185,4185,4185,4185]`** | **1300** | **85** | **`[8721]`** |

三条**全部指向 `WorldAreas` 行 1300**，只有等级和消耗物不同。因此：

- **Uber 就是同一只怪、同一个场，等级 85。** 没有「另一只 Uber 怪」，也没有「另一个 Uber 场」。
- **Uber 要 4 个碎片**（`RecipeItems` 是 4 个 `4185`），**不是 5 个**。§9#1 就此结案：
  poedb 那段旧文（"Using 4 of these fragments"）是对的，wiki/maxroll 的「5」是错的。
- **Uber 场等级是 85**，不是 87。§9#3 结案：87 是被误读的那个宝库。

**`UberSearingExarchVault`（`WorldAreas` 行 286，"Archive Reliquary"，87 级）不是战斗场，是宝库。**
证据：`Bosses_MonsterVarietiesKeys = []`、没有竞技场 topology、内含 `UniqueChests` 33
`ForgottenReliquarySearingExarch`、并挂了 `Mods 7489 MapNoExiles`（`map_no_exiles = 1`）。
它由 `MapDeviceRecipes` 行 **21** 用 **Archive Reliquary Key**（`BaseItemTypes` 3076）开，
文案是 `ItemDescriptionVaultKeySearingExarch`（行 5661）：
**"Travel to the Archive Reliquary by using this item in a personal Map Device. Can only be used once."**
—— 那是**打完 Boss 去开箱**的地方，不是打 Boss 的地方。`read-in-build`。

`QuestUberExarchDefeated`（行 6391）= **"kill The Uber Searing Exarch"**。

### 2.3 怎么进（游戏自己的文案，`read-in-build`）

| `ClientStrings._row` | Id | 原文 |
|---|---|---|
| 6170 | `ItemFunctionCleansingFireBossMap` | **"Open portals to Absence of Patience and Wisdom by using this item in a personal Map Device."** |
| 896 | `ItemFunctionCleansingFireMap` | "Open portals to **Polaric Void** by using this item…"（那是黑星的场，同一种碎片体系） |
| 6190 | `ItemFunctionCleansingFireAlteration` | "Allows you to pursue The Searing Exarch by adding its influence to a map from your Map Device." |
| 6020 | `MapDeviceWindowCleansingFireOptionPopup` | "Alter your perception so that you can detect the influence of The Searing Exarch in this map." |
| 6021 | …`Active` | "Complete this map to advance closer to The Searing Exarch." |
| 6139 | `AtlasProgressPopupCleansingFireInfo` | "Defeat Tier {0}+ Searing Exarch monsters to advance your pursuit. Defeat the map boss of the {1}th and {2}th influenced maps to receive an invitation to battle." |
| 6129 | `AtlasProgressPopupCleansingFire` | "Searing Exarch Progress: {0}/{1}" |
| 3721 | `ModDescriptionLineCleansingFireImplicit` | "Searing Exarch Implicit Modifier ({0})" |

即：地图装置上用「净化之火」影响推 28 张图拿到**邀请（Incandescent Invitation）**，
开 Boss 门；Uber 用 **4 个 Blazing Fragment**，场不变、等级 85。

### 2.4 竞技场规则与硬性「不能」项

**Uber 唯一的一条区域 Mod（`MapDeviceRecipes` 行 60 的 `Mods [8721]`，已解出）**：

| Mod | stat | 值 | 含义 |
|---|---|---|---|
| **8721 `UberBossKeyImplicit`** | 16366 `map_monster_damage_taken_+%_final_from_atlas_keystone` | **−70** | **Uber 里的怪物受到少 70% 伤害** |

`read-in-build`。**这条把 §9#4 结掉了**：maxroll 说的 "Area Mod: Monster take 70% less Damage"
**是真的**，只是它不在怪物 stat 里，而是**钥匙带的区域 Mod**。这也解释了为什么 Uber 血量看起来更「厚」。

即：**Uber 的难度一半来自这条 −70% 承伤，一半来自等级 85 的技能行**（弹幕 1→3 发、伤害 −20%→+30%）。

Boss 身上挂的 4 个 Mod（`ModsKeys`，`read-in-build`，已把 stat id 解出名字）：

| Mod 行 | Id | 实际效果 |
|---|---|---|
| 4134 | `MonsterMapBoss` | `monster_slain_experience_+%` **+100**、`monster_dropped_item_rarity_+%` **+15000** |
| 4686 | `CannotBeSlowedBelowValueBosses` | `hellscape_boots_action_speed_+%_minimum_value` = **−50** → **动作速度最多只能被压到 50%** |
| 23585 | `StunRepeatImmunityMapBossSuper` | `cannot_be_stunned_while_stunned` = 1、`cannot_be_stunned_for_ms_after_stun_finished` = **4000** → 眩晕结束有 **4 秒**不能再被眩晕 |
| 32441 | `PinnacleAtlasBoss` | 无 stat，纯标记（「这是 pinnacle atlas boss」） |
| 4121（仅 Gauntlet） | `MonsterGauntletRuinEnabled` | `monster_gauntlet_ruin_enabled` = 1 → 启用 **Ruin** |

**「动作速度不能低于 50%」是这一族 Boss 的核心防御口径**：冰缓 / 时空锁链这类减速对它**只有一半效果**。
`read-in-build`（`Mods` + `Stats` 两表联接）。

**另有一条不在 `ModsKeys` 里的**：`Special_ModsKeys` 行 **7475** = `ImmuneToKnockback`
（`cannot_be_knocked_back`）—— 他**免疫击退**。`read-in-build`（`MonsterVarieties._row 9588` 的
`Special_ModsKeys` 列，第一版漏了这一列）。

**所以他的四条硬防御是**：动作速度下限 50%、眩晕后 4 秒免疫、免疫击退、不留尸体。
四条都读自表，没有一条是从攻略抄的。

---

## 3. 数值面板

### 3.1 本机可复算链（并标出它复算不出来的部分）

```
DefaultMonsterStats[DisplayLevel=84].MonsterLife
MonsterVarieties.LifeMultiplier              = 1,430 (%)  → ×14.30
set_additional_life_scaling_index = 8  →  PrimordialBossLifeScalingPerLevel
```

`read-in-build`。**但本报告不把复算值当结论**，理由与灭界者那份相同：客户端表里缺一层放大，
复算与公开解析值对不上，硬凑就是编数字。所以：

**对外引用一律用公开解析值，并标明它是公开值**；本机复算只用来核对**相对权重**（谁的倍率高）。

### 3.2 公开解析值（poedb，84 级，`[DATA]`，未含地图词缀）

| 字段 | 值 |
|---|---|
| 生命 | **42,002,733** |
| 能量护盾 | **116,295** |
| 护甲 | **99,834** |
| 闪避 | 12,180 |
| 每击伤害 | **2,823** |
| 法术伤害 | 4,213 |
| 命中 | 1,076 |
| 攻击时间 | **1.005 s** |
| 经验 | 145,750 |
| **召唤物**生命 / ES / 伤害 | **7,938,297** / 21,979 / 2,394 |
| 异常阈值 | 4,155,333 |
| 冰缓/感电/焦灼阈值 | 13,139 |

**抗性（poedb 与本机 `MonsterResistances` 口径一致）**：火 **50** / 冰 **50** / 电 **50** / 混沌 **30**。

**类型倍率**（`MonsterTypes` 3114）：生命 **1430%**、能量护盾自生命 **50%**、闪避 **+50%**、
异常阈值 **301%**、伤害 **260%**、命中 100%、暴击 **+5%**、暴击加成 **+130%**、
攻击距离 4~20、攻击时间 1.5 s、**伤害浮动 ±0%**、经验 200%、物理转元素 **300%**。

**「±0% 伤害浮动」这一条很要紧**：`DamageSpread = 0` 意味着他的每一击是**定值**，
不存在「这发小那发大」的运气成分 —— 挨一下等于精确知道自己掉了多少。`read-in-build`。

**没有 85 级（Uber）完整数值表**。poedb 只发布 84 级行。**不要把 42,002,733 说成 Uber 血量。**
`not-established`（缺的是 85 级缩放表或 wire 捕获）。

### 3.3 阶段性伤害免疫（唯一有文档的免疫）

> "The Searing Exarch is now immune to damage during their **Fires of a Thousand Suns** phase." —— **3.17.1 patch note `[WIKI]`**

这不是一条 stat，它是**阶段行为**。社区侧独立佐证：「the Exarch becomes invulnerable and sends lines of meteors
across the arena」。所以：陨石阶段 = **他无敌 + 场上铺满火线**，玩家在这一段不能输出，只能过线。
`[WIKI]` + `[COMM]`；客户端表里没有对应字段，`not-established` 到数据层。

---

## 4. 技能表：16 个 granted effect，一个不多

`MonsterVarieties._row 9588` 的 `GrantedEffectsKeys` 正好 16 项。下表是**完整清单**，
顺序即数据顺序，`CastTime` / 冷却 / 冷却组 / 倍率 / 动作类**全部逐项读出**。
（冷却组是「同一组共用一个冷却计时器」的编号，36 = 无冷却默认组。）

| # | GE | Id | CastTime | 冷却 | 冷却组 | `BaseEffectiveness` | 动作类（`ActiveSkills`） | 动画槽 |
|---|---|---|---|---|---|---|---|---|
| 1 | 422 | `MeleeAtAnimationSpeedFireUnique` | 1000 | 0 | 36 | 0 | `Melee` | `Melee` |
| 2 | 3628 | `SSMUberExarchMinotaur` | 1000 | 0 | 36 | 1.0 | `SummonSpecificMonsters` | — |
| 3 | 4563 | `MMSCleansingBossBugBarrage` | 1000 | 0 | 36 | **2.33** | `MonsterMortar` | —（投射物） |
| 4 | 7372 | `GACleansingBossDashSlash` | 1000 | 0 | 36 | 1.0 | `GeometryAttack` | — |
| 5 | 7396 | `GSCleansingBossLanternExplosion` | 1000 | 0 | 36 | **5.6** | `GeometrySpell` | — |
| 6 | 7397 | `GSCleansingBossLanternExplosionUber` | 1000 | 0 | 36 | **5.6** | `GeometrySpell` | — |
| 7 | **8250** | **`EASCleansingBossBugBarrage`** | **4000** | **10000** | **2** | 1.0 | `EmptyActionSpell` | **`SpellProjectileFire`** |
| 8 | **8251** | **`EASCleansingBossMurderLantern`** | **6000** | **22000** | **3** | 1.0 | `EmptyActionSpell` | **`SpellAreaOfEffectFire`** |
| 9 | 10553 | `DTTCleansingBossDashSlash` | **1333** | **3000** | 36 | 1.0 | `DashToTarget` | **`DodgeForward`** |
| 10 | 12177 | `CleansingFireWall` | 2200 | **75000** | **2** | **4.0** | `CleansingFireWall` | — |
| 11 | 12178 | `CleansingFireWall2` | 2200 | **75000** | **3** | **4.0** | 同上 | — |
| 12 | 12179 | `CleansingFireWall3` | 2200 | **75000** | **4** | **4.0** | 同上 | — |
| 13 | 12180 | `CleansingFireWall4` | 2200 | **75000** | **5** | **4.0** | 同上 | — |
| 14 | 12181 | `CleansingFireWall5` | 2200 | **75000** | **6** | **4.0** | 同上 | — |
| 15 | 12182 | `SummonMovingFlameWall` | **2500** | **15000** | 36 | **2.6** | `SummonMovingFlameWall` | **`SpellProjectileUpwardFire`** |
| 16 | 12183 | `PushMovingFlameWall` | **2000** | **1000** | 36 | 1.0 | `PushMovingFlameWall` | **`SpellProjectileUpwardCold`** |

`read-in-build`（`MonsterVarieties`、`GrantedEffects`、`GrantedEffectsPerLevel`、`ActiveSkills` 四表联接）。

### 4.1 三条一眼能看出、但很少被写进攻略的结构事实

**（a）招牌招式全部成对：一个「零伤害姿态」+ 一个「伤害本体」。**

`EAS*` 三条（`EASCleansingBossBugBarrage`、`EASCleansingBossMurderLantern`）的
`GrantedEffectStatSets` 里**只有** `action_attack_or_cast_time_uses_animation_length`（stat 12730），
**一点伤害都没有**；真正的伤害在同族的 `MMS*` / `GS*` / `GA*` 里。
这就是为什么「他有 4 秒前摇却打不到人」——那 4 秒**本来就是一个独立的、零伤害的姿势技能**。
`read-in-build`（两张 stat set 对比）。

**（b）五个陨石档位各自占一个独立冷却组，而前两档分别与「弹幕」「灯」**共用**冷却组。**

| 冷却组 | 成员 |
|---|---|
| **2** | `CleansingFireWall`（75 s）+ **`EASCleansingBossBugBarrage`（10 s）** |
| **3** | `CleansingFireWall2`（75 s）+ **`EASCleansingBossMurderLantern`（22 s）** |
| 4 | `CleansingFireWall3`（75 s） |
| 5 | `CleansingFireWall4`（75 s） |
| 6 | `CleansingFireWall5`（75 s） |

`read-in-build`。**推论（`inferred`）**：组内共用计时器意味着
「放了 1 档陨石 → 弹幕 75 秒内放不出来」「放了 2 档陨石 → 灯 75 秒内放不出来」。
即**陨石档位的升级会临时「吃掉」对应的常规招式**；而 3~5 档不与任何招共用，
所以最深处他会一边放满屏陨石、一边把常规招式全放回来。这条是把冷却组当证据推出来的，
不是读到某个字段明说，故标 `inferred`。

**（c）Uber 与常规共用同一张表。** 16 项里 5 项是 Uber 相关（`...Uber` 两条 +
`SSMUberExarchMinotaur` + 5 个陨石档），全都写在**基础变体**的技能表里。
所以「Uber 难度」不是另一只怪，而是同一只怪被放行使用哪一档。`read-in-build`。
（`CleansingBossGauntlet` 也只是同一行加一个 Mod，见 §1.2。）

### 4.2 招式清单（按玩家的叫法排，附内部名）

| 玩家叫法 | 内部技能 | 一句话 | 有伤害？ |
|---|---|---|---|
| 普攻 | `MeleeAtAnimationSpeedFireUnique` | 两段近战，75% 物理转火 | ✅ |
| 冲撞 / 冲刺斩 | `DTTCleansingBossDashSlash` → `GACleansingBossDashSlash` | 位移突进，命中记在 GA | ✅（GA 那半） |
| 「Annihilation!」弹幕 / 迫击炮 | `EASCleansingBossBugBarrage`（姿态）→ `MMSCleansingBossBugBarrage`（本体） | 42 发 50 ms 一发 | ✅（MMS 那半） |
| 「Incineration!」灯 / 大圈爆炸 | `EASCleansingBossMurderLantern`（姿态）→ `GSCleansingBossLanternExplosion` | 6 秒蓄，第 5.112 秒炸 | ✅（GS 那半，中心 ×4） |
| 「Disintegration!」火焰墙 | `SummonMovingFlameWall` + `PushMovingFlameWall` | 召一面墙，然后一直推它 | ✅（墙本体） |
| 「The fires of a thousand suns!」陨石线 | **`CleansingFireWall` 1~5** | 一排排陨石横扫全场，贤主开洞 | ✅ |
| 召唤熔岩牛头人 | `SSMUberExarchMinotaur` | 只召 1 只，父死子死 | —（召唤） |
| 传送 | `.act` 的 `ChargeStart`/`Charge`/`ChargeEnd` | 三段式瞬移，没有独立 GE | — |

> **⚠ 陷阱，必须写在最前面**：`CleansingFireWall` **不是**火焰墙。它的 stat 自己证明它是**陨石线**
> （见 §4.6）。真正的火焰墙是 `SummonMovingFlameWall` + `PushMovingFlameWall`。
> 按内部名去匹配「flame wall」会直接匹配错。

---

## 5. 逐技能：机制、几何、动作、特效、伤害、时序

伤害口径说明：`BaseEffectiveness` 是**非宝石技能**的倍率列（`GrantedEffectStatSets.BaseEffectiveness`）。
本报告**不用它复算绝对伤害**（理由见灭界者那份 §4.0：缺 `BaseResolvedValues` 解析表），
只用它做**同一 Boss 内部的相对权重**；绝对伤害一律引公开解析值并标 `[DATA]`。

### 5.1 入场：`stance2` → `ChangeToStance1`（三段闭合，`read-in-build`）

Boss 出生 `Stance = stance2`（`MonsterVarieties`）。`.ot` 与 `.act` 同时说了接下来发生什么：

```text
.ot  : Actor { basic_action = "ChangeToStance1" }
      client.Actor { create_stance2 = { AddAttached( '.../on_act_idle_intro_01.ao', <root> ); }
                     on_start_ChangeToStance1 = { DetachAllOfType( '.../on_act_idle_intro_01.ao' ); } }

.act : stance stance2 {
            Idle = "idle_intro_01" subanim "…/TheCleansingFireRobe.ao" "emerge_01";
            ChangeToStance1 = "emerge_01" subanim "…/TheCleansingFireRobe.ao" "emerge_01"
                              effect "…/CleansingFire/ao/on_act_emerge_01.ao" "animate";
        }
```

**读法**：他出生时给 `<root>` 骨骼挂一个 `on_act_idle_intro_01.ao`（入场特效），
`basic_action` 是 `ChangeToStance1` —— 于是上电第一件事就是播 `emerge_01`（出土），
同时把那个入场特效摘掉。**入场是「先挂特效 → 播 emerge → 摘特效」的三段**，不是一段动画。
`read-in-build`（`.ot` + `.act` 原文）。

**而且：他只有两个 stance，没有第三个。** `CleansingBoss.act` 里除根块外**只有 `stance stance2` 一个块**，
整个文件（以及 `.ot`）**没有任何 `stance3` / `ChangeToStance3`**。
这跟灭界者形成对比 —— 灭界者的终极（pizza spin）就长在 `stance3` 里。`read-in-build`（`.act` 全文 + `.ot` 全文）。

**这条阴性结论有实际用处**：它说明**焚界者没有「形态切换式」的相位**。
他的相位只能靠「哪些技能被放行」来体现（§6.4），不能靠模型/动画状态机来体现。
想找一个 `stance3` 里的终极招是找不到的 —— 因为根本没有。

### 5.2 普攻（`MeleeAtAnimationSpeedFireUnique`，GE 422）

| 项 | 值 |
|---|---|
| stat set | 435：constant `skill_physical_damage_%_to_convert_to_fire` = **75** |
| `BaseEffectiveness` | **0**（这一列对他没用） |
| 动画槽 | `Melee`，`.act` 里 = `attack_01` **then** `attack_02`（两段连击） |
| clip 长度 | `attack_01` **1500 ms** |
| **命中时刻** | **3 个伤害窗口**，见下表（`.ao` 的 `melee_data`，`read-in-build`） |

**命中几何**（这是灭界者那份**没有**的东西 —— 他的 `.ao` 里直接带 `melee_data`）：

`attack_01`：

```json
"melee_data": { "damage_patterns": [{
    "shape": "Cone",  "direction": "Right",
    "key_frames": [[0.3743019998073578, 0.0], [0.463687002658844, 1.0]],
    "width": 23.121000289916993, "angle": 2.9496099948883058, "length": 219.6529998779297 }]}
```

- **锥形**，朝右，半角 **2.9496 rad ≈ 169°** → 约 **338° 的锥**，即「一整圈砍掉一个缺口」
- 长度 **219.65** 单位、宽度 **23.12**
- **生效窗口 0.3743 s → 0.4637 s（89 ms 的渐入）**

`attack_02`（`then` 的第二段）：

```json
"damage_patterns": [
 {"shape":"Rectangle","key_frames":[[0.2737430036067963,0.0],[0.3016760051250458,1.0]],
  "rotation": 0.3316130042076111,"width":180.0,"length":240.0,"local_offset":[-31.0,0.0]},
 {"shape":"Rectangle","key_frames":[[0.5029240250587463,0.0],[0.5380120277404785,1.0]],
  "rotation":-0.3316130042076111,"width":180.0,"length":240.0,"local_offset":[ 31.0,0.0]}]
```

- **两个矩形**，互为镜像（`rotation ±0.331613 rad = ±19°`），各 **180 × 240** 单位，横向偏 **∓31 / ±31**
  —— 第二段不是突刺，是**交叉的 X 形横砍**
- 生效窗口：**0.2737 → 0.3017 s（28 ms）** 与 **0.5029 → 0.5380 s（35 ms）**，两个离散判定相隔 0.23 s

**所以一次 `Melee` 动作总共落 3 个伤害窗口**：1 个锥（0.374–0.464 s）+ 2 个矩形（0.274–0.302 s、0.503–0.538 s）；
后两个的时间相对于 `attack_02` 自己起播。`read-in-build`。

**手感含义**：`240` 单位 ≈ **2.4 米**（同一套单位也出现在 socket `aux_melee @ 0 0 -260.489`），
所以这是个**在 2.2~2.4 米内打得着你**的近战 Boss —— 比模型看起来的接触距离远。

> **勘误**：第一版把近战命中时刻标成 `not-established`，理由是 `monster_melee_clocks` 的
> `contact` 列是 NULL、`clock = 1`。**那个理由只对「contact 表」成立**；`.ao` 的 `Melee` 段
> 用 `melee_data.damage_patterns.key_frames` 完整给出了窗口。**结论改判为 `read-in-build`。**

伤害：公开值 **5604** 基础、**75%** 攻击伤害（少 25%）。`[DATA]`。

### 5.3 冲撞斩（`DTTCleansingBossDashSlash` → `GACleansingBossDashSlash`）

| 项 | 值 | 证据 |
|---|---|---|
| CastTime | **1333 ms** | `GrantedEffects` 10553 |
| 冷却 | **3000 ms**，组 36 | `GrantedEffectsPerLevel` |
| 动作类 | `DashToTarget` | `ActiveSkills` 1477 |
| 动画槽 | **`DodgeForward`**（注意：**借的是闪避槽**） | `Animation` 86 |
| clip | `dash_01`，长 **1333 ms** | `monster_contact_clips` |
| 常量 | `walk_emerge_extra_distance` **10**、`leap_slam_minimum_distance` **60**、`spell_maximum_action_distance_+%` **−50** | stat set 10513 |
| 命中 | **t = 0.506 s** | `.ao` / 事件表 |

**`dash_01` 的完整节拍（`read-in-build`，两条独立来源一致）**：

```
t = 0.333 s   leave_ground   离地
t = 0.506 s   contact        ← 命中
t = 0.833 s   hit_ground     落地
t = 1.333 s   clip 结束
```

**「他不能贴脸起跳」有数字支撑**：`leap_slam_minimum_distance = 60` 是**起跳最小距离**，
`spell_maximum_action_distance_+% = −50` 把他的施法距离压到一半。
两条合起来 = 距离太近他就不冲，太远也够不着。

**伤害记在后半段**：`DTTCleansingBossDashSlash` 的 stat set（10513）只有位移参数，
`GACleansingBossDashSlash`（stat set 7377）才有 `is_area_damage` + **50% 物理转火** + 倍率 1.0。
公开值：**5604** 基础、**93.75%** 攻击伤害。`[DATA]`。

### 5.4 「Annihilation!」弹幕 —— 42 发、50 毫秒一发（本报告最硬的一条）

先看数据侧的三层：

| 层 | 行 | 关键字段 |
|---|---|---|
| 姿态技能 | GE **8250** `EASCleansingBossBugBarrage` | Cast **4000**、CD **10000**（组 2）、**零伤害**、`action_attack_or_cast_time_uses_animation_length` |
| 本体投射物技能 | GE **4563** `MMSCleansingBossBugBarrage` | `is_area_damage`、`base_is_projectile`、**75% 物理转火**、**20% 基础点燃率**、`projectile_uses_contact_position`、`use_scaled_contact_offset`、倍率 **2.33** |
| 投射物本身 | `Projectiles` 行 **1192** `Metadata/Projectiles/CleansingBossBugBomb` | `InheritsFrom` `ProjectileMortar`、`ProjectileSpeed` **750**、`CollisionRadius` **2**、`UseTargetLocation` 1、10 种美术变体 `bug_proj_01..10.ao` |

`read-in-build`。

再看时序（`monster_contact_clips` 行 40247 + `monster_contact_clip_events` 58123–58164，
并由原始 `.ao` 独立复核）：

```
clip bug_barrage_01，长 4000 ms
t = 0.500 s   start_face   （args "200 0"：开始转向跟踪目标）
t = 1.500 s   contact #1   ← 第一发
t = 1.550 s   contact #2
…   每 50 ms 一发 …
t = 3.550 s   contact #42  ← 最后一发
t = 3.566 s   end_face     （停止跟踪）
t = 4.000 s   clip 结束
```

**42 个 contact 的 42 个生成坐标全不相同**，交替落在两条慢慢漂移的轨道上：

- 轨道 A：`[-32.93, 17.99, -256.44]` → `[-34.76, 15.67, -268.87]`（Δ ≈ `[-1.83, -2.31, -12.43]`）
- 轨道 B：`[44.66, -4.96, -263.41]` → `[45.30, -5.89, -277.38]`（Δ ≈ `[+0.64, -0.93, -13.97]`）

**读法**：这不是「一个炮口开 42 枪」，而是**两根迫击炮管交替开火、整体缓慢向前（−Z）扫**。
`read-in-build`（42 个坐标逐项不同），"两根管"是 `inferred`（由交替的 x≈−33 / x≈+45 两条轨道推得）。

**投射物自己还有飞行时间**（`projectile_clips` 行 **334**，`read-in-build`）：

| 字段 | 值 |
|---|---|
| `flight_ms` | **833 ms** |
| `flight_contact` | **753 ms** |
| `flight_name` | `animate`（`flight_once` = 1） |
| `impact_*` | **全 NULL**（没有落地 clip 记录） |

所以一发弹的实际链条是：**t=1.5 s 出膛 → 飞 833 ms（第 753 ms 触地）→ 大约 t=2.33 s 落地**。
`derived`（1.5 + 0.833）。

**几何（`not-established` 到具体半径）**：`CollisionRadius = 2` 是**碰撞球半径**，
不是爆炸范围；爆炸范围在 `GeometryProjectiles` / `Projectiles` 的未命名列里。
`projectile_spread_radius` 公开值 30→**40**、`active_skill_area_of_effect_radius_+%_final` **+50**。
`[DATA]`。

**伤害**：公开值 **1095–1642 物理**（75% 转火）、**+30% more**、**15% 火焰穿透**；
Uber 的 85 级行 `number_of_projectiles_override` **1 → 3**（这就是社区说的「Uber 多 2 发」），
`active_skill_damage_+%_final` **−20% → +30%**。`[DATA]`。

> **这就是社区「Annihilation!」那一招的完整数据画像**：语音 → 4 秒零伤害姿态 → 2 秒内 42 发追踪迫击炮
> → 每发再飞 0.83 秒。**它没有「一次判定」，它是一条 50 ms 粒度的弹幕流。**

### 5.5 「Incineration!」灯 / Murder Lantern —— 6 秒蓄，第 5.112 秒炸

| 项 | 值 | 证据 |
|---|---|---|
| 姿态技能 | GE **8251** `EASCleansingBossMurderLantern` | Cast **6000**、CD **22000**（组 3）、**零伤害** |
| 动画槽 | **`SpellAreaOfEffectFire`** | `Animation` 32 |
| clip | `lantern_01`，长 **6000 ms** | `monster_contact_clips` 40246 |
| **命中** | **t = 5.112 s**（整段唯一的事件） | `.ao` + 事件表 |
| 本体 | GE **7396** `GSCleansingBossLanternExplosion` | `is_area_damage`、**不可格挡/不可闪避/不可抑制**（stat 18750） |
| 常量 | `voll_slam_damage_+%_final_at_centre` = **300**（中心 +300% → **×4**）、对玩家召唤物 **−75%** | stat set 7401 |
| 倍率 | **5.6**（全套第二高） | 同上 |
| Uber 版 | GE **7397** 多一条 `base_skill_effect_duration` = **10000** | stat set 7402 |

`read-in-build`。

**时间结构是这一招的全部**：

```
t = 0.000 s   clip 开始 —— 之后 5.112 秒内**一个事件都没有**
t = 5.112 s   contact —— 炸
t = 6.000 s   clip 结束 —— 炸完还有 0.888 秒硬直
```

**也就是说：前摇的 6 秒里，动画数据没有给出任何「更早的危险点」**，唯一的预警就是动画本身和那 6 秒。
炸完之后他站着不动 0.888 秒 —— **这是这场战斗最主要的输出窗口**（`derived`：6000 − 5112 ms）。

**伤害**：公开值 **23,191–34,786 火焰**，且 **中心 ×4**（`voll_slam_damage_+%_final_at_centre = 300`），
不可格挡 / 不可闪避 / 不可抑制。社区普遍描述它**一发带走大多数 build**。
Uber 版数值相同，但**多两样东西**（`read-in-build`）：

| 追加 | 值 | 含义 |
|---|---|---|
| `base_skill_effect_duration` | **10000** | 10 秒的地面残留 |
| `GeometryAttack` 行 926 的 `BuffDefinition` **2063** = **Cauterised Flesh**，`BuffValues [-50,-50]` | — | **挂「灼烧血肉」减益** |

「Cauterised Flesh」正是社区在 T17 符文讨论里引到的那条游戏内文案
（"−5% 最大火焰抗性，位移技能冷却恢复 −50%"）。**数据侧证实：Uber 的灯会挂它。**
`read-in-build`（GE 7397 → `GeometryAttack` 926 → `BuffDefinition` 2063）+ `[COMM]`（文案）。

> 注意这一条与 §5.4 的结构差别：**灯是「一次大判定」，弹幕是「一串小判定」**。
> 二者都套在 `EAS*` 零伤害姿态后面，但一个在 clip 末尾炸一次、一个在 clip 中段流 2 秒。

### 5.6 「Disintegration!」火焰墙 —— 召一面墙，然后一直推

内部是**两个**技能，不是一招：

| | `SummonMovingFlameWall` (12182) | `PushMovingFlameWall` (12183) |
|---|---|---|
| CastTime | **2500 ms** | **2000 ms** |
| 冷却 | **15000 ms** | **1000 ms** |
| 动作类 | `SummonMovingFlameWall` | `PushMovingFlameWall` |
| 动画槽 | `SpellProjectileUpwardFire` | `SpellProjectileUpwardCold` |
| clip | `summon_flame_wall_01`，2500 ms | `push_flame_wall_01`，2000 ms |
| 命中 | **t = 1.423 s** | **t = 1.161 s** |
| 自带 stat | `is_area_damage`，倍率 **2.6** | **一条 stat 都没有** |

`read-in-build`。

**「推」的冷却只有 1 秒而「召」是 15 秒 —— 这不是笔误，这就是机制本身**：
召一次，然后用 1 秒一发的「推」把它一路推过去。`PushMovingFlameWall` 的 stat set（12132）
**完全是空的**，`BaseEffectiveness` 1.0 但没有任何 stat —— **它不产生伤害，它只负责移动**。
`read-in-build`。

**墙放在哪，有一个字面答案**（`.ot` 的 Actor 块）：

```text
on_effect_event_end_face_for_SummonMovingFlameWall = { SetTargetLocation( GetLocation()+RotateLocation( [0, -25] ) ); }
```

`read-in-build`。**读法**：在 `SummonMovingFlameWall` 的「转向结束」事件上，把目标点设成
「自己位置 + 按朝向旋转的 `[0, -25]`」—— 即墙生成在**离他 25 单位、偏出朝向 25 度的位置**。
这与 `.ao` 里 `summon_flame_wall_01` 的 `start_face@0.000 / end_face@1.400 / contact@1.423`
严丝合缝：**他先花 1.4 秒转过去，23 毫秒后墙出现**。

**伤害**：公开值 **3308–4962 火焰**；85 级（Uber）行再 ×**2–3**。`[DATA]`。

### 5.7 `CleansingFireWall` 1~5 —— 陨石线（不是火焰墙！）

这是全篇**最容易搞错**的一招，所以把它的 stat 逐一摊开。五个档位的 `ConstantStats`
与 `ConstantStatsValues` 完全同构，只有数值阶梯不同（`read-in-build`，stat 名已解出）：

| 档 | `cleansing_fire_delay_between_spawns_ms` | `base_spell_repeat_count` | `number_of_projectiles_override` | `cleansing_fire_projectile_move_delay_ms` | `cleansing_fire_maven_projectiles_to_destroy` | 冷却组 |
|---|---|---|---|---|---|---|
| 1 (12177) | **2500** | **8** | 20 | 2000 | **6** | 2 |
| 2 (12178) | **1500** | **12** | 20 | 2000 | **7** | 3 |
| 3 (12179) | **1000** | **16** | 20 | 2000 | **8** | 4 |
| 4 (12180) | **900** | **17** | 20 | 2000 | **9** | 5 |
| 5 (12181) | **800** | **18** | 20 | 2000 | **10** | 6 |

五个档位共同带（`ImplicitStats`，`read-in-build`）：

| stat | 含义 |
|---|---|
| 501 `base_is_projectile` | 是投射物 |
| 197 `always_ignite` | **必定点燃** |
| 18750 `cannot_be_blocked_or_dodged_or_suppressed` | **不可格挡 / 不可闪避 / 不可抑制** |
| 22890 `apply_gauntlet_ruin_on_hit` | 命中时施加 Ruin（Gauntlet） |

外加 constant：`trigger_spawners_time_between_min_ms` **500** / `max_ms` **1500**。
`BaseEffectiveness` **4.0**，CastTime **2200**，冷却 **75000**（组 2/3/4/5/6），公开伤害 **7122–10683 火焰**。

**怎么读这五个数字**：

- `base_spell_repeat_count` 8→12→16→17→18 = **放几波**（每一波一条陨石线）；
- `number_of_projectiles_override` **20** = 每条线上**20 颗**陨石；
- `cleansing_fire_delay_between_spawns_ms` 2500→800 = **波与波之间的间隔在缩短**（密度递增）；
- `cleansing_fire_projectile_move_delay_ms` **2000** = 每颗陨石生成后**先停 2 秒再开始移动**（这就是预警）；
- `cleansing_fire_maven_projectiles_to_destroy` 6→10 = **贤主会打掉 6~10 颗，在线上开洞**。

**最后这一条是本报告最漂亮的一次三方吻合**：

| 来源 | 说法 |
|---|---|
| 客户端数据（`read-in-build`） | stat 名字就叫 **`cleansing_fire_maven_projectiles_to_destroy`**，值 6/7/8/9/10 |
| 内部资源（`read-in-build`） | `MiscBeams` 行 **505** = **`CleansingBossMavenZap`**；`MiscAnimated` 行 **6414** `CleansingBossMavenZap` |
| 社区（`[COMM]`） | "**The Maven**, floating above the arena, assists you by shooting…" / "Maven is also spectating above the arena at this point and fires purple beams to **destroy 4 to 10 meteors**" |

也就是说：**贤主真的会飞在场上，用紫色光束替他「故意留洞」给玩家钻。**
而客户端把这个「洞的数量」做成了随档位递增的 stat（6→10），并且**这道光束的资源名就叫 `MavenZap`**。
`read-in-build` ×2 + `[COMM]`，三者互相印证。

> 附带一条命名坑：`cleansing_fire_*` 是**内部命名空间**，同一前缀至少被三套系统共用 ——
> 祭坛词缀（`cleansing_fire_altar`）、Boss 全局句柄（`globals.cleansing_fire_boss`）、
> 以及这里的陨石 stat。按字符串搜 `cleansing_fire` 会同时命中三件互不相干的事。

**而且这一招是全场唯一一个「几何真的写在代码里」的招式**（这是本轮最重要的代码侧收获，`read-in-disassembler`）：

`CleansingFireWall` 有**自己的专属动作类**，构造函数在 **`0x141a3e440`**。它读两个 stat，并硬编码了一组常量：

| 项 | 值 | 锚点 |
|---|---|---|
| 需要 **恰好 8 个** marker | `cmp rax,0x40`（64 = 8×8 字节）；不足则打日志 **"Not enough markers for Cleansing Fire Wall!"** 并中止 | `0x141a3e912` |
| marker 环形**相隔 90°** | 旋转步长 **`1.5707964` rad = π/2** | `(4 - i) * 1.5707964` |
| 段间基础延迟 | **`0.25` s**（`0x3e800000`） | `+0x560` |
| 随机起始段 | **`[4, 7]`**，且不得与上一段相同（会重摇） | `0x141a3eb1e` / `0x141a3eb49` |
| stat **15710**（`cleansing_fire_projectile_move_delay_ms`，2000） | `/1000.0` → **state-2 倒计时 2.0 秒**（放置下一段） | `0x141a3ebbe`，除数 `1000.0f` @ `0x1436af378` |
| stat **15711**（`cleansing_fire_maven_projectiles_to_destroy`，6→10） | `/1000.0` → **state-6 滞留 6~10 秒** | `0x141a3e518` |
| 每段实体 | **`Metadata/Projectiles/CleansingFireWall`** | 字面串 `0x1434dfcd0` |

**读法（这是把数据与代码对上之后的新图景）**：他这一招不是「一片随机陨石雨」，
而是**绕着一个 8 点的环，每 90° 一个位，按不重复的随机顺序挨个放火墙段**，
每段间隔 `0.25 s + 2 s`，环走几遍由 `base_spell_repeat_count`（8/12/16/17/18）决定。
档位 1 = 环走一圈（8 段 = 8 个 marker，正好一轮），档位 5 = 走两圈多（18 段）。

> **一处必须说明的张力（不调和）**：stat 的**名字**说
> `cleansing_fire_maven_projectiles_to_destroy` 是「要被摧毁的投射物数」，
> 而**代码把它当秒数用**（state-6 滞留 6~10 秒）。两者都可能是设计意图的一部分
> （6 个洞 ↔ 6 秒滞留），但**哪个是「真意」在客户端里无法判定**，标 `not-established`。
> 同理 `number_of_projectiles_override = 20` 与代码里的「8 个 marker」是两个不同的数，
> 本报告**不把它们调和成一个数**。

**注意这五档的实质**：它们是**同一招的五个强度档**，不是五个招。五个都在技能表里 = 服务器有权挑任一档。
`not-established`：**「哪一档在什么条件下被选中」在客户端里没有字段**（没有相位表、没有 HP 门限字段）。
社区说 50%（一说 20%）进入陨石阶段，见 §6.4。

### 5.8 召唤熔岩牛头人（`SSMUberExarchMinotaur`，GE 3628）—— 只有 Uber 有

| stat | 值 | 含义 |
|---|---|---|
| 2201 `number_of_monsters_to_summon` | **1** | 只召 1 只 |
| 885 `alternate_minion` | **610** | 召哪一只 |
| 2510 `summoned_monsters_are_minions` | 1 | 是召唤物 |
| 889 `monster_no_drops_or_experience` | 1 | 不掉落、不给经验 |
| 2547 `minion_dies_when_parent_dies` | 1 | 父死子死 |
| 4961 `minion_dies_when_parent_deleted` | 1 | 父被删子被删 |

`read-in-build`（stat set 3637）。

**`alternate_minion` 的值是 `SummonedSpecificMonsters.Id`，不是 `_row`** —— 这是灭界者那一轮踩过的坑，
这里直接按 `Id` 查：`Id 610` → `SummonedSpecificMonsters._row 593` → `MonsterVarietiesKey` **9550**
= **`Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingFodder2Uber`**。
即 **Uber 版熔岩牛头人**。`read-in-build`。

它的动画（`read-in-build`，profile 2114）：

```
Idle  idle_01       1666 ms
Run   run_01        1500 ms   footstep@0, footstep@743 ms
Melee attack_01     1666 ms
ChangeToStance2 rage_01 2333 ms   slam@1701 ms, slam@1767 ms   ← 狂暴两连砸，相隔 66 ms
TakeHit flinch_01    500 ms
Death death_01      1666 ms   remove_collidability@150 ms
```

**`rage_01` 上的两记 `slam`（1.701 s / 1.767 s）就是 3.18.1 补丁里「熔岩牛头人狂暴砸击伤害下调 25%」指的那一招。**
`read-in-build` + `[WIKI]`。

### 5.9 同族其余 `Cleansing*` 怪物：**存在于数据，但不是这场战斗的加怪**

`MonsterVarieties` 里确实有整个 `CleansingMonsters/` 家族，带显示名（`read-in-build`）：

| 行 | Id | 显示名 |
|---|---|---|
| 9546/9547 | `CleansingFodder1` / `…Spectre` | **Molten Imp** |
| 9548/9549/**9550** | `CleansingFodder2` / `…Spectre` / **`…Uber`** | **Molten Minotaur** |
| 9551/9552 | `CleansingFodder3` / `…Spectre` | **Molten Golem** |
| 9553/9554 | `CleansingFodder4` / `…Spectre` | **Molten Wretch** |
| 9555 | `CleansingPhantasm` | **Molten Phantasm** |
| 9556 | `CleansingPhantasmPossessionDemon` | Daemon |

**但**：竞技场的 `Monsters_MonsterVarietiesKeys` 是**空的**（§2.1），16 个 GE 里召唤类**只有**
`SSMUberExarchMinotaur` 一条，而它只召 **`CleansingFodder2Uber`**。
所以：**除 Uber 的熔岩牛头人之外，数据不支持这些「Fodder」出现在 Boss 战里**。

**那它们是干什么的？答案是「地图影响怪」，不是 Boss 的加怪**（这条把第一版的疑问结掉了，`read-in-build`）：

| 表 | 行 | 内容 |
|---|---|---|
| `MonsterPacks` | **2848–2851** | `atlasprimordialinfluence-cleansingfire1` … `…fire4` |
| `MonsterPackEntries` | **4633–4636** | 上面四包各自指向 `CleansingFodder1` / `Fodder2` / `Fodder3` / `Fodder4` |

也就是说：**Molten Imp / Minotaur / Golem / Wretch 是被「净化之火影响的图」里刷的怪**，
出现在你推 28 张影响图的过程中，**不是** Boss 场里的加怪。这完美解释了
为什么社区攻略只提 Molten Minotaur 一种加怪 —— 那不是攻略漏写，是数据就这一种。

`read-in-build`（竞技场空表 + 单条召唤 GE + `alternate_minion` 解析 + `MonsterPacks` 四行）。

---

## 6. 战斗流程

### 6.1 一句话概括

> **一个持续循环的招式机（近战 / 冲撞 / 弹幕 / 火焰墙），在 75% 与 50% 两个 HP 门限各解锁一招
> （灯、陨石线），每次放大招都会先用一个零伤害姿态播 4~6 秒「我来了」；陨石阶段他无敌、贤主开洞、
> 你只能钻洞或闪现过线。**

### 6.2 主流程图

```mermaid
flowchart TD
    A["进入 Absence of Patience and Wisdom<br/>WorldAreas 1300 · 84 级<br/>邀请 Incandescent Invitation<br/>（Uber：同一张图，4× Blazing Fragment，85 级，怪 −70% 承伤）"] --> B["Boss 生成<br/>Stance = stance2 · 挂 on_act_idle_intro_01.ao"]
    B --> C["basic_action = ChangeToStance1<br/>播 emerge_01 · 摘 intro 特效"]
    C --> D{"战斗循环<br/>按冷却组挑招"}

    D -->|"AttackSpeed 1500ms<br/>无冷却"| E["普攻 attack_01 → attack_02<br/>75% 物理转火"]
    D -->|"CD 3s · 组 36"| F["冲撞斩 dash_01<br/>离地 0.333s · 命中 0.506s · 落地 0.833s"]
    D -->|"CD 15s + 1s 推<br/>组 36"| G["火焰墙<br/>召 2.5s / 命中 1.423s<br/>墙在朝向偏 25°、距离 25"]
    D -->|"CD 10s · 组 2"| H["弹幕姿态 EAS 4s 零伤害<br/>bug_barrage_01"]
    D -->|"CD 22s · 组 3"| I["灯姿态 EAS 6s 零伤害<br/>lantern_01"]

    H --> H2["42 发 · 50ms 一发<br/>t=1.5s → 3.55s<br/>每发再飞 0.833s（753ms 触地）"]
    I --> I2["t = 5.112s 炸<br/>中心 ×4 · 不可格挡/闪避<br/>炸后 0.888s 硬直 = 输出窗"]

    D --> J{"HP 门限"}
    J -->|"HP > 75%"| D
    J -->|"HP < 75%"| K["解锁 灯 MurderLantern"]
    K --> D
    J -->|"HP < 50%<br/>/ 一说 20%"| L["陨石阶段<br/>'The fires of a thousand suns!'"]

    L --> L1["Boss 传送走 · 无敌<br/>（3.17.1 免疫伤害）"]
    L1 --> L2["选一档 CleansingFireWall 1..5<br/>8/12/16/17/18 波 × 每波 20 颗<br/>生成后停 2s 再动<br/>波间隔 2500→800ms 递减"]
    L2 --> L3["贤主飞在场上<br/>MavenZap 打掉 6~10 颗 → 开洞"]
    L3 --> L4{"有没有洞线可钻？"}
    L4 -->|"有 · 走位 / 闪现"| M["回到战斗循环"]
    L4 -->|"没有 · 硬吃"| N["必定点燃<br/>不可格挡/闪避/抑制<br/>7122~10683 火焰"]
    N --> M
    L1 -->|"仅 Uber"| O["召唤 1 只 Uber 熔岩牛头人<br/>父死子死 · 狂暴两连砸 1.701/1.767s"]
    O --> M
    M --> D

    D --> P["HP → 0"]
    P --> Q["death_01 · 6.666s<br/>remove_collidability 0.150s<br/>actionframe 3.536s<br/>adddeathepk 4.002s → boss_death.epk"]
```

### 6.3 时序图：一次「弹幕 + 灯」的完整节拍

```mermaid
sequenceDiagram
    autonumber
    participant B as 焚界者
    participant A as 动画/clip
    participant P as 玩家
    Note over B: 冷却组 2 就绪
    B->>A: 起手 EASCleansingBossBugBarrage (Cast 4000ms)
    Note over A: bug_barrage_01 开始
    A-->>B: t=0.500 start_face（转向目标, args "200 0"）
    A-->>B: t=1.500 contact #1
    loop 每 50ms，共 42 发
        A-->>P: 发射 CleansingBossBugBomb（速度 750, 碰撞半径 2）
        Note over P: 每发飞行 833ms（753ms 触地）
    end
    A-->>B: t=3.550 contact #42
    A-->>B: t=3.566 end_face / t=4.000 clip 结束
    Note over B: 冷却组 2 → 10s（连带锁住 1 档陨石 10s）
    B->>A: 起手 EASCleansingBossMurderLantern (Cast 6000ms)
    Note over A: lantern_01 开始 · 5.112s 内零事件
    A-->>P: t=5.112 contact —— 爆炸（中心 ×4）
    Note over P: 不可格挡/不可闪避/不可抑制
    A-->>B: t=6.000 clip 结束
    Note over B,P: 0.888s 硬直 = 输出窗口
    Note over B: 冷却组 3 → 22s（连带锁住 2 档陨石 22s）
```

### 6.4 相位与门限：数据能说到哪、社区说到哪

| 说法 | 证据 | 等级 |
|---|---|---|
| **无相位脚本**：`.ot` 里 `StateMachine` 只定义了一个 `dialogue` 共享状态，没有 set_state、没有相位机 | `.ot` 原文 | `read-in-build` |
| 唯一的「状态切换」是 `Actor.basic_action = ChangeToStance1` + `stance2` 的 `emerge_01` | `.ot` + `.act` | `read-in-build` |
| 陨石阶段无敌（免疫伤害） | 3.17.1 补丁注 | `[WIKI]` |
| **HP > 75%**：普攻 / 冲撞 / 火焰墙 / 弹幕 / 地面符文 | maxroll | `[COMM]` |
| **HP < 75%**：追加「Incineration!」灯 | maxroll | `[COMM]` |
| **HP < 50%**：追加「The fires of a thousand suns!」陨石线 | maxroll | `[COMM]` |
| **HP ≈ 20%**：陨石阶段（另一来源） | poecurrency | `[COMM]`，**与上条冲突** |
| 没有狂暴、没有软计时、没有 DPS 硬门槛 | 所有来源一致 | `[WIKI]`+`[COMM]` |
| **挑选哪一档陨石（1~5）的条件** | 客户端无字段 | **`not-established`** |

**所以「完整战斗流程」的准确表述是**：**不是固定脚本，而是「按冷却组调度的优先级循环 + 两个 HP 门限解锁」**。
每一招什么时候能放，由它的冷却与冷却组决定（§4.1b）；每个大招前都有一个零伤害姿态（§4.1a）；
玩家听到语音就是「他在起手」—— 社区要求开声音打这一场，原因就在数据里。

### 6.5 Uber 与常规的差别（逐条，已按 `MapDeviceRecipes` 更正）

| 项 | 常规 | Uber | 证据 |
|---|---|---|---|
| 竞技场 | `WorldAreas` **1300** | **同一张** 1300 | `read-in-build` |
| 等级 | 83（任务）/ **84** | **85** | `MapDeviceRecipes` 49/50/60 |
| 入口 | 邀请（Incandescent Invitation，物品 4679/4680） | **4× Blazing Fragment**（`RecipeItems [4185×4]`） | `read-in-build` |
| 区域 Mod | `7490`（不给/不掉经验） | **`8721`：怪物受到 −70% 伤害** | `read-in-build` |
| 怪物行 | `CleansingBoss` (9588) | **同一行** 9588 | `read-in-build` |
| 弹幕投射物数 | 1 发 | **3 发**（`number_of_projectiles_override` 1→3 @85 级行） | `[DATA]` |
| 弹幕伤害 | `active_skill_damage_+%_final` **−20%** | **+30%** | `[DATA]` |
| 灯 | `GSCleansingBossLanternExplosion` | `…Uber`：多 `base_skill_effect_duration` **10000** + **Cauterised Flesh** 减益（buff 2063） | `read-in-build` |
| 加怪 | 无 | **Uber 熔岩牛头人**（`alternate_minion` 610） | `read-in-build` |
| 陨石阶段 | 若干波 | 社区说「每阶段 16 条线」→ 对应 3 档的 `repeat 16` | `[COMM]` ↔ `[DATA]` 吻合 |

**结论**：Uber 不是「另一只 Boss」，而是**同一只 Boss 在 85 级、承受 −70% 伤害、技能行切换到 85 级档**。
这也是为什么他的 16 项技能表里预先塞好了 `…Uber` 变体和 5 档陨石 —— **一张表服务两个难度**。

### 6.6 技能释放情况一览（一表看完）

把 §4（cast/冷却）与 §7.2（clip/命中）合成一张，是「他到底怎么放招」的全部可读信息：

| 招式 | 起手 → 命中 | 前摇 | 冷却 | 冷却组 | 命中时刻 | 判定形状 | 可躲? |
|---|---|---|---|---|---|---|---|
| **普攻**（两段） | `attack_01` → `attack_02` | 1.5 s（跟着攻击速度） | 0 | 36 | **0.374–0.464 s**（锥）+ **0.274–0.302 / 0.503–0.538 s**（两矩形） | 锥 ~338°×219 单位 + 2×180×240 矩形 | 走位 |
| **冲撞斩** | `dash_01` | **1.333 s** | **3 s** | 36 | **0.506 s**（离地 0.333 / 落地 0.833） | 位移 + 命中 | 侧移 |
| **召火焰墙** | `summon_flame_wall_01` | **2.5 s** | **15 s** | 36 | **1.423 s**（转向前 1.400 结束） | 墙，落点偏 25° / 距离 25 | 走出通道 |
| **推火焰墙** | `push_flame_wall_01` | **2.0 s** | **1 s** | 36 | **1.161 s** | 无 stat，纯移动 | — |
| **弹幕「Annihilation!」** | `EAS` 姿态 → `bug_barrage_01` | **4.0 s** | **10 s** | **2** | **1.500 → 3.550 s，42 发 / 50 ms** | 42 个迫击炮口，弹速 750 | 绕圈走位 |
| **灯「Incineration!」** | `EAS` 姿态 → `lantern_01` | **6.0 s** | **22 s** | **3** | **5.112 s**（单一判定） | 大圈，**中心 ×4** | 出圈（不可格挡/闪避/抑制） |
| **陨石/环形火墙 1~5** | `CleansingFireWall`（**无 clip**） | **2.2 s** | **75 s** | **2/3/4/5/6** | 每段 0.25 s + 2 s，共 8/12/16/17/18 段 | 8 marker 环，90° 一位 | **钻贤主开的洞** / 闪现 |
| **传送** | `teleport_start/…/end` | 2.0 / 1.866 / 0.666 s | — | — | 0.917 s / 0 s | 位移 | 无伤害 |
| **召牛头人** | `SSMUberExarchMinotaur` | 1.0 s | 0 | 36 | — | 召唤 1 只（仅 Uber） | 杀掉 |

**三条从这张表里直接读出来的战斗结论**：

1. **他的「大招」前摇都很长**（4 s / 6 s / 2.2 s），但**真正的危险时刻总在前摇的后 1/4**
   （4.0 → 1.5 起；6.0 → 5.11；2.5 → 1.42）。所以「看到起手就提前跑」是错的，
   **正确的窗口是「起手后半段再动」**。
2. **灯的 0.888 秒硬直（6.000 − 5.112）是全场最长的安全输出窗**。
3. **冷却组 2/3 的共用**意味着：**放了 1 档陨石，他 75 秒内放不出弹幕；放了 2 档陨石，75 秒内放不出灯**。
   深水区的「招变少但更狠」不是错觉，是冷却组把它锁掉了（`inferred`，见 §4.1b）。

---

## 7. 动作与动画：`.act` 全文、`.ao` 时间轴、`.ot` 状态机

### 7.1 `CleansingBoss.act` 全文（4744 字节，`read-in-build`）

```text
animated_object "Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss.ao"
{
	Idle  = "idle_01"  subanim_continue "…/attachments/CleansingBoss/TheCleansingFireRobe.ao" "idle_01";
	Run   = "run_01"   subanim_continue "…/TheCleansingFireRobe.ao" "idle_01";

	TakeHit = "flinch_small_01" subanim_continue "…/TheCleansingFireRobe.ao" "idle_01";

	Death = "death_01" subanim "…/TheCleansingFireRobe.ao" "death_01"
	        effect "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/CleansingFire/ao/on_act_death.ao" "animate";

	Melee = "attack_01";
		then "attack_02";
	SpellProjectileFire        = "bug_barrage_01"     effect "…/CleansingFire/ao/on_act_bug_barrage.ao" "animate";
	SpellAreaOfEffectFire      = "lantern_01"         effect "…/CleansingFire/ao/on_act_lantern.ao"     "animate";
	SpellProjectileUpwardFire  = "summon_flame_wall_01" effect "…/CleansingFire/ao/on_act_flamewall.ao"  "animate";
	SpellProjectileUpwardCold  = "push_flame_wall_01"   effect "…/CleansingFire/ao/onact_push_flamewall.ao" "animate";
	DodgeForward  = "dash_01";
	ChargeStart   = "teleport_start_01";
	Charge        = "teleport_01"     subanim_continue "…/CleansingFire/ao/on_act_teleport_idle.ao" "idle";
	ChargeEnd     = "teleport_end_01" subanim "…/CleansingFire/ao/on_act_teleport_idle.ao" "end";

	stance stance2
	{
		Idle = "idle_intro_01" subanim "…/TheCleansingFireRobe.ao" "emerge_01";
		ChangeToStance1 = "emerge_01" subanim "…/TheCleansingFireRobe.ao" "emerge_01"
		                  effect "…/CleansingFire/ao/on_act_emerge_01.ao" "animate";
	}
}
movement_speed 400
action_set monster
```

**逐槽读法**：

| 槽 | clip | 挂的特效 | 服务于 |
|---|---|---|---|
| `Melee` | `attack_01` **then** `attack_02` | — | 普攻，两段连击 |
| **`SpellProjectileFire`** | `bug_barrage_01` | `on_act_bug_barrage.ao` | **弹幕**（硬链接，§0） |
| **`SpellAreaOfEffectFire`** | `lantern_01` | `on_act_lantern.ao` | **灯**（硬链接） |
| **`SpellProjectileUpwardFire`** | `summon_flame_wall_01` | `on_act_flamewall.ao` | **召火焰墙**（硬链接） |
| **`SpellProjectileUpwardCold`** | `push_flame_wall_01` | `onact_push_flamewall.ao` | **推火焰墙**（硬链接） |
| `DodgeForward` | `dash_01` | — | 冲撞斩（借闪避槽） |
| `ChargeStart/Charge/ChargeEnd` | `teleport_start_01` / `teleport_01` / `teleport_end_01` | `on_act_teleport_idle.ao`（idle→end） | **瞬移（三段）** |
| `stance stance2` | `idle_intro_01` / `emerge_01` | `on_act_emerge_01.ao` | **入场** |
| `Death` | `death_01` | `on_act_death.ao` | 死亡 |

**两条容易漏掉的**：

1. **他没有独立的「陨石」动画槽，也没有「灯的爆炸」独立槽。**
   `CleansingFireWall` 1~5、`GSCleansingBossLanternExplosion`、`GACleansingBossDashSlash`
   这 7 个 GE **都没有 `Animation` 列**，`.act` 里也没有对应槽 —— 它们共用既有槽
   （灯爆炸复用 `SpellAreaOfEffectFire`、冲撞伤害段复用 `DodgeForward`）。`read-in-build`。
   **其中 `CleansingFireWall` 1~5 尤其彻底**：它们 `Animation = NULL`，**不播任何 Boss clip**。
   那 2.2 秒里画面上的东西是 `.ot` 挂到 `root_jntBnd` 的那层传送光，加上场上各自行动的墙实体 ——
   他本人在播「传送待机」。这解释了为什么 `CleansingBoss.ao` 里找不到一个「放陨石」的动画。
2. **`Idle` / `Run` / `TakeHit` 全部用 `subanim_continue` 挂 `TheCleansingFireRobe.ao`。**
   即他身上那件「净化之火长袍」是一层独立的子动画对象，在待机/跑动/受击时**持续播放 `idle_01`**。
   这就是他站着时袍子一直在烧的原因。`read-in-build`。

**本地实测补充（3.29.3c，帧样本 2026-12-16；日志复核 2026-12-19）**：此前 WGC 的 Exarch 单技能观察帧在进入 arena 后约 0.37 s 已有大范围火焰画面；同一 Arena 初始阶段的 Gateway 日志只见 Exarch 的移动动作，没有 `0x4072` Murder Lantern cast 或 `0x4078` Lantern Explosion 动作。该帧因此支持“可见火焰至少部分来自常驻袍子/场景子动画”，**不能**作为“灯爆炸留下不消失的地面火”的证据。

命中观察的两次日志均不构成有效测试：首轮在 Exarch 入场约 **40.9 s** 时就收到玩家 `Double Strike`，仍处于 `Grace Period: 60 seconds of entry protection`，其后持续有 Double Strike；第二轮 Boss 于 10:32:13 生成，约 **6.9 s** 后收到 Double Strike，同样处于 Grace Period。两轮 Gateway 均未出现 `0x4072` / GE 8251 或 `0x4078` / GE 7396 的 Boss 动作，因此没有证据表明服务器实际播放过 Incineration；当前日志也没有 `God mode on`。结论：无伤害不能归因于 God Mode，优先解释是 Grace Period 尚未结束；火焰是否为灯爆炸残留仍不能由这些轮次判断。需停止玩家攻击输入、等进场保护期结束，再捕获 8251 action、5.112 s contact 与 7396 Hit 才能定案。

`movement_speed 400`：`.act` 自带一条 400，而 `MonsterVarieties.MovementSpeed` 是 **37**。
两者**不是同一量纲**（灭界者同样是 `.act` 600 vs 表里 40，贤主 318 vs 40，独立复现三次），
换算关系 `not-established`。能确定的是：动画集声明了一个较高的移动速率。

### 7.2 `.ao` 时间轴（`CleansingBoss.ao`，70,622 字节，rig `Art/Models/MONSTERS/TheCleansingFireBoss/rig.amd`）

两份独立来源（原始 `.ao` 的秒 + 数据表的毫秒）在**8 个带事件的 clip、54 个事件**上**逐个相同**：

| clip | 槽 | 事件（秒） |
|---|---|---|
| `bug_barrage_01` | `SpellProjectileFire` | `start_face`@0.500 → **42× `contact` @1.500→3.550（50 ms 间隔）** → `end_face`@3.566 |
| `lantern_01` | `SpellAreaOfEffectFire` | **`contact`@5.112**（整段唯一） |
| `dash_01` | `DodgeForward` | `leave_ground`@0.333 → **`contact`@0.506** → `hit_ground`@0.833 |
| `summon_flame_wall_01` | `SpellProjectileUpwardFire` | `start_face`@0.000 → `end_face`@1.400 → **`contact`@1.423** |
| `push_flame_wall_01` | `SpellProjectileUpwardCold` | **`contact`@1.161** |
| `teleport_start_01` | `ChargeStart` | **`contact`@0.917** |
| `teleport_end_01` | `ChargeEnd` | **`contact`@0.000（立即）** |
| `death_01` | `Death` | `actionframe`@3.536 → `adddeathepk`@4.002 |

`read-in-build`。**事件词汇完整清单**：`contact`、`start_face`、`end_face`、`leave_ground`、
`hit_ground`、`remove_collidability`、`actionframe`、`adddeathepk`。
（召唤物身上还多 `slam`、`footstep`、`blaze`。）

**clip 长度（`monster_contact_clips`，`read-in-build`）**：

| 槽 | clip | 长度 | contact | 备注 |
|---|---|---|---|---|
| `Melee` | `attack_01` | 1500 | **NULL** | `clock=1`，命中时刻 `not-established` |
| `SpellProjectileFire` | `bug_barrage_01` | **4000** | 1500 | = CastTime 4000 |
| `DodgeForward` | `dash_01` | **1333** | 506 | = CastTime 1333 |
| `Death` | `death_01` | 6666 | — | |
| `TakeHit` | `flinch_small_01` | 500 | — | |
| `Idle` | `idle_01` | 4033 | — | |
| `SpellAreaOfEffectFire` | `lantern_01` | **6000** | 5112 | = CastTime 6000 |
| `SpellProjectileUpwardCold` | `push_flame_wall_01` | **2000** | 1161 | = CastTime 2000 |
| `Run` | `run_01` | 2000 | — | |
| `SpellProjectileUpwardFire` | `summon_flame_wall_01` | **2500** | 1423 | = CastTime 2500 |
| `Charge` | `teleport_01` | 1866 | — | |
| `ChargeEnd` | `teleport_end_01` | 666 | 0 | |
| `ChargeStart` | `teleport_start_01` | 2000 | 917 | |

### 7.3 `CleansingBoss.ot` 全文解读（7766 字节，`read-in-build`）

```text
Actor {
    basic_action = "ChangeToStance1"
    on_effect_event_end_face_for_SummonMovingFlameWall = { SetTargetLocation( GetLocation()+RotateLocation( [0, -25] ) ); }
}
StateMachine { define_shared_state = "dialogue;" }
BaseEvents { on_construction_complete = { globals.cleansing_fire_boss = this; } }
```

**入口那三行各自说明一件事**：

- `basic_action = "ChangeToStance1"` —— 上电先播 `emerge_01`（§5.1）。
- `on_effect_event_end_face_for_SummonMovingFlameWall` —— **火焰墙的落点**（§5.6），
  这是 `.ot` 里唯一的几何常量：**25 单位 / 25 度**。
- `on_construction_complete = { globals.cleansing_fire_boss = this; }` ——
  **Boss 把自己的句柄写进一个全局**。这说明战斗里还有**别的脚本 / 对象要找它**（贤主、竞技场、
  陨石系统其中之一）。这是「这场战斗有一个客户端之外的调度者」最直接的一行证据。`read-in-build`。

**特效挂点（`client.Functions` / `client.Actor`）**：

| 事件 | 动作 |
|---|---|
| `create_stance2` | `AddAttached(on_act_idle_intro_01.ao, <root>)` |
| `on_start_ChangeToStance1` | `DetachAllOfType(on_act_idle_intro_01.ao)` |
| **`on_start_CleansingFireWall`** | 语音 `CleansingFireEpicMagicRandom` + **`AddAttachedObjectToBones(on_act_teleport_idle.ao, root_jntBnd, 2)`** |
| `on_end_or_destroy_CleansingFireWall` | `DetachAllOfType(on_act_teleport_idle.ao)` |
| `on_death`（`client.Life`） | 语音 `CleansingFireDefeatedRandom` |
| `on_state_dialogue_1` | 语音 `CleansingFireIntroRandom` |

**`on_start_CleansingFireWall` 这一条是本篇最有画面感的一条证据**：
他放陨石线时，往**根骨骼 `root_jntBnd`** 上挂 `on_act_teleport_idle.ao`，**缩放 2**。
也就是说：**放陨石前他先「看起来要传送」**（那也是 3.17.1 记录的无敌段）。
缩放 2 决定了那圈光的视觉半径。

**灯光（4 个函数，挂同一个资源）**：`CreateLightOn` / `TurnLightOn` / `CreateLightOff` / `TurnLightOff`，
全部操作 `CleansingFire/ao/boss_light.ao`，播 `light_idle_on` / `light_on` / `light_idle_off` / `light_off`，
挂点 `aux_light_attach`。

**音频**：`GlobalAudioParamEvents { life_percent_param = "CleansingFireLifePercentage"; life_percent_is_boolean = true; }`
—— **血量百分比直接驱动音频参数**（低血变化音）。语音四组：
`CleansingFireIntroRandom`（入场）、`CleansingFireEpicMagicRandom`（放陨石/大招）、
`CleansingFireDefeatedRandom`（死亡）。

**Preload**：`boss_light.ao`、`on_act_idle_intro_01.ao`、`on_act_teleport_idle.ao`、`action_frame.ao`
+ `epk/boss_death.epk`。

**死亡**：`Animated { on_event_actionframe_for_death_01 = PlayEffect(action_frame.ao);
on_event_adddeathepk_for_death_01 = AddEffectPack(CleansingFire/epk/boss_death.epk) }`
—— 配合 clip 的 `actionframe`@3.536 / `adddeathepk`@4.002，**死亡演出到第 4 秒才炸**，全套 6.666 秒。

### 7.4 特效资源树（目录名本身就是证据，`read-in-build`）

他的全部特效在 `Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/` 下，**只有两个 `cleansing*` 目录**：

| 目录 | 文件数 | 构成 |
|---|---|---|
| **`cleansingfire/`** | **124** | 56 `.pet` / 35 `.ao` / 10 `.trl` / 8 `.mat` / 8 `.fxgraph` / 7 `.epk` |
| **`cleansingfodder_minions/`** | **54** | 27 `.pet` / 9 `.ao` / 3 `.trl` / 4 `.mat` / 5 `.fxgraph` / 6 `.epk` |

两者下面都是 `ao/ pet/ epk/ graph(s)/` 四个子目录。

**规模对照（同一父目录，同一 build）**：贤主 **500** / 黑星 **194** / 灭界者 **152** / DoomPersonified 145 /
**焚界者 124**。而且灭界者有两个额外目录（`tangled_minions/`、`touching_tentacle_orb/`），
**焚界者只有两个，没有第三个** —— 他的特效预算明显更省，这也和他的招式数（8 招）相符。

已确认引用到的资源：

| 资源 | 用途 |
|---|---|
| `CleansingFire/ao/on_act_death.ao` | 死亡 |
| `CleansingFire/ao/on_act_bug_barrage.ao` | 弹幕起手 |
| `CleansingFire/ao/on_act_lantern.ao` | 灯起手 |
| `CleansingFire/ao/on_act_flamewall.ao` | 召火焰墙 |
| `CleansingFire/ao/onact_push_flamewall.ao` | 推火焰墙 |
| `CleansingFire/ao/on_act_teleport_idle.ao` | 瞬移 / 火焰墙起手的「要传送」光 |
| `CleansingFire/ao/on_act_emerge_01.ao` | 入场出土 |
| `CleansingFire/ao/on_act_idle_intro_01.ao` | 入场待机特效（挂 `<root>`） |
| `CleansingFire/ao/boss_light.ao` | 灯光（`aux_light_attach`） |
| `CleansingFire/ao/action_frame.ao` | 死亡 actionframe |
| `CleansingFire/epk/boss_death.epk` | 死亡特效包 |
| `…/CleansingMonsters/attachments/CleansingBoss/TheCleansingFireRobe.ao` | **长袍**（常驻子动画） |
| `…/CleansingFire/ao/flame_wall.ao`、`lantern_explode.ao`、`bug_proj_01..10.ao`、`bug_impact.ao`、`meteor_fall.ao`、`arena_glow.ao` | 墙 / 爆炸 / 弹体 / 陨石 / 场地辉光 |

另有两项只出现在表里的资源（`read-in-build`）：

- `MiscBeams` 行 **505** `CleansingBossMavenZap`（`MiscAnimated` 6414）—— **贤主的紫色光束**（§5.7）。
  该行有一个**未命名列 `__col2 = 1500.0`**，单位不明，`not-established`（不猜它是毫秒）。
- `MiscAnimated` 行 6321 `CleansingBossBugBombImpact`、6322 `CleansingBossDashSlash`、6415 `CleansingBossLanternExplosion`。

### 7.5 玩家的「净化之火」减益与地面符文（`read-in-build`）

这条回答了一个社区问题：「他打在我身上的那层火是什么」。

```
CleansingFire/epk/snake_debuff_player.epk
    → debuff_frameupper.pet  挂到玩家骨骼 full_L_leg / full_R_leg
    → debuff_head.pet         挂到玩家骨骼 grp_head
    → SnakeDebuffAudio.ao     循环 SnakeDebuff.loop.ogg
地面符文：CleansingFire/ao/snake_rune.ao
```

**读法**：玩家身上的减益是**贴在腿骨和头骨上的两层 `.pet`**，配一条循环音；
地面符文是独立的 `.ao`。所以「站在符文上」在客户端是**两个不同对象**（你身上的挂件 + 地上的圈），
不是一个。`read-in-build`。

> 注意 `snake_*` 这个前缀 —— 与「Cleansing Fire」的字面无关，是内部命名复用。
> 这和 §5.7 的 `cleansing_fire_*` 命名空间是同一类现象。

### 7.6 竞技场地形与光照（`read-in-build`）

```
Metadata/Terrain/EndGame/MapAtlasPrimordial/PrimordialBoss3/
  Graphs/primordial_boss_3.dgr   → Size: 4 4，1 个节点 "arena"
  Tiles/cleansingflame_arena.tdt / cleansingflame_fill.tdt
  Rooms/arena.arm                → version 31 / "cleansing_flame_arena" / 4 4
                                   单个 marker：137 137 0 "mapboss"
```

**这是一个 4×4 的单一方形板块，没有圆形舞台** —— 所以**不存在「披萨旋转」那样的圆形图样**
（灭界者的终极就长在圆形 pizza spin 上，而焚界者连 `stance3` 都没有，§5.1）。
地形与招式形状互相印证：**他的招都是「铺满整块方板」或「沿环走」**，不是「绕着自己转」。

**两个 `.env` = 一个光照相位**：

| env | 差异 |
|---|---|
| 默认 | `player_environment_ao = ".../CleansingFire/ao/env_ash_embers.ao"`，`music: "CleansingFire"` |
| **`endgameprimordialboss3_lantern.env`** | cubemap 换成 `Hellscape_*`，**`env_brightness` 0.085 → 0.0** |

**读法**：第二个 env 把亮度压到 0 并换成「地狱」反射贴 —— 这是**灯（Murder Lantern）阶段的变暗版本**。
也就是说「灯」不只是他放一个爆炸，**整个竞技场同时变黑**。`read-in-build`。

---

## 8. 代码侧：他是这个库里第一个**有自己动作类**的异界 Boss

（本节由动作类反编译支撑，`read-in-disassembler`。完整反编译笔记见 [`notes/E-code-actions.md`](notes/E-code-actions.md)。）

### 8.1 结论先说

> **焚界者是数据库里第一个拥有专属动作类的异界 Boss。** `ActionTypes` 里有三行只属于他，
> 而且三者行为完全不同：一个带六态状态机，一个带逐帧路径求值器和一份完整 wire 包，
> **第三个什么也没有** —— 它连包装都算不上，直接用基类虚表，所以
> 「一个 `PushMovingFlameWall` 技能」和「一个 `SummonSpecificMonsters` 技能」构造出来的对象**逐字节相同**。
>
> 除这三者之外的七个动作类是泛型包装，它们身上唯一的「焚界者内容」就是那个 `ActionType` 哈希。
> **没有任何招式几何被硬编码**：每一个半径、数量、角度、时长都来自 `.dat` 行、stat 值或服务器包。

### 8.2 三个专属类，逐个说

| 类 | `ActionTypes` 行 | `HASH16` | 构造函数 | 有什么 |
|---|---|---|---|---|
| **`CleansingFireWall`** | 1148 | **`0xdc62`** | **`0x141a3e440`** | **六态状态机 + 8 marker 硬要求 + 2 个 stat 计时器** |
| **`SummonMovingFlameWall`** | 1149 | `0x22c3` | `0x1412cfac0` | 表值 + 逐帧路径求值 + **完整 wire 包** |
| **`PushMovingFlameWall`** | 1150 | `0xdf85` | `0x141276eb0` | **什么都没有** |

**`PushMovingFlameWall` 是本节最值得记的一条阴性结论**：它的构造函数里没有任何字段写入，
用的就是基类虚表。所以「推动火焰墙」这件事在客户端**不是一段行为**，只是「喂给基类的一个技能 id」。
这也解释了 §5.6 里它的 stat set 是空的 —— 数据侧空、代码侧空，两边一致。

**`SummonMovingFlameWall` 有一份读出来的包**（反序列化器 `0x141c4f470`，803 字节）：
它以 `+0x31c` 的一个 int 作为**变体号**，变体 3 才在每帧跑路径求值器并把结果（两个 float）
写进 `+0x354`。这就是「移动的墙」到底怎么移动 —— **位置是每帧算出来的，不是预设路径点**。

### 8.3 第一个「自己说出表名」的数据→代码桥

`GeometryAttack`、`GeometrySpell`、`MonsterMortar` 三个泛型类都读**同一个 stat 键 `0x1921`，
并把它当作一张 `.dat` 表的行号**。这是本波调查里第一个**自带表名线索**的数据→代码桥
（灭界者那轮只有 `stat(0x168)/1000` 这种纯数值）。

`read-in-disassembler`。**但 `0x1921` 的语义 `not-established`** —— 它不是 `Stats._row`
（6433 是 `trigger_skill_restriction`），见 §9。

### 8.4 AI 在哪：**不在客户端**，四条独立证据

`CleansingBoss.ais` 这条文件路径看着很有戏，但**客户端从没打开过它**（`read-in-disassembler` / `read-in-build`）：

| # | 证据 |
|---|---|
| 1 | `strings ".ais"` → 全镜像 **0 条**；`strings "CleansingBoss.ais"` → **0 条**。没有任何 loader 去要 `.ais` |
| 1b | **更彻底的一条**：直接遍历 GGPK 文件表，`list "\.ais$"` → **0 个文件**。整个存档里**一个 `.ais` 都没有** —— `MonsterVarieties.AISFile` 这一列指向的是**不存在的东西**（`read-in-build`，GGPK 文件表） |
| 2 | `.ais` 的表头串 `task_name, cooldown, if_actions, else_actions`（`0x1435dd318`）存在，但 `decomp.db` 记录 **0 个函数**引用它 —— 格式被这份 build 知道，但没人用 |
| 3 | `ActiveSkills.AIFile` 在他**全部 16 行**上都是空的 |
| 4 | 没有任何技能选择词汇：`strings "SkillSelection"` / `"MonsterSkill"` / `"BehaviourSelector"` 全部 **0**。`ForceSkillIntoCooldown`(`0x1435b6f08`)、`Data/MiscCooldowns.dat`(`0x1435f8a48`) 存在但属于玩家/UI 侧，怪物动作族不读它们 |
| 5 | `re.db` 的 `client_data_reader`（897 行 / 332 文件）里 `file like '%ais%'` → **0 行** |

**结论**：`CleansingBoss.ais` 是个**三条独立证据都说它不存在的文件**。
不要在服务端实现里去找它、也不要照它做 AI —— 没有这个东西。

**所以分工是**：

```
一次火焰墙**内部**的节奏  →  客户端硬编码（8 段 / 90° / 随机不重复顺序 / 0.25s + stat 停顿）
**16 个技能之间**的编排    →  服务器（放哪个、什么顺序、什么时候）—— 客户端被喂什么就播什么
```

**这一条把 §6.4 的「无相位脚本」从「没找到」升级成「本来就不在客户端」**：
相位、门限、档位选择全在服务器；客户端只有「收到技能 → 播出来」。
`read-in-disassembler` + `read-in-build`。

### 8.5 每个类的覆盖（干净的分级）

| 类 | 性质 |
|---|---|
| `CleansingFireWall` | **唯一的真逻辑**（六态机 + 8 marker + 2 stat 计时器 + 每段生成 `Metadata/Projectiles/CleansingFireWall`） |
| `SummonMovingFlameWall` | **真逻辑但薄**（变体 3 + 逐帧路径 + 包） |
| `GeometryAttack` / `GeometrySpell` / `MonsterMortar` | 泛型，只读 `0x1921` 当表行号 |
| `DashToTarget` | 泛型，读一个 stat（灭界者那轮已确认 `0x19e2`，此处不除 1000） |
| `EmptyActionSpell` | 纯空壳（4.6 KB 的「什么也不做」）—— 这正是他 4~6 秒零伤害姿态的实现 |
| `SummonSpecificMonsters` | 纯空壳 |
| `PushMovingFlameWall` | **纯空壳，且与上一条对象逐字节相同** |
| `Melee` | 泛型 |

**一句话**：这场战斗的「聪明」全在数据（stat set、冷却组、clips、marker 环）和服务器，
代码只提供**一个真正会动的机制（火焰墙的环）**和**一堆空壳**。

---

## 9. 冲突与未解决项（不调和，逐条列出）

| # | 问题 | 两种说法 | 处理 |
|---|---|---|---|
| ~~1~~ | ~~Uber 需要几个 Blazing Fragment~~ | — | **已结案：4**（`MapDeviceRecipes` 行 60 `RecipeItems [4185,4185,4185,4185]`）。poedb 旧文对，wiki/maxroll 的「5」错 |
| 2 | 陨石阶段的 HP 门限 | maxroll **50%** vs 聚合站 **~20%** | 倾向 50%；两者都记；数据无法裁决（无相位字段） |
| ~~3~~ | ~~Uber 场等级 / 竞技场~~ | — | **已结案：同一张 1300，85 级**。`UberSearingExarchVault`(286, 87 级) 是**宝库**，不是战斗场 |
| ~~4~~ | ~~「Uber 70% 减伤」是否存在~~ | — | **已结案：存在**。`MapDeviceRecipes` 行 60 的 `Mods [8721]` → stat 16366 `map_monster_damage_taken_+%_final_from_atlas_keystone` = **−70** |
| 5 | `CleansingFireWall` 是不是火焰墙 | 内部名说「FireWall」，stat 说它是陨石线 | **判陨石线/环形火墙**（§5.7）；真墙是 `SummonMovingFlameWall` |
| 6 | 挑选陨石档位 1~5 的条件 | 客户端**无任何字段** | **`not-established`** |
| 7 | ~~近战命中时刻~~ | — | **已结案（改判 `read-in-build`）**：`.ao` 的 `melee_data.damage_patterns` 给出 3 个窗口（0.374–0.464 s 锥 / 0.274–0.302 s 与 0.503–0.538 s 两矩形）。`monster_melee_clocks` 的 contact 是 NULL 只说明 contact 表不记它 |
| 8 | `MiscBeams.__col2 = 1500.0` 的单位 | 列未命名 | **`not-established`** |
| 9 | `apply_gauntlet_ruin_on_hit` 具体效果 | 任何来源都没解释；只在 5 个陨石档上出现 | 记为「仅 Gauntlet 变体启用」（`CleansingBossGauntlet` 挂 Mod 4121）；机制 `not-established` |
| 10 | Searing Rune 是否属于这场战斗 | 攻略列为招式；T17 地图也有同名危险机制 | `[COMM]` 中等置信，**16 个 GE 里没有对应技能** |
| 11 | 火焰墙落点「25」的单位 | `.ot` 写 `RotateLocation([0,-25])` | 25 单位/度二义；按 `.ao` 的 face 语义读作**偏 25 度**，标 `inferred` |
| 12 | poewiki 的 Skills/Strategy 正文 | 被 Anubis + tabber 挡住，只取到图标集 | 已知缺口，需人工浏览器复核 |
| 13 | 「Uber 每阶段 16 条陨石线」（社区） | 与 3 档 `base_spell_repeat_count = 16` 数值相同 | 数值吻合，但**「Uber 用第 3 档」这件事本身未被数据证明**，标 `inferred` |
| 14 | 战斗规则集怎么挂上去 | `Rulesets` 行 **121 `CleansingFireArenaRules` 存在**，但 `WorldAreas` 的 `Ruleset` 列是 **None** | **`not-established`**（缺「谁引用 121」） |
| 15 | 所有 `__colN` 几何数字 | `GeometryAttack` 等表的范围/角度/半径可能就在这些列里 | **`not-established`**（列无语义） |
| 16 | `GrantedEffectStatSetsPerLevel.BaseResolvedValues` 怎么读 | 1 级行给弹幕 7–11 物理 / 火焰墙 8–12 火焰；**85 级行给 1145–1717 / 8755–13133** | 相差 ~160 倍，**字面读不通**；取决于「84 级怪物该用哪一行 `PlayerLevelReq`」，**`not-established`** |
| 17 | `stat 0x1921` 的语义 | 三个泛型类把它当 `.dat` 行号用；它不是 `Stats._row` | **`not-established`** |

**没有任何来源支持的**，明确记为不存在：狂暴计时 / 软狂暴 / DPS 硬门槛 / 多血条 /
无相位脚本以外的相位机 / 客户端侧的「几颗陨石」字面常量（那是 stat 值，不是代码常量）/
本族的「孤儿 GE」（**这一族 20 个 `Cleansing*`/`Exarch*` GE 每一个都被至少一个
`MonsterVarieties` 行引用，灭界者那 9 条孤儿在这族里没有对应物** —— `read-in-build`）。

---

## 10. 下一步（明确、可执行）

**已在本轮结案的**（原本是「下一步」，现在已经做完）：

- ~~反编译 `CleansingFireWall` 动作类~~ → **已做**：`0x141a3e440`，六态机 + 8 marker 环 + 2 个 stat 计时器（§5.7、§8.2）。
  锚点已由本报告**逐字节复核**：ctor 里 `FUN_1419f13b0(param_1, 0xdc62, …)`、
  `stat 0x3d5f / 1000.0`、门函数 `0x141a3e8f0`（242 B）里
  `(end - begin & ~7) == 0x40`、失败分支打串 `0x1434dfc00` + 事件哈希 `0x5d2a9f65`。
- ~~`CleansingBoss.ais` 解析~~ → **已结案为「不存在」**（§8.4）。

**仍然开着的**（按性价比排序）：

1. **`GeometryAttackBase::Deserialise` 的函数体与 wire 顺序。** 描述符给了名字、没给 VA；
   `GeometryAttack` 虚表有 4 个 `(this, stream)` 形状的候选槽（`0x141c52060` 394 B、`0x141c51aa0` 376 B、
   `0x141c51dd0` 331 B、`0x141c52000` 87 B），没有一个被证明是它。
   读法照 `MavenRotatingBeams`@`0x141bc2610` 的范式：找 `*(T*)(base + pos); pos += n` 的有界游标 + `FUN_142ce6a40` 的中止。
2. **`stat 0x1921` 的语义** —— 三个泛型类把它当 `.dat` 行号用，而它不是 `Stats._row`。
   办法：读 `0x141940aa0` 返回句柄的虚表实现，看 `(*vtbl)(handle, key)` 索引的是哪个数组。
3. **`*(uint*)(this+0x2d4)` 到底限的是什么** —— 它是 `CleansingFireWall` 的段数上限。
   读 `0x141b71600`（已命名的 `Melee` ctor，361 B），看它是否同时写 `+0x2d0` 和 `+0x2d4`。
4. **`0x2034ce26` 是什么组件查询** —— 它产出那 8 个 marker。
   这个哈希是函数内立即数，`dataref` 里没有行，字符串表也命名不了它。
5. **`ruleset 121 CleansingFireArenaRules` 怎么挂上去** —— `WorldAreas.Ruleset` 是 `None`，缺「谁引用 121」。
6. **wire 捕获**：Boss 创建包（`0x2bb`）里的 max life 字段 —— 用来解决 §3.1 的复算缺口。
7. **`__colN` 列的语义**（几何范围/角度/半径可能就在里面）+ `BaseResolvedValues` 的等级行选取（§9 #15 #16）。

---

## 11. 证据总表

| 结论 | 等级 | 锚点 |
|---|---|---|
| Boss = `CleansingBoss`，16 个 GE，15 个字段值 | `read-in-build` | `MonsterVarieties._row` 9588 |
| Gauntlet 与本体只差两列（Mods + `HASH16`） | `read-in-build` | `MonsterVarieties` 9589 |
| 竞技场 1300 / 84 级 / Boss 列表只有 9588 / **小怪池为空** / topology 1854 / **TSIFile 空** | `read-in-build` | `WorldAreas` 1300 + `Topologies` |
| **Uber = 同一张 1300，85 级，4 个碎片，Mod 8721** | `read-in-build` | `MapDeviceRecipes` 60（含 49/50） |
| 常规场 `Mods 7490`：不给经验、不掉经验 | `read-in-build` | `Mods` 7490 → stat 21373/19417 |
| **Uber 场 `Mod 8721`：怪物受到 −70% 伤害** | `read-in-build` | `Mods` 8721 → stat 16366 |
| Archive Reliquary(286) 是**宝库** | `read-in-build` | `WorldAreas` 286 + `MapDeviceRecipes` 21 + `UniqueChests` 33 |
| 全部 CastTime / 冷却 / 冷却组 / 倍率 | `read-in-build` | `GrantedEffects` + `GrantedEffectsPerLevel` |
| 全部 stat 名（物理转火、必点燃、不可格挡、陨石五项…） | `read-in-build` | `GrantedEffectStatSets` + `Stats` |
| 5 个 Mod 的真实效果（减速下限 −50%、眩晕 4 s、**免疫击退**…） | `read-in-build` | `Mods` 4134/4686/23585/32441/4121 + `Special_ModsKeys` 7475 |
| 槽 ↔ 招式 **硬链接**（5 条，非推断） | `read-in-build` | `GrantedEffects.Animation` → `Animation._row` → `.act` 槽名 |
| `CleansingFireWall` 1~5 **`Animation = NULL`**，不播任何 Boss clip | `read-in-build` | `GrantedEffects` 12177–12181 |
| CastTime == clip 长度（5 对） | `read-in-build` | `GrantedEffects` vs `monster_contact_clips` |
| 13 个 clip 的长度 / contact | `read-in-build` | `monster_contact_clips` 40238–40250 |
| 54 个事件的时间 | `read-in-build` | `monster_contact_clip_events` 58113–58169 **+** 原始 `.ao` 双源一致 |
| 42 发弹幕 = 42 个 contact / 50 ms 间隔 | `read-in-build` | `monster_stance_clips` 9027 的 42 元数组 |
| 弹体速度 750 / 半径 2 / 飞行 833 ms（触地 753 ms） | `read-in-build` | `Projectiles` 1192、`projectile_clips` 334 |
| `.act` 全文 / `.ot` 全文 / `.ot` 与 Gauntlet **md5 相同** | `read-in-build` | `CleansingBoss.act` 4744 B、`CleansingBoss.ot` 7766 B |
| 只有两个 stance，**无 stance3** | `read-in-build` | `CleansingBoss.act` / `.ot` 全文 |
| **近战 3 个伤害窗口**（锥 0.374–0.464 s；矩形 0.274–0.302 / 0.503–0.538 s） | `read-in-build` | `.ao` 的 `melee_data.damage_patterns` |
| 火焰墙落点 `[0,-25]` | `read-in-build` | `CleansingBoss.ot` Actor 块 |
| **火焰墙 = 8 marker 环 / 90° / 随机不重复 / 0.25s+stat** | `read-in-disassembler`（本报告逐字节复核） | `0x141a3e440`（`0xdc62`→`FUN_1419f13b0`、`stat 0x3d5f/1000`）、门 `0x141a3e8f0`（`==0x40`、串 `0x1434dfc00`、哈希 `0x5d2a9f65`） |
| 三个专属动作类；`PushMovingFlameWall` 是纯空壳 | `read-in-disassembler` | `ActionTypes` 1148/1149/1150，ctor `0x141a3e440`/`0x1412cfac0`/`0x141276eb0` |
| AI 与相位编排在服务器，不在客户端 | `read-in-disassembler` + `read-in-build` | §8.4 五条证据；GGPK `list "\.ais$"` → **0** |
| 召唤 1 只 / `alternate_minion` 610 → `CleansingFodder2Uber` | `read-in-build` | stat set 3637 + `SummonedSpecificMonsters` 593 |
| Fodder 是**地图影响怪**，不是 Boss 的加怪 | `read-in-build` | `MonsterPacks` 2848–2851、`MonsterPackEntries` 4633–4636 |
| 熔岩牛头人狂暴两砸 1.701/1.767 s | `read-in-build` | `monster_contact_clip_events`（profile 2114） |
| **Uber 灯额外挂 Cauterised Flesh**（buff 2063） | `read-in-build` | GE 7397 → `GeometryAttack` 926 → `BuffDefinition` 2063 |
| 特效树 124 + 54 文件；无第三目录 | `read-in-build` | `AtlasofWorldsBosses/cleansingfire/`、`cleansingfodder_minions/` |
| 玩家减益 = 腿骨/头骨两层 `.pet` + 循环音；地面符文独立 | `read-in-build` | `CleansingFire/epk/snake_debuff_player.epk`、`ao/snake_rune.ao` |
| 竞技场 4×4 单块、单 `mapboss` marker、**无圆形舞台** | `read-in-build` | `primordial_boss_3.dgr` / `arena.arm` |
| **灯阶段整场变黑**（`env_brightness` 0.085→0.0） | `read-in-build` | `endgameprimordialboss3_lantern.env` |
| 所有数值面板（42,002,733 等） | `[DATA]` | poedb 84 级行（**非本机复算**） |
| 相位门限 75 / 50%、语音线、Uber 描述 | `[COMM]` | maxroll 等，见 `notes/D-wiki.md` §3/§8 |
| 陨石阶段无敌 | `[WIKI]` | 3.17.1 补丁注 |
| 贤主飞在场开洞 6~10 颗 | `read-in-build`×2 + `[COMM]` | stat 15711 + `MiscBeams` 505 + 社区 |
| `__col2` 单位 / `stat 0x1921` / 档位选择条件 / `BaseResolvedValues` 读法 / ruleset 121 挂法 | **`not-established`** | 见 §9 #6 #8 #14–#17 |

**配套材料**（全部 5 份子报告共 **3448 行**，每条结论带锚点）

- 数据表逐项：[`notes/A-data-tables.md`](notes/A-data-tables.md)（852 行）+ `data/exarch-tables.json`（298 KB）
- 动画与特效：[`notes/B-animation-effects.md`](notes/B-animation-effects.md)（1255 行）+ `data/exarch-act.json` / `exarch-ao.json` / `exarch-ot.json`
- 时序与 clip 全表：[`notes/C-clips-and-timing.md`](notes/C-clips-and-timing.md)（503 行）+ `data/exarch-clips.json`
- 站外证据与冲突：[`notes/D-wiki.md`](notes/D-wiki.md)（296 行）
- 动作类反编译：[`notes/E-code-actions.md`](notes/E-code-actions.md)（653 行）

> **关于 E 的可靠性**：负责反编译的子代理在写完后崩掉了，最后一句是「Now fix the same addresses in the markdown note」，
> 所以它的地址**有可能残留笔误**。本报告**没有直接采信**其地址，而是把三条最关键的锚点**重新逐字节复核**过
> （§10 第一段列出复核结果，全部通过）。其余地址仍按 E 笔记引用，标 `read-in-disassembler` 并注明来自该笔记。
