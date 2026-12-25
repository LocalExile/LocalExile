# The Maven

这份记录说明贤主本体战的公开战斗机制、邀请与解锁流程，以及客户端表和资源中可核对的技能、动作类别、动画 clip、投射物和特效路径。这里的 **The Maven’s Crucible** 指邀请战场，**Absence of Mercy and Empathy** 才是使用 The Maven’s Writ 开启的贤主本体战场。

本报告以 PoE Wiki《The Maven》当前条目为公开机制主来源，以客户端表和少量 GGPK 元数据核对对象与表现资源。来源直接陈述的规则标作 **Wiki 直接记载**。客户端表和 ACT/OT/AO 内容标作 **read-in-build**。按命名相似度关联、但没有表外键或资源边证明的内容标作 **候选关联**。Maxroll 仅补充阶段编号和阈值，标作 **二手资料**。

静态调查的客户端可执行文件 `F:/LxClient/Game.exe` SHA-256 为 `cc8aa38345be2a837575215d2ce142ebecf7b007345843265b335ebb8ac5964c`，与 `ClientBuilds.cs` 中的 3.29.3c release build 327984 相同。当前表导出来自 `F:/LxClient`，`extract-stamps.json` 的 `tables` 记录为 version 6、2026-11-14；`extract-report.json` 记载 942 张表已解码且 schema mismatch 为 0。该 stamp 没有单独保存 GGPK build id，所以这里以可执行文件哈希确定客户端代码 build，以同目录导出表和本地 GGPK 资源作配套证据。

## 1. 遭遇身份与进入流程

| 对象                   | 客户端表证据                               | 确认内容                                                                                                                                                                            |
| -------------------- | ------------------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| 邀请战场                 | `WorldAreas` row 1796，`Id=MavenHub`  | 名称为 The Maven’s Crucible，区域等级 68。它是邀请战场，不是 Maven 本体战场。                                                                                                                          |
| Maven 本体战场           | `WorldAreas` row 1797，`Id=MavenBoss` | 名称 Absence of Mercy and Empathy，区域等级 84，boss key 为 `[9018, 9021]`。                                                                                                              |
| The Maven            | `MonsterVarieties` row 9018          | `Id=Metadata/Monsters/MavenBoss/TheMaven`，`BaseMonsterTypeIndex=Metadata/Monsters/TheCollector/TheCollector`，主体模型和 ACT 为 `TheCollector.ao/.act`。                                |
| Nucleus of the Maven | `MonsterVarieties` row 9021          | `Id=Metadata/Monsters/MavenBoss/MavenBrainBoss`，主体 AO 为跨目录资源 `Metadata/Monsters/ShaperCthulhuBoss/TheCollectorBrain.ao`，ACT 为 `Metadata/Monsters/MavenBoss/MavenBrainBoss.act`。 |

**read-in-build：** `WorldAreas.Bosses_MonsterVarietiesKeys` 把 MavenBoss 区域直接连到 Maven 与 Nucleus 两个 variety。The Maven 的表 ID 与美术资源路径不同，TheCollector 是模型/基类目录名，不是另一个 boss。`TheCollector.ot` extends `TheCollectorBase`，后者再继承通用 Monster 与 BossLifeBar 对象类型。Nucleus 的主体 AO、ACT 和 `.ot` 分处不同目录。

```mermaid
flowchart TD
  A[完成首个 T6+ 地图首领并取得 Maven's Beacon] --> B[在地图装置启用见证]
  B --> C[累计见证条件并由 Kirac 开启邀请]
  C --> D[完成 3、4、5、6 名首领的邀请]
  D --> E[完成 10-boss Atlas 邀请]
  E --> F[用 10 个 Crescent Splinters 合成 The Maven's Writ]
  F --> G[地图装置开启 Absence of Mercy and Empathy]
  G --> H[本体战 The Maven + Nucleus of the Maven]
```

`MavenFights` 有 11 个配置行。`Atlas1..Atlas5` 的 `WitnessesRequired` 分别为 3、4、5、6、10，区域等级为 73、75、78、80、83。`Void1..Void6` 是各类终局邀请组，区域等级 83，要求数为 3 至 5 个首领。Wiki 明确写明，10-boss 邀请完成后可以挑战 Maven 本体，Writ 由 10 个 Crescent Splinters 合成。首通邀请奖励与首通 Maven 的任务奖励属于不同阶段。

来源：客户端 `WorldAreas.json`、`MonsterVarieties.json`、`MavenFights.json`；[The Maven](https://www.poewiki.net/wiki/The_Maven)、[The Maven’s Beacon](https://www.poewiki.net/wiki/The_Maven%27s_Beacon)、[Maven’s Invitation](https://www.poewiki.net/wiki/Maven%27s_Invitation)、[The Maven’s Writ](https://www.poewiki.net/wiki/The_Maven%27s_Writ)。

## 2. 本体战阶段流程

Wiki 的机制条目描述 Maven 可攻击阶段、Nucleus 阶段和最后的五束光阶段。Maxroll 把流程拆成七个可操作阶段，并给出 Nucleus 的 66% 与 33% 阈值。下图采用 Maxroll 的编号便于看战斗顺序，阈值和编号属于二手攻略整理，客户端表与 Wiki 主文没有给出完整状态机编号。

```mermaid
flowchart TD
  S[Writ 开启本体战] --> M1[Maven 段 1<br/>普通投射物、Tri-Beam、Cascade of Pain<br/>Nucleus 同时使用球体技能]
  M1 -->|Maven 首条血条耗尽| B1[Brain Blast<br/>赶往外侧安全平台]
  B1 --> N1[Nucleus 段 1<br/>双旋转 Brain Beam、召唤地图首领<br/>二手攻略阈值 100% → 66%]
  N1 -->|Nucleus 退回轨道| M2[Maven 段 2<br/>增加 Memory Game、Circle Slam<br/>Nucleus 增加 Ion Cannon]
  M2 -->|Maven 血条耗尽| B2[Brain Blast<br/>清除剩余 Volatile Orbs]
  B2 --> N2[Nucleus 段 2<br/>双旋转 Brain Beam、召唤地图首领<br/>二手攻略阈值 66% → 33%]
  N2 -->|Nucleus 退回轨道| M3[Maven 段 3<br/>Memory Game、Circle Slam 与基础技能]
  M3 -->|Maven 血条耗尽| B3[最后一次 Brain Blast<br/>赶往外侧安全平台]
  B3 --> N3[Nucleus 最终段<br/>击杀 Nucleus]
  N3 --> F[Maven 最终段<br/>五束有缺口的旋转光束持续存在<br/>击杀 The Maven]
```

Wiki 记载 Maven 的战斗段重复三次，Nucleus 伴随战斗并使用自己的技能；Maven 在段间恢复血量。Nucleus 完成 Brain Blast 后，在 arena 中使用双光束和召唤首领，之后返回轨道并进入下一轮 Maven 段。最终阶段 Nucleus 不再作为普通目标活动，五束光束以中央塌缩体为视觉来源持续旋转。Maxroll 将整个遭遇称为四段 Maven 对三段 Nucleus，并给出两个中间 Nucleus 段的血量阈值。该编号不是从 `Rulesets` 行直接读出的状态编号。

Maven 段内的技能没有在公开资料或当前静态表中形成固定逐秒轮转表。以下按能力和阶段写出可见技能，不把技能表的 `CastTime` 当成冷却时间，也不把 ACT 行顺序当成实际施放顺序。

来源：[The Maven — Maven phases / Nucleus phases / Final phase](https://www.poewiki.net/wiki/The_Maven#Maven_phases)、Maxroll 的 The Maven Boss Guide（Phases 一节）。

## 3. 可见机制、动作预警与规避

| 使用者       | 招式                                      | 预警与动作                                                                                                            | 命中或场地结果                                                                                                     |
| --------- | --------------------------------------- | ---------------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------- |
| The Maven | 普通投射物                                   | 单发瞄准玩家的投射物。Wiki 未列专属语音。                                                                                          | 闪电伤害。客户端 `MavenProjectile` 资源记录提供独立投射物 AO。                                                                  |
| The Maven | Tri-Beam Claws                          | 台词 “Stand still!” 后，两组三束地面激光向相反方向移动。                                                                             | 高额元素伤害。要离开光束扫过的地面区域。                                                                                        |
| The Maven | Cascade of Pain / Frost Projectiles     | 台词 “A cascade of pain!” 后连续发射五枚穿透冰球。                                                                             | 冰伤害。Wiki 记载 Uber Maven 额外发射两枚。                                                                              |
| The Maven | Sun / Super Fire Projectile             | Maxroll 描述 Maven 跟踪玩家并蓄起大型火球，发射后可横向闪避。                                                                           | 命中爆炸并造成火伤害与 Ignite。Wiki 的 Uber 变化说明其额外发射四枚。                                                                 |
| The Maven | Collapse Volatiles                      | 台词 “Mine!”。场内 Volatile Orbs 转为紫色并追逐玩家，随后爆炸。                                                                      | 追踪压力与闪电爆炸。此前 Nucleus 已生成的球会转变行为。                                                                            |
| The Maven | Memory Game                             | 台词 “Death will not be an escape.” 后传送到 arena 中心并无敌。等待后以紫色闪光依次提示左、右、上三个区域。                                        | 玩家按相同顺序经过区域。Wiki 记载此机制有 60 秒冷却，并在后续 Maven 段及最终段出现。                                                          |
| The Maven | Memory Game Blast                       | 台词 “Scurry, scurry!” 后开始从中心扩大的全场爆炸，正确区域会闪绿，错误步骤会闪红并加快扩张。                                                         | 踩入已充能区域、完整区域被爆炸覆盖或完成序列时会触发高伤害爆炸。进入危险区域会获得 Maven’s Game，造成火、冰、闪电持续伤害并降低移动速度。                                 |
| The Maven | Circle Slam                             | 台词 “Do what I say!” 后先蓄力一个小圆区域，再爆发。                                                                              | 高额物理转元素伤害，必定施加 Ignite、Shock、Freeze，绕过 Block 与 Dodge。Wiki 将其列为 Maven Phase 2 与 3 技能。                         |
| Nucleus   | Volatile Orbs                           | 连续发射多枚球，随后沿 arena 环绕。                                                                                            | 延迟接触爆炸，造成闪电伤害。部分存活球可被 Maven 的 Collapse Volatiles 转为追踪球。                                                     |
| Nucleus   | Ball Lightning                          | 五枚慢速球连续横穿 arena。                                                                                                 | 碰撞爆炸并造成闪电伤害。                                                                                                |
| Nucleus   | Decelerating Projectiles / Gravity Well | 三枚投射物减速后转向追逐玩家，随后以冷伤爆炸。                                                                                          | 爆炸位置留下冷伤持续区域，并造成 50% action speed slow。Wiki 描述这些区域会随 Maven 段切换重置，但最终阶段不会清除。Uber Maven 中 Gravity Wells 持续全场。 |
| Nucleus   | Ion Cannon                              | 台词 “Death made real.” 后蓄力宽光束。                                                                                    | 高额冰与闪电伤害，必定三种元素异常，绕过 Block 与 Dodge。Wiki 将其列为 Maven Phase 2 与 3 同场技能。                                        |
| Nucleus   | Brain Blast                             | 脑体蓄力全场爆炸，台词包括 “Pain will be returned tenfold.”、“Time contorts.”、“Reality bends.”，落爆时说 “Space aligns.” 两侧小平台暂时开放。 | 玩家必须在爆炸前移至一个外侧平台。爆炸清除剩余 Volatile Orbs，造成极高多段物理转元素伤害并绕过 Block 与 Dodge。                                       |
| Nucleus   | Brain Beam 与召唤首领                        | 脑体阶段从两侧平台方向生成两束旋转光束，并持续召唤地图首领。                                                                                   | 触碰光束施加 Maven’s Punishment，最大元素抗性降低 10%，10 秒内停止 Life 与 Energy Shield 恢复。                                     |
| Nucleus   | 最终五束 Brain Beam                         | Nucleus 在中心塌缩后生成五束旋转光束。每束带一个会移动的安全缺口。                                                                            | 触线施加 Maven’s Punishment。Wiki 明确写 Leap Slam 不能跳过光束。                                                          |

Wiki 特别说明 Memory Game 从错误区域开始时未必会计作错误，正确起步才会以绿色闪烁确认第一步。该注记与攻略“错步后几乎无法完成”的简化说法不同，应以 Wiki 的更具体规则为准。普通遭遇、Uber 遭遇与不同游戏版本的球体持留规则也有差别。

来源：[The Maven](https://www.poewiki.net/wiki/The_Maven)、Maxroll 的 The Maven Boss Guide（Skills Breakdown 一节）。

## 4. Maven 的客户端技能表与动作

`MonsterVarieties.GrantedEffectsKeys` 是 variety 到 GrantedEffects 的直接表关系。以下 CastTime 均来自 GrantedEffects，单位为毫秒。**CastTime 是技能数据的动作时长，不是 Wiki 所说的冷却间隔，也不足以单独确定伤害结算时刻。** `Animation` 是 Animation 表行号；为空表示该行没有显式动画类别，不能据此推断客户端无动画。

| variety / GrantedEffects 行              | 客户端技能名                                                    | CastTime | 动作类别与 ACT 线索                                                                  | 可以确认的关联                                                                                                                                                                                                       |
| --------------------------------------- | --------------------------------------------------------- | -------: | ----------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| The Maven 9018 → 6810                   | `TeleportMaven`                                           |     1500 | Animation 51 `HeavyStrike`，ACT `HeavyStrike = teleport_01`                    | 表行直接连到 HeavyStrike 类别，动作 clip 名来自 TheCollector.act。                                                                                                                                                           |
| The Maven 9018 → 6811                   | `TeleportMavenToCentre`                                   |     2500 | Animation 51 `HeavyStrike`，ACT `HeavyStrike = teleport_01`                    | 同一类别，不同 CastTime；中心传送用途来自技能名和 Wiki 阶段叙述。                                                                                                                                                                      |
| The Maven 9018 → 11748                  | `MavenProjectile`                                         |     1500 | Animation 为空。TheCollector.act 有通用 `SpellProjectile` 动作链                       | Projectiles row 1065 同名资源为 `MavenProjectile`，速度 2250、碰撞半径 3、AO 指向 `.../Maven/basic_projectile2/b_projectile2.ao`。GrantedEffects 与 Projectiles 之间没有显式外键，伤害技能和 projectile row 的连接是候选关联。                         |
| The Maven 9018 → 11739                  | `MavenEASLaserBarrage`                                    |     5000 | Animation 33 `SpellAreaOfEffectCold`，ACT clip `carpet_bomb_01`                | 这是直接的技能类别到 ACT clip 关联。没有数据直接证明它就是 Wiki 的 Tri-Beam Claws。                                                                                                                                                     |
| The Maven 9018 → 11740                  | `MavenEASCannon`                                          |     3500 | Animation 34 `SpellAreaOfEffectLightning`，ACT clip `cannon_01`                | TheCollector.act 显式将 clip 关联到 `.../Maven/on_act/cannon_01/ao/rig.ao`。                                                                                                                                         |
| The Maven 9018 → 11741                  | `MavenEASCircleSlam`                                      |     3000 | Animation 35 `SpellAreaOfEffectChaos`，ACT clip `spellcast_aoe_01`             | clip 类别有直接关联，具体与 Wiki Circle Slam 的关系没有独立外键证明。                                                                                                                                                                |
| The Maven 9018 → 11725                  | `MavenCircleSlam`                                         |     1000 | Animation 为空，ActiveSkill 是 `effect_driven_spell`                              | Wiki 的 Circle Slam 招式名相同，静态表没有对应 ACT clip 字段。                                                                                                                                                                 |
| The Maven 9018 → 11736–11738            | `MavenMemoryGame`, `MavenMemoryGame2`, `MavenMemoryGame3` |     7500 | 均使用 ActiveSkill `maven_memory_game`、ActionType `MavenMemoryGame`，Animation 为空 | `GrantedEffectStatSets` 的 `upheaval_number_of_spikes` 分别为 3、5、6，持续时间字段为 12000。这个数值说明客户端有三个参数变体，单凭字段名不能把它直接等同于 Wiki 的记忆序列长度。                                                                                   |
| The Maven 9018 → 11749                  | `MavenCannonColdProjectile`                               |     1000 | Animation 为空                                                                  | 同名 Projectiles row 1063 指向冷色投射物 AO，速度 1500、碰撞半径 4。该表间关系由命名与项目资源行吻合，未看到显式 FK。                                                                                                                                  |
| The Maven 9018 → 11750                  | `MavenSuperFireProjectile`                                |     3000 | Animation 24 `SpellProjectileFire`，ACT clip `cannon_super_01`                 | TheCollector.act 显式关联 `.../Maven/on_act/cannon_super_01/ao/onact_cannon_super.ao`。Projectiles row 1064 同名，AO 为 `.../cannon_01/fire_projectiles/f_projectile.ao`，速度 750、碰撞半径 4。Maxroll 将大型火球称作 Sun Projectile。 |
| The Maven 9018 → 11751                  | `MavenSuperFireProjectileImpact`                          |     1000 | Animation 为空                                                                  | 命中后的区域辅助 effect，ActiveSkill 指向 `geometry_spell`。                                                                                                                                                              |
| The Maven 9018 → 11761                  | `MavenCollapseVolatiles`                                  |     2500 | Animation 13 `GroundSlam`，ACT clip `detonate_01`                              | 该 effect 名称与 Wiki 的 Collapse Volatiles 对应。ACT 只证明动作类别和 clip，不证明被改变的 orb 在画面中的逐帧表现。                                                                                                                            |
| Enraged variant 9019/9020 → 11734/11735 | `MavenRotatingBeams`, `MavenRotatingBeamsBackwards`       |   各 1000 | ActionType 为 `MavenRotatingBeams`，Animation 为空                                | 只出现在 Enraged variety 的 granted-effect 列表。不能据此把它直接等同最终阶段 Nucleus 的五束 Brain Beam。                                                                                                                               |
| The Maven 9018 → 11742–11747            | `MavenLaserBarrageMoveDaemon1–6`                          |   各 1000 | ActiveSkill `move_daemon`，无 Animation                                         | 六个 helper effect 与六个 InvisibleFire target variety 9030–9035 同属 Maven 数据。它们说明 beam barrage 有分开的移动/目标实体，不足以单独推出六道可伤害光束的完整时序。                                                                                    |

**read-in-build：** `Animation[24/25/33/34/35/51]` 分别为 `SpellProjectileFire`、`SpellProjectileCold`、`SpellAreaOfEffectCold`、`SpellAreaOfEffectLightning`、`SpellAreaOfEffectChaos`、`HeavyStrike`。`TheCollector.act` 将这些动作类别映射到上述 clip。除明确写出 `effect "..."` 的动作外，ACT 没有给每个 skill 单独连接一个 AO 文件。


## 5. Nucleus 技能、投射物与辅助 effect

Nucleus row 9021 的 GrantedEffectsKeys 共有 16 项。主技能与辅助 effect 分开记录，避免把内部投射物碰撞处理误当成额外的玩家招式。

| GrantedEffects 行 | 客户端技能名                                                                                                       | CastTime | 动作 / 资源证据                                                                                                                                             | Wiki 能力对应                                                        |
| ---------------- | ------------------------------------------------------------------------------------------------------------ | -------: | ----------------------------------------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------- |
| 11723            | `MavenBrainChargeBeam`                                                                                       |     3000 | ActiveSkill row 1695 `maven_brain_charge_beam`，ActionType row 1098 `MavenBrainChargeBeam`，HASH16 6037。Animation 为空，ACT 无同名 action key。                | 与脑体束光类能力相符，但不能仅据名字指定为 Brain Beam 或 Ion Cannon。                   |
| 11724            | `MavenBrainIonCannon`                                                                                        |     6000 | ActiveSkill `effect_driven_spell`，Animation 为空。MavenBrainBoss.act 有 `SpellAreaOfEffect = ion_cannon_01`，但 GrantedEffects 行没有 animation 关联，二者的逐行连接未证实。 | Wiki 的 Ion Cannon，phase 2/3 蓄力宽束。                                |
| 11726            | `MavenBrainBeamBlast`                                                                                        |     4000 | Animation 24 `SpellProjectileFire` → MavenBrainBoss.act 的 `epic_beam_01`。ACT 没有给这行附加 AO。                                                              | 名称与 Brain Blast/束光类语义相似，但 Wiki 的全场爆炸并未由这行的资源字段单独证明。              |
| 11727            | `MavenBrainProjectileBlast`                                                                                  |     3000 | Animation 25 `SpellProjectileCold` → `epic_projectile_01`，ACT 显式连接 `.../brain/on_act/epic_proj_01/ao/rig.ao`。                                         | 投射物类动作。Wiki 的 Ball Lightning 与 Nucleus 投射物叙述可作行为参考，不把它们强行合并为同一招。 |
| 11728            | `MavenBrainLargeProjectileBarrage`                                                                           |     8000 | Animation 20 `SpellProjectile` → `epic_barrage_01`。                                                                                                   | Wiki 名称为 Nucleus 的投射物弹幕。                                         |
| 11729            | `MavenBrainSmallProjectileBarrage`                                                                           |     4000 | Animation 20 `SpellProjectile` → `epic_barrage_01`。                                                                                                   | 小型弹幕变体。                                                          |
| 11752–11754      | `MavenBrainDeceleratingProjectile`, `...2`, `...3`                                                           |   各 1000 | 无显式 Animation。Projectiles rows 1070–1072 指向共同的 `.../brain/decelerating_projectile/rig.ao`，速度 750、碰撞半径 3、使用目标位置。                                       | Wiki 的三枚减速追踪弹与 Gravity Well。                                     |
| 11730–11732      | `MavenBrainProjectileBlastMPS`, `MavenBrainLargeProjectileBarrageMPS`, `MavenBrainSmallProjectileBarrageMPS` |   各 1000 | helper 行，Animation 为空，ActiveSkill 为通用 projectile spell。                                                                                               | 辅助投射物处理，不单列成新招式。                                                 |
| 11733            | `MavenBrainLargeProjectileImpactGS`                                                                          |     1000 | ActiveSkill `geometry_spell`，Animation 为空。                                                                                                            | 大型弹幕的命中辅助 effect。                                                |
| 11756            | `MavenBrainProjectileBarrageExplode`                                                                         |     1000 | 区域命中辅助 effect，Animation 为空。                                                                                                                           | 不足以证明一个独立的额外 boss 招式。                                            |
| 11762–11763      | `MavenBrainBeamVolatileExplode`, `MavenBrainIonCannonVolatileExplode`                                        |   各 1000 | 区域爆炸辅助 effect，Animation 为空。                                                                                                                           | 用于束光或 Ion Cannon 相关的 Volatile 爆炸路径，具体调度逻辑未由表单独揭示。                |

投射物表还给出 MavenBrainProjectileBlast row 1060，AO 为 `.../brain/projectiles/sml_projectile.ao`，速度 750、碰撞半径 2；LargeProjectileBarrage row 1061，AO 为 `.../brain/projectile2/big_projectile.ao`，速度 300、半径 3；SmallProjectileBarrage row 1062 使用 sml_projectile AO，速度 750、半径 3；MavenCannonColdProjectile row 1063 和 MavenSuperFireProjectile row 1064 的路径与属性见上一节。Projectiles 表没有 `ActiveSkill` 或 `GrantedEffect` 外键字段，因此这些行与技能的关系以行名、技能 stat set 和资源命名交叉核对，不能称为一条显式表 FK。

### Nucleus 的 ACT 与 AO 层次

`MavenBrainBoss.act` 的动作类别包括 `Melee = epic_projectile_01`、`Emerge = intro_01`、`SpellAreaOfEffect = ion_cannon_01`、`SpellProjectile = epic_barrage_01`、`SpellProjectileFire = epic_beam_01`、`SpellProjectileCold = epic_projectile_01`。`SpellProjectileCold` 显式连接 on-act AO `.../brain/on_act/epic_proj_01/ao/rig.ao`。Nucleus 主体 AO 是 `TheCollectorBrain.ao`，不能和该 on-act projectile AO 混为一项资源。

主 Maven 对象的 ACT 还把 `Emerge` 映射为 `start_fight_01` 并连接 intro rig AO，把 `SpellProjectile` 后续动作连接到 `spellcast_projectile_02` rig AO。Memory Game 相关动作标签包括 `ChangeToStance4=memory_start_01`、`HookOut=memory_start_01`、`Cyclone=memory_channel_chill_01`、`BlastRain=memory_chill_to_angry_01`、`LongOpen=memory_channel_angry_01`、`HookIn=memory_finish_01`。这些是 ACT 中的 clip/action 名，Wiki 的区域规则解释其玩家用途；仅凭标签无法还原动画的每一帧和同步时间。

抽样 `.ot` 对象还显示主 Maven 从 base object 加载 alive、death、memory-game teleport 与 revive 等 EPK；Nucleus `.ot` 有 brain bodyfx、beam-down energy、beam-shield AO 路径。`MonsterVarieties.EPKFile` 对 Maven 和 Nucleus 都为空，这表示该字段没直接给 EPK 文件名，不是否定 `.ot` 的 AddEffectPack/RemoveEffectPack 资源引用。

### 子实体及非终局 Maven 变体

| MonsterVarieties 行  | 对象                                                                            | `GrantedEffectsKeys` / 资源                                                                                                   | 作用边界                                                                                                                                                                  |
| ------------------- | ----------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| 9023                | `MavenBrainOrbitDaemon`，显示名 Volatile Core                                     | effects `[406,11757,11758,11759,11760]`；ACT `TheCollectorBrainOrbitDaemon.act`；AO `.../brain/projectiles/sml_projectile.ao` | `406` 是通用 `Melee`；11757/11758 是 `MavenBrainOrbitDaemonExplode` 的普通/Enraged 变体；11759/11760 是普通/紫色 `MavenVolatileExplodeNoCast`。它是 Nucleus 发出的 orb 子实体，不计作一个新 boss 主招式。 |
| 9024–9025           | `MavenBrainVoidsandDaemon` 与 Gauntlet 变体，显示名 Volatile Core                    | normal effect `[8844,11755]`，Gauntlet `[8847,11755]`；AO `.../brain/decelerating_projectile/rig.ao`                          | 8844/8847 是 `MavenBrainVoidsand` 变体，11755 是 `MavenBrainDeceleratingProjectileExplode`。与减速投射物/Gravity Well 的关联由同组资源路径和表名支持。                                            |
| 9030–9035           | 六个 `MavenLaserBarrageTarget` Invisible variety                                | 每个都带 effect 1872 `MavenLaserBeamImpacts`，共用 InvisibleFire ACT/AO                                                            | 表明 laser barrage 使用多个独立目标/影响实体。六个目标数据不能单独证明光束数量、转速或落点时序。                                                                                                              |
| 9026–9029、9036–9040 | `TheMavenMap` / supporter / proving-ground 与 Chill、Degen、Volatile、Beam Orb 变体 | `MonsterVarieties` 指向 `TheCollectorMap*.act`、supporter AO 与 `buffing_orbs/buff_orbs.ao`                                     | 这些是地图见证/辅助对象的另一套 kit。它们不属于 Maven Writ 本体战中 The Maven + Nucleus 的核心 GrantedEffects 列表。                                                                                 |

**read-in-build：** 主体与子实体之间由 `MonsterVarieties` 的 `GrantedEffectsKeys` 连接。表中的 `MavenBrainOrbitDaemonExplode`、`MavenBrainDeceleratingProjectileExplode` 和 Invisible target effect 说明实现会拆分主体施法、orb 实体和命中处理。当前 client resource layer 没有把这些所有子实体与每个公开 Wiki 招式做完整外键映射，以上只按原始 FK、同组表名和路径描述。

## 6. 资源与代码交叉证据

| 结论                                                       | 证据链                                                                                                           | 等级                                                             |
| -------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------- |
| 最终战同时配置 The Maven 与 Nucleus                              | `WorldAreas row 1797` → variety keys `[9018,9021]` → 两条 `MonsterVarieties` 对象记录                               | read-in-build                                                  |
| The Maven 资源使用 TheCollector 身份目录                         | Maven row 9018 的 BaseMonsterTypeIndex / ACTFiles / AOFiles 指向 `TheCollector`；GGPK 中对应 `.ot/.act/.ao`          | read-in-build                                                  |
| Nucleus 主体与技能效果文件跨目录                                     | MavenBrainBoss variety 的 ACT/主体 AO 路径，GrantedEffects 与 Projectile 行指向 Maven/brain 下的 projectile 与 on-act AO   | read-in-build，部分 projectile 子关系为候选关联                           |
| MavenBossFightRules 控制 arena rings 与 Memory Game visuals | Rulesets row 112；S→C `0x001e` 的 start/stop ring 字符串及 `0x02c9` 子 id 0/1/2 的状态、浮点参数、stop/start 控制路径             | 已登记的 read-in-disassembler 证据，见 `21-hideouts.md`                |
| Nucleus charge beam 有动作构造函数链接                            | ActionType row 1098 `MavenBrainChargeBeam` / HASH16 6037；resource layer 记录其实现锚点 `0x14198242d` 与 `0x14127a43d` | read-in-disassembler，引用 `Agents/docs/re/resource.json` 的既有实现链接 |
| Maven Memory Game 与 Rotating Beams 有动作构造函数链接             | ActionTypes rows 1100/1099，resource layer anchors `0x141bc0b7f` / `0x141bc1c80`                               | read-in-disassembler                                           |

`read-in-disassembler` 的动作实现链接来自现成 RE resource layer。这里复述索引中保存的符号/锚点，不为这些函数新增名字，也不把调用边扩大解释成完整技能调度逻辑。

## 7. Uber 变化与版本分歧

当前 PoE Wiki 写明 Uber Maven 由四个 Reality Fragments 开启，区域等级 85，区域带 70% less damage taken；Cascade of Pain 多两枚、Sun projectile 多四枚、Gravity Wells 全程保留、Tri-Beam Claws 施加 Maven’s Punishment、Memory Game 更快。Maxroll 页面仍写五个 Reality Fragments。此处采用 Wiki 当前页面规则，Maxroll 只用于阶段拆分和招式导览。

| 项目              | 标准 Maven               | Uber Maven                    |
| --------------- | ---------------------- | ----------------------------- |
| 入口              | The Maven’s Writ       | 四个 Reality Fragments（当前 Wiki） |
| Arena modifier  | Wiki 未列该 Uber modifier | 70% less damage taken         |
| Cascade of Pain | 五枚顺序冰球                 | 多两枚                           |
| Sun projectile  | 基础火球                   | 多四枚                           |
| Gravity Wells   | 按 Maven phase 重置，最终段保留 | 全程持续                          |
| Tri-Beam Claws  | 地面扫线                   | 另施加 Maven’s Punishment        |
| Memory Game     | 标准节奏                   | 播放更快                          |

来源：[The Maven — Uber boss variant](https://www.poewiki.net/wiki/The_Maven#Uber_boss_variant)、Maxroll 的 The Maven Boss Guide（Uber Maven 一节）。

## 8. 证据边界与未决项

- 当前资料足以列出公开招式、玩家可见预警、阶段用途和多条表行/动画/资源路径。静态表没有完整 boss AI 状态机，因此不能从中复原每招的随机选择权重、冷却调度、目标更新频率或每个 build 的伤害数字。
- `GrantedEffects.Animation` 是 Animation 类别的行号，ACT 将类别映射为 clip。该字段为空的技能不因此变成“无动画”；它可能依赖 `ActionType`、stance、effect-driven spell 或脚本驱动。本报告没有把 `Animation=null` 的技能猜成静止动作。
- 当前本地 `re.db` 的 `animation_clip` 表为 0 行。clip 名直接从少量 Maven `.act` 样本读取，未批量提取所有 AO/EPK，也未检查游戏运行时画面。因此报告可以确认资源引用和动作类别，不能用静态资源名保证最终渲染长相或技能命中时刻。
- 三套 Memory Game StatSet 的 `upheaval_number_of_spikes` 为 3、5、6。Maxroll 简化描述主要阶段为 3 格与 6 格，Wiki 页面则记载部分记忆规则；这些数据不足以把每个 spike 值直接解释为完整序列长度。
- `MavenEASLaserBarrage`、`MavenEASCannon`、`MavenEASCircleSlam` 是 Maven 主体实际引用的 GrantedEffects。EAS 前缀的项目内部含义未在所查表字段中定义。它们不能仅凭名字就与 Wiki 的 Tri-Beam、Ion Cannon 或 Circle Slam 一一绑定。
- `MavenRotatingBeams` / `MavenRotatingBeamsBackwards` 出现在 Enraged variety 的 effect 列表中，Wiki 最终五束光则归于 Nucleus collapse 阶段。二者名称相似，但目前没有直接资源外键证明为同一技能。
- `MavenBrainChargeBeam` 有 ActionType HASH16 和实现锚点，但其 GrantedEffects.Animation 为空，Nucleus ACT 也没有同名类别。本次不能为它指定专属 clip 或 AO。
- Maxroll 阶段指南与当前 Wiki 对 Uber 入场碎片数量不同。来源存在直接冲突时，本报告按当前 Wiki 条目写规则，并保留 Maxroll 作为阶段流程的次级佐证。

## 8.1 实机验证（2026-12-15/16，3.29.3c patched client）

下列条目是**在跑着的客户端里**读出来的，不是静态表推断。服务器侧对照见 `Modules/Core/Game/Monster/MavenFight.cs`。

### 8.1.1 竞技场几何（read-in-build，服务器日志读出的放置点）

`MavenBoss` 区域的房间点与 boss 位（服务器 `ArenaCentre` 读 `Metadata/MiscellaneousObjects/ArenaMiddle`）：
竞技场中心 **(229, 229)**，两侧浮台中心 **(131, 230)** 与 **(327, 228)**，入口 spawn 在 (125, 224)。
中心到浮台约 98 格，因此主圆盘半径约 90 格、浮台在圆盘外缘上。
Nucleus 的初始位 (327, 228)（浮台上），本体初始位约 (294, 230)（房间点 `mapboss2`）。

房间数据（`data/room-points.json` 的 `Metadata/Terrain/EndGame/MapAtlasMaven/Rooms/hub_alt.arm`）把这个几何
说得更准：房间自己的 `ArenaMiddle` 在 (183,183)，`mapboss1` (248,184)、`mapboss2` (284,184)、
**`default` (85,184)**；把这套坐标平移到实机的 ArenaMiddle (229,229)（偏移 +46,+46）后：

| 房间点                   | 房间坐标      | 实机坐标          | 是什么                  |
| --------------------- | --------- | ------------- | -------------------- |
| `ArenaMiddle`（doodad） | (183,183) | **(229,229)** | 场地中心，Memory Game 的原点 |
| `default`（point）      | (85,184)  | **(131,230)** | **入口点 = 侧平台 A**      |
| `mapboss1`（point）     | (248,184) | (294,230)     | 本体 TheMaven 的站位      |
| `mapboss2`（point）     | (284,184) | (330,230)     | 核 MavenBrainBoss 的站位 |

**侧平台 A 就是房间的入口点，平台 B 是它关于中心的镜像**（A=(131,230) → 镜像 (327,228)）。
服务端据此判定「站在平台上」（`MavenEncounter.EnsurePlatforms` / `OnPlatform`，半径 20 格），
两侧浮台因此与客户端自己的 `mavenplatform_*.ot` 落在同一处。


### 8.1.2 两个 actor 的 clip index（read-in-build，`monster_contact_clips`）

TheMaven 的 contact profile 是 **1942**，MavenBrainBoss 是 **1943**（`monster_contacts` 表）。服务端的
`AnimationUpdate(id, 0, clip, 1)` 用的是这两个 profile 里的 clip index：

| clip | TheMaven (1942)                                | MavenBrainBoss (1943)                   |
| ---- | ---------------------------------------------- | --------------------------------------- |
| 1    | `cannon_01`（3500 ms，contact 999）               | `epic_barrage_01`（4000 ms，contact 1100） |
| 2    | `cannon_super_01`（3000 ms，contact 1782）        | —                                       |
| 3    | `carpet_bomb_01`（5500 ms）                      | `epic_beam_01`（4000 ms，contact 1700）    |
| 4    | `epic_projectile_01`（2000 ms）                  |                                         |
| 6    | `detonate_01`（2500 ms，contact 1477）            | —                                       |
| 11   | —                                              | `ion_cannon_01`（6000 ms，contact 0）      |
| 14   | `idle_01`（4000 ms）                             | `landed_death_01`（4000 ms）              |
| 17   | `landed_teleport_01`（2500 ms，contact 1483）     | `take_off_01`（3000 ms）                  |
| 18   | `memory_channel_angry_01`（2666 ms）             | —                                       |
| 19   | `memory_channel_chill_01`（4000 ms）             | —                                       |
| 20   | `memory_chill_to_angry_01`（2000 ms）            | —                                       |
| 21   | `memory_finish_01`（1666 ms）                    | —                                       |
| 22   | `memory_start_01`（7500 ms，contact 696）         | —                                       |
| 24   | `spellcast_aoe_01`（3000 ms，contact 0）          | —                                       |
| 25   | `spellcast_projectile_01`（1500 ms，contact 645） | —                                       |
| 29   | `teleport_01`（1500 ms，contact 666）             | —                                       |

**顺序很重要**：`AnimationUpdate` 必须**在 0x1ab 动作包之后**发，否则客户端会用动作自己的 clip 选择覆盖它
（服务器改成 `actionStarted` 回调里延后 10 ms 发，实测有效）。

### 8.1.3 运行时观察到的行为

- **普通弹**：`MavenProjectile` 从本体位置以 2250 units/s 飞出，命中玩家有 0x01af。
- **Cascade of Pain**：`MavenEASCannon`（cannon_01）作为可见施法，随后 5 发 `MavenCannonColdProjectile`
  按 ~130 ms 间隔连发，符合 wiki 的「五枚连续穿透冰球」。
- **记忆游戏**：`Death will not be an escape.` 之后本体传送到场地中心并播放 `memory_start_01`；
  紫色扩散圈（`memory_game/dmg_circle/dmg_circle.ao`）在客户端是**一个包裹全场的球体**，
  40 秒常驻会把整个竞技场罩住 —— 服务端改成短命小圈。2026-12-20 实机反馈显示旧的“每秒一个 1.15 s 圈”
  不是扩散动画，且红绿反馈与粉色提示的判定阶段容易混在一起。第一版尝试每 0.15 s 重画圈，09:54 实机运行中
  连续创建/删除约 50 个短命 effect 后客户端 stall 并在 12 s 后断开，已回退到 1 s 节奏并去掉瞬时对象上的显式
  clip。最终实机对照确认根因是 **AnimationUpdate clip 索引是 1-based，不是 AO 数组的 0-based**：1 `appear`、
  2 `flash`（粉色 flash.epk）、3 `flash_fail`（红色）、4 `flash_start`（不用）、5 `flash_success`（绿色）。
  之前把 1 当粉色、4 当绿色，实际分别播了 `appear` 和 `flash_start`，所以出现“红闪先于粉闪/红绿消失”的假象。
  当前映射：Showing 每序列项发 index 2 粉色；Solving 踩对发 index 5 绿色，踩错发 index 3 红色；`MemoryFeedback`
  仅在 Solving 阶段可执行。Solving 开始时把玩家当前扇形记为基线，之后第一次踩错（cursor 0）也会红闪。
  序列展示完进入 1.5 s 的 Launching 阶段播放 `memory_chill_to_angry_01`，之后才开放踩格判定。扩散圈改为一个持久
  `dmg_circle` effect：创建后显式播放 1-based clip 2 `loop`，每 100 ms 用 0x2bc Positioned component 0 update
  （mask 0x20，读 UF32 scale + 两个 stretch，reader `0x141e33c50`）把 scale 从 0.02 平滑更新到 `progress`，
  900 单位前向 socket 对应 90 格，与伤害半径一致；不再反复创建/删除对象。失败流程改为播放 `wideexplosion.ao`
  的 `once` clip（1-based 1），等其 t=4.0 s 的 boom 粒子和 ScreenShake 时刻再执行 `HitTraced` 与后续 DoT，
  `dmg_circle` 的 `explode` clip 也在此时播放，避免伤害先于爆炸动画。踩对一步除了绿色反馈和减速外，还会把
  `memChargeProgress` 回退 `MemoryCorrectRetreat = 0.08`（8% 竞技场进度，开发值），下一次 100 ms 的 Positioned
  scale 更新会把扩散圈同步缩小。
- **Nucleus 轨道绕行**：之前每 0.6 s `Teleport` 到下一个角度点，实机表现为轨道上不断瞬移；现改为
  `boss.Walk.SlideToRoundedCell(from, to, seconds, now)` 与客户端 `MoveTo(id, to, seconds, FollowTerrain)` 同时间
  发送，角速度 `OrbitAngularSpeed = 0.12 rad/s`（约 52 s 一圈），轨道上每 0.25 s 更新一小段弦，从中心入场时
  用 1.5 s 的首次滑行。
- **Volatile Orb**：客户端会自己画成蓝色球体并跟随本体；实机日志显示若服务端不回收，实体编号会一路涨到 0x70+，
  场地被球体填满。原版是核一次吐 3 个、绕场、碰到玩家才爆、Brain Blast 全部清空。
- **血条**：召唤的地图 Boss 用 `Unique` 会各自顶出一条 boss 血条（实机左上角出现 3 条）。服务端改用 `Rare`。

### 8.1.5 Brain Blast 的环门（实机，2026-12-16；已作废）

> 本节的旧环门消息（`maven_boss_start_rings` 等）已被 ruleset 112 state-1 快照与 `SetOuterPlatforms` 取代，
> 现行实现见下文“外圈轨道旋转、外侧平台开放与记忆游戏惩罚修正”与 §8.1.13。

Brain Blast 蓄力 4 秒后爆炸，爆炸伤害落到**没有站在两侧平台**的人身上（服务端按镜像出的平台中心 (131,230)/(327,228)、
半径 20 格判定）；爆炸同时清空全部 Volatile Orb。
环门的三条消息按顺序发：Blast 开始时 `0x001e maven_boss_start_rings` + `0x02c9` sub-id 2（start rings），
爆炸后 `0x001e maven_boss_stop_rings` + sub-id 1（stop rings），sub-id 0 带 state + 4 个 f32 是环的视觉状态。
**客户端把 sub-id 0 的 state 解释成什么，目前没有静态实证** —— 服务器只发「初始状态」与「爆炸后恢复」两个值，
不把 1/2 当成「成功/失败」的语义。

### 8.1.6 逐技能实测记录（2026-12-16，MavenDebug 文件驱动）

| 技能                  | 画面                       | 日志                                                 |
| ------------------- | ------------------------ | -------------------------------------------------- |
| basic (11748)       | 本体射出一枚蓝白色弹               | `releases Metadata/Projectiles/MavenProjectile`    |
| cascade (11740)     | `cannon_01` 施法 + 5 发冷弹连发 | 5 × `MavenCannonColdProjectile`，间隔 ~130 ms         |
| tri-beam (11739)    | 紫色光柱从上方落下                | `hit ... dmg=13-20/433-649/433-649/433-649`        |
| super-fire (11750)  | 橙色大火球膨胀后炸开               | `skill=super-fire effect=11750 clip=2`             |
| circle-slam (11741) | 中心大爆点                    | `hit ... dmg=22-33/721-1082/721-1082/721-1082`     |
| memory (11736-38)   | 本体传送到中心、紫色罩              | `Death will not be an escape.` → `Scurry, scurry!` |
| ion (11724)         | 贯穿全场的蓝白光束                | `ion_cannon_01`（clip 11，6 s 蓄力）                    |
| beams (11723)       | 两条旋转脑光束                  | `hit ... dmg=1-1/31-46/31-46/31-46`（93-140 的三等分）   |
| blast (11726)       | 蓝色冲击罩扩散至竞技场边缘后爆炸     | `Space aligns.` → `Nucleus of the Maven!`          |
| final-beams         | 五束旋转光束扫过                 | `rotating_fbb` 三件套                                 |

伤害分量按「物理 → 火/冰/电 各一份」呈现（2185-3278 的三等分是 728-1092，实测 721-1082）。

#### 转阶段流程与 Nucleus 旋转光束修正（2026-12-20 二轮，依据实机截图 + 伤害卡）

- **已作废**（现行 `BlastLeadSeconds = 0`，金色提示改为 forcefield 切换，见下文与 §8.1.13）：转阶段 2 s 缓冲：Maven 血条打空进入 Intermission 后不再立刻开始 Brain Blast。`MavenEncounter.BlastLeadSeconds = 2.0`，`BlastAt = now + 2.0 + 4.0`；`MavenBrainFight.Act` 的 `BlastRunning` 分支只在 `now >= BlastAt - BlastSeconds` 时才开始 clip 3 + 蓝色罩子（`center_explosion/arena_explosion.ao`）。缓冲期间 `MavenFight.FlashSafePlatforms` 用 `reveal_platform.ao` 的 1-based clip 4（`flash_start`，暖金色 spark + fire_flare）在两侧安全平台（PlatformA/B）各放 3 个 120° 扇形（scale = PlatformRadius/50 = 0.4）组成金色闪烁圆盘，标定躲避点。
- 蓝色罩子寿命：`BlastSeconds + 0.15`（原来 +1.2），冲击粒子不再延续进贤主之核战斗场景。旧的双旋转脑光束蓝色粒子视觉（每 0.35 s 生成 `rectangle_beam/rectbeam.ao`）已删除。
- Nucleus 旋转光束（11723 Brain Charge Beam，台词面板 "Maven's Punishment"）：贤主之核固定在竞技场正中（Ticks 中 NucleusActive 时 Teleport 到 centre 后不再走轨道），沿一条直线发射两段较细光束，**逆时针**旋转，角速度 = 外圈轨道转速 `OrbitAngularSpeed = 0.12 rad/s`（屏幕坐标 +Y 向下，逆时针 = atan2 角递减）。
  - 视觉：两个持久的 `rotating_fbb/orb_beams.ao`（单束 root→900 单位 = 90 格 = 竞技场半径，scale 1.0）在中心、相隔 180°；每 0.1 s 通过 Positioned 0x2bc mask 0x08（rotation f32，reader 0x141e33c50 写 +0x29c）平滑更新旋转。旋转约定 rotation = 屏幕数学角 + π/2。Nucleus 阶段结束/清理时移除。
  - 伤害卡（84 级）：**频率 30 次/s**（每 1/30 s 一跳），每跳 13-19 物理 + 207-310 火/冰/电各一份；5% 元素穿透；85 级约 +7% 且 20% 穿透；无法点燃/感电/冻结（NeverAilments）；无法被格挡、法压和闪避（CannotBeBlockedDodgedOrSuppressed + CannotBeEvaded）。
  - 命中施加 **贤主的惩罚**（Maven's Punishment，Buff 1785）：最大元素抗性 −10、无法回复生命与能量护盾，10 s；`MavenNoRegenActive/Until` 每次命中刷新到 10 s，Buff 行与属性刷新最多每秒一次。判定为过中心直线的两段射线，半宽 3 格。

#### Brain Blast 实现修正（2026-12-20，依据实机截图 + 伤害卡 + AO 原文）

- 伤害卡：84 级 = 72371-108098 闪电 + 72371-108098 冰霜（不是旧实现的 3450-5176 物转三元素 ×3 段），5% 元素穿透（85 级约 +7% 且 20% 穿透），100% 感电 + 冻结（无点燃），无法被格挡、法压、闪避（`CannotBeBlockedDodgedOrSuppressed` + `CannotBeEvaded`）。只命中不在两个外侧平台上的人（`OnPlatform`）。
- 视觉：改用 `brain/center_explosion/arena_explosion.ao`（`animate`，1-based clip 1）在 4 s 引导开始（`MavenBrainFight.Act` 的 `BlastRunning` 分支，与 `CastBlip` clip 3 同时）创建并显式起播：t=0 天降光束 + sphere_web，t=0.17 s 起 `beam_down_shock` 冲击罩扩散到竞技场边缘，t≈3.96-4.48 s 撞击环，t=3.97 s ScreenShake；其 EffectDrivenEvent 为 circle time=4.0 length=85 width=85，与 `BlastSeconds` 和 `ResolveBrainBlast` 的结算时刻对齐。旧实现是在结算时（4 s 后）才在中心放 2.6 s 的 `wideexplosion.ao`（记忆游戏失败爆炸），且没有起播动画。

#### Ion Cannon 实现修正（2026-12-20，依据实机截图 + 伤害卡 + AO 原文）

- 资产改用 `brain/rectangle_beam2/rectbeam.ao`（此前错误地在光束远端放一个未旋转的 `rectangle_beam`）：其 SkinMesh 自 `aux_start_mid(0,-10)` 延伸到 `aux_end_mid(0,-2600)`，即单向 2600 单位 = 260 格，天然贯穿全场；`once` clip 的 `once_fire_01` 粒子、ScreenShake（amplitude 20）与 EffectDrivenEvent（rectangle width 37）都锁在 t=1.7 s。
- 时序：GE 11724 CastTime 6000 ms（clip 11 `ion_cannon_01`）→ 服务器在施法开始后 4.3 s 创建束对象并显式播放 `once`（1-based clip 1），束的 1.7 s 全长爆发恰好落在 6.0 s 施法结束瞬间，伤害同步结算；余波对象再存活 1.2 s。
- 形态：实机截图（四帧）显示数条平行粉色宽束从贤主之核（大脑本体）辐射横贯全场 → 远端巨大蓝色爆发 → 紫黑雷暴余波。服务器复现为**三条平行束**（中心束 scale 1.0，两侧垂直平移 ±2.5 格、scale 0.8，整体视觉半宽约 6 格、伤害判定半宽 5 格）；起点与方向在施放瞬间锁定为 Nucleus 当时的 `ionOrigin` 与指向目标的 `ionAngle`（不再跟随轨道）。`ionBeamFxAt = now + 4.3` 生成（clip t=1.7 s 爆发落在 6.0 s 施放结束，与 `ionHitAt` 同刻）。
- 伤害卡（84 级）：469-704 物理 + 7665-11497 火/冰/电各一份；85 级约 +7% 且 20% 元素穿透（84 级 5%）；100% 点燃/感电/冻结；无法被格挡/法压/闪避。旧实现只有 Cold+Lightning 42571-63857，已废弃。判定为束前方半平面 ±3 格带（约 6 格宽），三条平行束共用同一伤害结算。

#### 外圈轨道旋转、外侧平台开放与记忆游戏惩罚修正（2026-12-20 三轮，依据实机反馈 + AO/反编译）

- **外圈轨道为什么不转**：ruleset 112 的 sub-id 0 是 `u8 state + 4×f32 (angle, speed, acceleration, elapsedSeconds)`（`FUN_141731a60`），客户端每帧按 `angle + t*speed + 0.5*t²*acceleration` 写到 `globals.rings` 三个环的 Positioned rotation（`FUN_141731710` → `FUN_1411e35920` 写 `+0x29c`）。旧代码把**坐标**当浮点发（`RingState(0, centre.X, centre.Y, 0, 0)`、`EnterMavenBoss` 的 `(0, spawnX, spawnY, 0, 0)` → speed=224 rad/s），而 `maven_boss_start_rings`/sub-id 2 与 `stop_rings`/sub-id 1 只驱动环的加速/减速（state 2 在 5 s 后固定为 **+π/16 = 0.19635 rad/s**，`0x3e490fdb`），与平台开放无关，且方向是顺时针。
- **修复**：`MavenEncounter.RingState/RingSpin/RingAngle`；`MavenFight.TickRingSpin` 每 0.5 s 向所有在场玩家发 state 1 快照（angle 由 `Sync.RingSpinStart` 推算，重发不跳变，并持久化进 `Persisted`），速度 `RingAngularSpeed = -π/16`（客户端 rotation 增大为顺时针，故负值为**逆时针**）。`EnterMavenBoss` 初始包改为 `(0, 0, 0, 0, 0)`（静止）。`OrbitAngularSpeed` 由 0.12 提高到 **π/16**（约 32 s 一圈，与客户端 state 1 一致），Nucleus 轨道绕行与两段细光束同步改用该速率并统一为逆时针（`orbitAngle -= ...`）。
- **转阶段外侧轨道开放**：`MavenPlatform_01.ao` 的 Hull（`walk_tri`）在 r≈81..134 的环上只留**东西两个约 40° 的楔形开口**（角度 161°..200° 与 341°..21°，即 PlatformA(131,230)/PlatformB(327,228) 所在的两块外侧平台），`MavenPlatform_02.ao` 的 Hull 覆盖整圈。旧代码把 `maven_boss_start_rings` + sub-id 2 当成“开平台”，实际什么都没开；`emerged` 时 `Platforms(true,false)` 让 `_2` 阻塞整圈，于是转阶段玩家走不上外圈。现在 `MavenArena.SetOuterPlatforms(open)` 只切两个环的 `TriggerableBlockage`（不碰 forcefield StateMachine，避免平台 fadeout）：开 = `_1` 阻塞（只留两楔形）+ `_2` 开放；关 = `_1` 开放 + `_2` 阻塞。`MavenFight.Intermission` 进入 Brain Blast（无额外 lead-in）时打开，`ResolveBrainBlast` 结算后关闭，`OnBound` 在 BlastRunning 时对回归玩家重发打开状态。`OnPlatform` 改为与楔形一致的判定：r 84..122 且与平台方向夹角 ≤18°（中心取 PlatformA/B 中点）。
- **记忆游戏**：粉色扩散圈内持续伤害保持 18,846/s 三元素（6282/s 各一份，85 级 ×1.07，`DamageOverTime` 不走穿透）并附 Maven's Game 50% 减速；踩错惩罚由 `×1.5`（上限 4.0）提高到 `×2.5`（`MemoryWrongSpeedup`，上限 `MemoryMaxSpeed = 6.0`），踩对仍为 `×0.8`（下限 0.25）并回退 8% 进度——一次踩错需要 4 步以上踩对才能把速度压回 1 以下，红绿来回刷不再可行。

#### 贤主火球（Sun Projectile / 11750）撞击爆炸特效（2026-12-20 四轮）

- 现状：投射物本体 `cannon_01/fire_projectiles/f_projectile.ao` 只有 `projectile` 粒子动画（`f_projectile.sm` + `projectile_midline.pet`），它的 `impact` 动画只有一条 `SoundEvents`（`Canon/Fire/Impact`）没有任何粒子——client.db `projectile_clips` 里 `Metadata/Projectiles/MavenSuperFireProjectile` 的 `impact`（index 0，466 ms）播的就是这个只有声音的 clip，所以命中/落地时只有声音没有爆炸画面。
- 爆炸画面是同一 rig 的 `cannon_01/fire_projectiles/aoe_impact.ao`：`default_animation = "impact"`，`impact` 动画挂 `impact_midline.pet`（峰值粒子 + ScreenShake，粒子的 `particle_duration = 0.3`、`max_emitter_duration = 0.01`，是一次性爆点）。
- 修复：`AtlasBosses` 新增 `MavenSuperFireProjectile` / `MavenSuperFireImpactArt` 常量（`MavenSuperFireShot` 的 metadata 改用常量）；`ProjectileHostile.MonsterProjectileUse` 对 `projectile.Metadata == MavenSuperFireProjectile` 把 `ProjectilePresentation.EventEffect` 设为 `ProjectileEventKind.End → MavenSuperFireImpactArt`、`EffectAnimatedFlags = 8`（播放 AO 默认动画）、`EffectLifetime = 1.2 s`。投射物命中玩家（`Enemy`）、撞地形（`Terrain`）或飞到射程尽头（`Distance`）时都会由 End 事件在原地生成爆炸。伤害判定（直击的火伤）不变。

#### 贤主之核技能轮转恢复（2026-12-20 五轮）

Ion-only 测试模式（只放 Ion Cannon）结束，`MavenBrainFight.Act` 恢复完整轮转：Nucleus 阶段 = 召唤地图 Boss（`AddSummonedBoss`，每 12 s，最多 3 个，Rare 避免顶出额外血条）+ Ion Cannon（`NucleusBar >= 1`，15 s）+ Ball Lightning（11727，10 s）+ Decelerating Projectiles（11752，20 s）+ Volatile Orbs（3 个 / 18 s）+ Small Barrage filler（3.5 s）；Maven 阶段轨道上 = Ball Lightning（8.5 s）+ Decelerating（20 s）+ Ion Cannon（`MavenBar >= 1`，16 s）+ Volatile Orbs（18 s）+ Small Barrage filler（3.5 s）。两段细光束（11723）与 Brain Blast 通道不受影响。

#### 冰霜绕场球链路重做（2026-12-20 六轮，依据视频解析 + 数据表）

- 技能归属（read-in-build）：11729 `MavenBrainSmallProjectileBarrage` 的 StatSet 11679 隐含 `always_pierce`（4624）+ `projectile_uses_contact_position`（4655）+ `use_scaled_contact_offset`（7213），FloatStats `spell_minimum/maximum_base_cold_damage` 0.8/1.2、BaseEffectiveness 1.2，Animation 20 `SpellProjectile` → `epic_barrage_01`（4000 ms，contact 1100 ms）：它是**冰霜 + 不可阻挡（穿透）**的弹幕。视频的「16 发 / 约 35 s」为视频观测值（表里没有数量字段，`BossMoves` 旧值 6 为开发值）。11727 `MavenBrainProjectileBlast` 与 11752–11754 减速弹保持不变。
- 链路：`MavenBrainFight.StartFrostVolley` 每 35 s 施放（Nucleus 阶段开始即放第一波）；`SwingWith` 只起 `epic_barrage_01` 动作，`actionStarted` 回调里用 `LaunchMonsterProjectile(..., turn: true)` 以 0.15 s 间隔放 16 发，`Range = 140` 让弹体穿过玩家后继续飞到场地边缘 → 弹体在场地边缘撞地形结束，`ProjectileHostile.MonsterProjectileUse` 的 `OnEnd` 钩子（`a.Effect is BrainSmallBarrageCastEffect or BrainSmallBarrageEffect`）调 `MavenEncounter.QueueFrostOrbAt` → 下一个 `MavenFight.Ticks` 的 `TickOrbs` 在落点生成 `MavenBrainOrbitDaemon` 球（`OrbPhase.Orbiting`，r < `OrbEdgeMinRadius = 50` 的落点不算边缘、丢弃）。
- 球状态机（本节为 2026-12-20 六轮的历史记录；现行两轨/闪电追踪规则见下面“最终行为修正”与 §8.1.12、§8.1.13）：
  - 现行：`OrbPhase { Orbiting, Detonating }`，16 发冰霜弹幕落地生成球，外轨 r 84 顺时针 / 内轨 r 58 逆时针（π/16 rad/s）；接触引爆后原地停住、延迟爆炸；`Collapse Volatiles`（11761）由“新弹幕全部落地且场上有球”触发，唤醒所有未引爆球为紫电追踪球（5 s，36→14 cells/s，靠近 12 格 0.5 s 后爆炸或 5 s 到时原地自爆），不再回轨。
  - 历史（已作废）：`OrbPhase.Chasing`、`AwakenOrbs`、`OrbAngularSpeed = 0.10 rad/s` / `OrbOrbitRadius = 90`、`OrbDetonationDelay = 0.45 s`、加速追踪 10→40 cells/s 与闪电 2600–3900 均已被替换。
  - `MavenEncounter.ClearOrbs` 仍统一用于 Brain Blast、Nucleus Intermission、两处 OnCleanup，并无条件清 `PendingFrostOrbs`；安全上限 `OrbMaxCount = 48`。
- 调试：`MavenDebug`（需进程环境变量 `Game_MAVEN_DEBUG` 显式启用，默认不读文件）支持 `frost-volley`、`volatiles` 以及各技能请求；仓库内不存在早期的 `scripts/dev/maven_iterate.ps1`。`Trace` 下输出 `[MavenBrain]`/`[MavenOrb]` 日志。
- 未做/边界：球爆炸的 2600–3900 仍是开发值（视频只说「小额冰霜伤害」）；球体视觉沿用 `MavenBrainOrbitDaemon` 自身 ACT（见下）；视频提到的全局 1.7× 编年史倍率与 130% 暴伤系数未并入这些开发值。

#### 冰霜绕场球最终行为修正（2026-12-20 七轮，用户实机纠正）

- 球**不再追踪玩家**（移除 Chasing/AwakenOrbs/闪电爆炸）：`OrbPhase { Orbiting, Detonating }`；玩家进入 `OrbContactRadius = 6` 后球原地停住，`OrbDetonationDelay = 1.0 s` 后在锁定位置爆炸（冰霜 2600–3900 开发值 + 5%/20% 穿透 + 冰缓）。
- 双轨：16 发冰霜弹幕按 16 个均匀槽位向外射出（随机起始角 `FrostVolleyBaseAngle`，`LaunchMonsterProjectile` 指定瞄准点，不再朝玩家）；弹体落到场地边缘后 `SpawnFrostOrb` 按落点方向吸附到最近槽位：偶数槽 = **外轨 `OrbOuterTrackRadius = 84`，顺时针**；奇数槽 = **内轨 `OrbInnerTrackRadius = 58`，逆时针**；两轨角速度均为 `OrbTrackAngularSpeed = OrbitAngularSpeed`（π/16 rad/s，与场地环轨道同速）。
- 接触引爆半径：内轨 `OrbContactRadius = 6`，外轨 `OrbOuterContactRadius = 12`（外轨碰撞体积加倍，用户要求：球模型视觉体积大于 6 格，玩家贴近球心时 6 格判定不触发）；近身停 1 s（`OrbDetonationDelay`）后在锁定位置爆炸，爆炸半径 `OrbExplosionRadius = 7`。
- 落点必须精确：`SpawnFrostOrb` 用 `MonsterPlacement.Established` 直接按坐标生成，不走 `Layout.Near()`。`Near` 会把非东西楔形方向的外轨落点吸附到可行走地面边缘（约 r≈90）导致扎堆，看起来像另一条内轨。
- 球体外观：`MavenNucleus.OrbVariety = Metadata/Monsters/MavenBoss/MavenBrainOrbitDaemon`（Volatile Core，ACT `TheCollectorBrainOrbitDaemon.act` → `brain/projectiles/sml_projectile.ao` 的 `idle`：圆形蓝电球 + 电弧 + orb trail，与参考图一致）。曾试 `TheMavenMapChillOrb`（`buff_orbs.ao` 六边环水晶球）被用户否决，已换回。
- 生成的怪物实体默认播 AO 的 `default_animation`（`sml_projectile.ao` 是 `projectile`，即蓝色彗星火团）；`MavenFight` 在 `TickOrbs` 首次见到球时（`OrbState.IdleClipSent`）和 `OnBound` 对回归玩家补发 `0x1b2 AnimationUpdate(oid, 0, OrbIdleClip = 4, 1)` 强制播 `idle`（rig.amd 1-based 顺序：1 death、2 enraged_idle、3 enraged_spellcast、4 idle、5 impact、6 projectile、7 spellcast）。
- 半径按用户对照参考图实机迭代收小：外轨 131 → 110 → 100 → **84**，内轨 86 → 72 → **58**（内/外比保持约 0.7）。100/72 时实机截图中外轨球已落到外平台环带上、内轨仍偏外，因此两条轨道都收进可行走地面（战斗圆盘半径约 84–90）：外轨贴地面边缘，内轨在地面环带中部。

#### 竞技场环平台与旋转机制（2026-12-20 八轮，十轮修正）

- 藏身处（`hub`，瓦片集 `maven_arena`）的外平台会动，是因为它的 `maven_arena.tmd` 用**合并模型** `MavenPlatform.ao`，`idle_01` 是 96 s 循环（3 圈 × 32 s = π/16 rad/s），纯客户端动画。
- Boss 竞技场（`hub_alt`，瓦片集 `maven_arena_active`）的 `tmd` 里 3 个 `MavenPlatform_1/2/3` 记录带 `server_only`（`MavenPlatform_Base.ot`），客户端地形阶段不会实例化它们，必须由服务端 `MavenArena.Populate` 创建 3 个对象（`rings[0..2]`）；删掉它们场地和阻挡会一起消失（此前试过，已回退）。
- 旋转来自 ruleset 112 `MavenBossFightRules`：`0x02c9 row 112 sub-id 0` = `u8 state + 4×f32 (angle, speed, accel, elapsed)`，客户端每帧写 `globals.inner_ring/middle_ring/outer_ring` 三个平台对象的朝向（哈希已验证：`inner_ring/middle_ring/outer_ring` 的 Murmur2 UTF-16）。`MavenFight.TickRingSpin` 每 0.5 s 发 state 1 快照（角度由 `Sync.RingSpinStart/RingBaseAngle` 推算，逆时针 π/16）。发速度 0 时平台环静止（实机对照验证）。
- 绕场球轨道半径：`OrbOuterTrackRadius = 84`（外轨，可行走地面外缘），`OrbInnerTrackRadius = 58`（内轨，地面环带中部），外轨顺时针、内轨逆时针、π/16 rad/s。

#### 转阶段流程与整块泛金（2026-12-20 九/十轮，实机确认）

- **不再加缓冲**：`BlastLeadSeconds = 0`。Maven 血条打空当帧开始 4 s Brain Blast 通道，`BlastAt = now + 4.0`；`MavenBrainFight.Act` 立即播 clip 3 并在中心（`Stage` = 竞技场中心）生成 `arena_explosion.ao`（clip 1，4 s 内从中心扩散到边缘，3.96–4.48 s 撞击）；`ResolveBrainBlast` 在 `BlastAt` 结算。
- **核传送到中心并作为爆炸中心**：`BlastRunning` 第一帧 `MavenBrainFight.Ticks` 把 Nucleus `Teleport` 到中心；`Act` 开通道前若核不在中心（>2 格）会再 Teleport 一次，保证爆炸/罩子中心就是核。
- **外平台停止转动**：转阶段开始 `HaltRings` 把当前角度吸附到最近的 180° 倍数并锁存到 `Sync.RingBaseAngle`、置 `RingFrozen`，发 state 1 速度 0（`RingHold`）让客户端停住。6 件环中心对称，180° 吸附视觉无跳变，同时让带墙的两个安全平台仍停在东西固定楔形，和服务端 `OnPlatform`、阻挡 hull 对齐。`ResolveBrainBlast` 关闭平台后 `StartRings` 从锁定角度继续转。
- **外平台开放/关闭**：转阶段 `SetOuterPlatforms(true)`（`_1` 阻塞留楔形 + `_2` 开放），结算 `SetOuterPlatforms(false)`。`OnBound` 对回归玩家重发当前环状态（冻结/旋转）与开启状态。
- **整块泛金（金色闪烁）**：不是额外特效，而是平台对象自身 forcefield StateMachine 的效果包切换：`MavenArena.SetForcefieldVisual(corrupt)` 给 3 个环发 `StateMachineUpdate(3, corrupt?1:0)`。`.ot` 客户端脚本在 `1→0` 时移除 `corrupt.epk` 并加 `uncorrupt.epk`（`brain_corrupted.fxgraph` 的暖金自发光），整块平台泛金；`FlashSafePlatforms` 先补发 `true` 再 0.6 s 后发 `false` 确保触发。核阶段结束、Maven 回归轨道时恢复 `true`（corrupt），下一次转阶段再触发泛金。
- 记忆游戏的 `reveal_platform.ao`（`flash_start` 等）与贤主的 `sun/sun.ao`（天上巨大的金色太阳）都不是这个效果，已弃用；`sun.ao` 作为 `PermanentServerEffect` 时是悬在平台上空的大太阳。
- **核阶段开局缓冲**：`ResolveBrainBlast` 记 `Sync.NucleusAttackAt = now + 2.5`，`MavenBrainFight.Act` 在核阶段开头等它到期并重置技能计时（召唤 +1 s、霜弹幕 +1.5 s、球 +2 s、减速 +3 s、Ion +5 s）。此前核阶段开局技能计时是旧值，玩家刚在平台上躲完爆炸就会被 Ion Cannon（`AlwaysAilments` 必冻结）或霜弹幕打中冻住。

### 8.1.7 客户端禁忌（read-in-build + 实机确认）

- 不发 ActionType **1100**（`MavenMemoryGame`）：客户端会在 `0x141bc1b21` 解引用空的 `ArenaMiddle` 实体。
- `memory_game/dmg_circle/dmg_circle.ao` 这类 authored 特效自带很大的尺度，必须用短命 + 小 scale，否则糊住全场。

### 8.1.8 反编译函数体补证（read-in-disassembler，3.29.3c）

本节补充 `decomp.db` 的函数体观察，构件 SHA-256 与 §1 相同（`cc8aa38345be2a837575215d2ce142ebecf7b007345843265b335ebb8ac5964c`；image base `0x140000000`）。反编译产物位于 `F:/LocalExile-RE-Database/Tools/re/out/full/game/decomp/`。这些函数能核实客户端内部对象/序列算法的一部分，但不能单独证明 boss AI 的完整调用顺序、玩家输入判定、伤害时点或公开招式语义。

- **Brain Charge Beam（ActionType 1098 / HASH16 6037）**：`134/FUN_141343080.c`（`0x141343080`）转入 `FUN_141343500`；后者（`0x141343500`）查找 `outer_ring`，在该路径构造并注册两个 `Metadata/Effects/SleepableBeamEffect` 对象，并向它们设置两端坐标。该函数体支持“beam skill 路径创建两个 beam effect 对象”，与 §8.1.6 的 11723 实机画面相符；它不证明两个对象的旋转速度、生命周期、伤害调度或作用宽度。
- **虚表中的 beam 回调（read-in-disassembler）**：`Game.exe`（§1 的 SHA-256）在 vtable `0x1432cf928` 的 slot 31 原始 qword bytes 为 `80 30 34 41 01 00 00 00`（VA `0x141343080`），slot 35 为 `a0 30 34 41 01 00 00 00`（VA `0x1413430a0`）；本地 `Game.patched.exe` 的相同两个 slot 字节一致。`FUN_141343080` 调 base initializer 后以参数 1 调 effect builder；`FUN_1413430a0` 调 base update、处理效果几何并在停止分支以参数 0 调同一 builder。**确认**这两个函数是 Brain Charge Beam vtable 的虚函数入口，并确认 builder 有 start/stop 两种调用参数；slot 的业务语义、普通 0x1ab action 的具体 dispatch 顺序、action 持续时长及需否重新发包仍未建立，不能据 slot index 猜作“开始/逐帧回调”。
- **Memory Game（ActionType 1100 / HASH16 61822）**：`1bc/FUN_141bc1820.c`（`0x141bc1820`）读取对象 stat `0x869` 作为内部序列长度，首项在 0..2 中抽取；之后在 0..1 中抽取，若等于前一项则递增，因而相邻步骤不重复。服务端序列生成已按此取值规则复现。`1bc/FUN_141bc0e10.c`（`0x141bc0e10`）按约 1 秒步进并回调当前序列项；序列耗尽后发送 event tag `0x36`。这只是客户端的序列生成/播放与耗尽路径，不等同于“玩家走格子”的正确/错误判定：本轮抽查的 MemoryGame 函数簇没有显示玩家输入与序列比较，完整 solved / wrong-step 规则仍 **not-established** 于这些反编译函数体。
- **MavenRotatingBeams（ActionType 1099 / HASH16 54131）**：构造函数 `1bc/FUN_141bc1c70.c`（`0x141bc1c70`，resource-layer 锚点在 `0x141bc1c80`）写入 HASH16 对应 ActionType 并初始化其数组/计时字段；更新函数 `1bc/FUN_141bc1f60.c`（`0x141bc1f60`）按帧累积时间并据数组元素生成坐标、调用 beam 变换例程。此证据支持该 Enraged-kit action 有时间驱动的旋转 beam 几何；**不能**把它与 Nucleus 最终阶段五束 `rotating_fbb` 视觉视作同一技能，也不能据此推出玩家伤害判定。

**资源关系更正：** `resource.json` 中 MavenBrainChargeBeam 的 `implemented-by` 锚点 `0x14127a43d` 落在构造函数 `0x14127a360` 的 HASH16 6037 设置处；先前 `to_va` 指向 `0x141342ff0`，而该体（`134/FUN_141342ff0.c`）调用 beam-object cleanup，是析构路径。现将 `to_va` 更正为 `0x14127a360`。另一个已登记的 `to_va=0x141242e50` 保留：本次没有重查其共享实现的完整角色。`resource_layer.py --check` 当前在更早的 `action.AbberathEmerge` 项就检测到生成漂移；为避免全量重建覆盖大量既有实现链接，此处不声称该修正已进入可提交的生成源，而只在本地被 Git 忽略的 `resource.json` 快照中生效。动作类 helper 到底在哪个运行时 virtual dispatch 时点被调用，以及服务端每次普通 cast 是否必经该路径，仍未确立；§8.1.6 的实机结果是独立的 runtime 证据，不反向证明具体虚调用链。

### 8.1.10 本轮实现差异与边界（2026-12-19）

- 服务端 Nucleus 的 decelerating projectile 现在在模拟飞行的 End 事件（命中玩家、地形、射程或飞行寿命）按**实际终点格**创建 Gravity Well，不再在施法时随机安排 3 个池子。这符合 Wiki“减速投射物命中后留下冷伤池”的机制描述；池半径、DoT 数值和单池寿命仍是服务端开发值。实机效果尚未复测。
- 普通 Maven phase 转入最终 Maven phase 时保留仍有效的 Wells；Uber encounter 在 boss bar 间也保留 Wells。普通 Maven 在后续 Nucleus bar 返回时仍清掉 Wells。
- Uber-specific 调整目前按 Wiki 采取显式开发逻辑：Cascade 从 5 发覆盖到 7 发、Sun projectile 从 1 发到 5 发、Tri-Beam 命中施加 10 秒 Maven’s Punishment、Memory Game 充能基准时间减半（具体“减半”是开发值，Wiki 仅说 Uber 更快）。没有 Uber 实机验证；normal/Wiki 条目及更详细边界见 §7。
- 构造函数 vtable 的 slot 31/35 在 3.29.3c `Game.exe` 与 patched client 中原始指针一致，分别指向 `0x141343080`/`0x1413430a0`；slot 35 的函数体有按帧时间更新 Beam 相关几何的逻辑，但业务语义及是否需服务端周期重发仍 not-established。因此本轮没有用此证据改写 Nucleus 的服务器矩形光束表现。

### 8.1.9 Bilibili 实战录像（仅作定性视觉佐证）

视频 BV1S94y1Q7N7《85级超级贤主打法教学 - S19赛季区》（bilibili） 的 AI 字幕与故事板帧提供旧版本的战术/画面参考：02:00 字幕提醒位移时仍可能被 1–2 个球命中；04:00 讲散弹时移动躲避，故事板见场内分散球体；06:00 讲橙色散弹火球不宜贴近；08:00 讲记忆地板顺序与扩张圈；09:00/10:00 讲并展示横穿场地的激光。视频没有可靠当前版本 build 身份，故事板是稀疏 480×270 抽帧，不能凭它把某条画面直接绑定到 GrantedEffects id、确定动作时钟或伤害值。该录像只支持定性走位/画面存在，不覆盖本文件的 3.29.3c 表、反编译与实机记录。

## 8.2 飞天拉丝：释放链核查（2026-12-19）

本节只讨论本体语音 **“Stand still!”** 的飞天拉丝（Tri-Beam Claws），不是 “Mine!” 的 Collapse Volatiles，也不是 Nucleus 两束/最终五束光。表与反编译以 §1 的 **3.29.3c / SHA-256 `cc8aa38345be2a837575215d2ce142ebecf7b007345843265b335ebb8ac5964c`** 为准。以下把直接读到的事实与尚未恢复的调度分开；旧版录像不能覆盖当前表的伤害类型。

### 8.2.1 本体动作与六个同刻标记（read-in-build）

`GrantedEffects[11739] MavenEASLaserBarrage` → `ActiveSkills[1130] empty_action_spell` → `ActionTypes[732] EmptyActionSpell`（HASH16 **18594 / 0x48a2**）；`Animation[33] SpellAreaOfEffectCold` → `TheCollector.act` 的 `carpet_bomb_01`。此 ACT 行没有 `then` 或 `effect` 子句。GrantedEffects.CastTime 为 **5000 ms**，原始 `Art/Models/MONSTERS/TheCollector/rig.amd` 的片段却是 **once / 5500 ms**：不能把两个数混成同一个时钟。

`Metadata/Monsters/TheCollector/TheCollector.ao` 的 AnimationController 为该片段给出完整 StandardEvents：

|    原始动画时间（秒） | 事件                               | 资源内原样 position / data  |
| -----------: | -------------------------------- | ---------------------- |
| 0.0329031013 | `start_face`（StartFaceEventType） | `data = "0 0"`         |
| 1.4145499468 | `end_face`（EndFaceEventType）     | 无额外数据                  |
|          1.5 | `md1`                            | `(-251.3690033, 0, 0)` |
|          1.5 | `md2`                            | `(-191.25, 0, 0)`      |
|          1.5 | `md3`                            | `(-115.3919983, 0, 0)` |
|          1.5 | `md4`                            | `(121.8939972, 0, 0)`  |
|          1.5 | `md5`                            | `(189.2350006, 0, 0)`  |
|          1.5 | `md6`                            | `(250.9360046, 0, 0)`  |

该列表在六个 md 事件后结束，没有额外 contact、循环、收束或结束事件。md payload 只有事件类型、时间、名字与 position；**资源没有声明其 local/world 坐标空间、格子换算或转向公式**。可以确认它们是一轴两侧各三个、同刻发出的事件标记，不能直接把数值当世界格，也不能由事件名字独立证明运行时朝向跟随的全部语义。

AO 的飞升声音 `FlyUpOnAct` 在 0.325972 秒，飞升地面 poof 在 0.441472 秒；其手/球 trail 最晚约 1.61928 秒。六组 `L_orb_sml_1_pt..3_pt` / `R_orb_sml_1_pt..3_pt` 绑定相应 `*_orb_small_*_jntBnd` 骨骼并用于该动作的 orb trail，但**尚未证明就是六束光的起点绑定**。

复核源：已提取 AO 的 UTF-8 对照 `Tools/re/out/maven_ggpk/md-timeline-scratch/metadata_monsters_thecollector_thecollector.ao.utf8.txt:121-195,549-554,628-636,1248-1281,1779-1851`；同目录 ACT `:21` 与 `TheCollector_rig.amd.utf8.txt:24-29`。这些是 RE 项目下的提取产物，不提交游戏资源。


### 8.2.2 六个移动助手与落点的真实表关系（read-in-build）

GE **11742..11747** `MavenLaserBarrageMoveDaemon1..6` 的 `SkillID` 是 **80..85**；它们都是 ActiveSkills 1174 `move_daemon` / ActionTypes 758 `MoveDaemon`（HASH16 **35726 / 0x8b8e**），CastTime 1000 ms。六套 stat set / per-level stat 都没有轨迹参数，轨迹候选数据实际在 **MoveDaemon 表按首列 `__col0` 匹配**，不能误拿其物理 row index 当选择子。

| MoveDaemon 物理行（从 0 起） | `__col0` 选择子 | helper GE | `MonsterVarietiesKeys`（真 FK） | `__col4` | `__col5` | `__col8` |
| --------------------: | -----------: | --------: | ---------------------------: | -------: | -------: | -------: |
|                    78 |           80 |     11742 |                         9030 |       30 |      180 |      -50 |
|                    79 |           81 |     11743 |                         9031 |       20 |      180 |      -50 |
|                    80 |           82 |     11744 |                         9032 |       10 |      180 |      -50 |
|                    81 |           83 |     11745 |                         9033 |      -10 |        0 |       50 |
|                    82 |           84 |     11746 |                         9034 |      -20 |        0 |       50 |
|                    83 |           85 |     11747 |                         9035 |      -30 |        0 |       50 |

六行共同 `__col1=1, __col2=40, __col3=100, __col24=1, __col27=4, __col28=true`。**这些无名列的速度、角度、持续时间等业务语义未建立；特别不能把 `__col27=4` 直接叫作 4 秒。** 表能证明左右三组镜像配置与各自目标 FK，不能独立给出扫线曲线。`GE.SkillID → skill_behaviour_variation` 是现有技能记录构造桥（`SkillCatalog.BehaviourVariation`、`Game.WithBehaviourVariation`；更一般的同构建说明见 `game/sirus-client.md:272-280`）。

六个 variety 的 kit 均有 GE **1872 `MavenLaserBeamImpacts`**；它们的 target1..6 OT 仅继承 `InvisibleFireMoveDaemonMavenTargetBase`。base OT 的 `on_construction_complete` 在 `<lock>` 附加 `eyelaser_aoe.ao`，`on_death` 拆掉它；它有 `DiesAfterTime` 与 `Positioned.serialise_position=true`，父 Monster 有通用 Pathfinding，但未声明专用扫线轨迹。**落点本身是实体，不是每个伤害 tick 随机重建一份柱形 AO。**

### 8.2.3 原生类能证明与不能证明的调度（read-in-disassembler）

- `MoveDaemon` 真 factory **0x1412d6a80** 在 **0x1412d6b48** 的原始字节 `BA 8E 8B 00 00`（`mov edx,0x8b8e`）匹配 ActionType，设置 vtable **0x14356dc78**。它通过 stat **6433 / 0x1921 `skill_behaviour_variation`** 查 `Data/MoveDaemon.dat` 的首列 key，行指针保存在 action `+0x318`。其 slots 31/35 是共同的 `0x1419e9840` / `0x141940700`，不能把这看作已恢复专属曲线算法。slot153 **0x141cbc0a0** 只在行 `+0x4c`（`__col16`，本六行 false）允许且有 target 时抄目标位置并更新 Positioned；本次没在这些已读函数中恢复 `__col2/3/4/5/8/27` 的运动消费者。
- `EmptyActionSpell` 真 factory **0x1419bf0b0** 在 **0x1419bf18d** 的字节 `BA A2 48 00 00`（`mov edx,0x48a2`）匹配本体 ActionType，vtable **0x1434bbfc8**。**0x1419c6f60 是析构路径，不是 factory。** 这个类并非“完全没有客户端功能”：初始化 **0x1419cf8b0** 从技能保存的 GE 引用取 GE.Id 为前缀，slot31/153/140 分别构造 `<GE.Id>_start`、`<GE.Id>_<event>`、`<GE.Id>_end`，再由 **0x1419cfcf0** 查 owner StateMachine 的配置名，存在时经 **0x141e419a0** 置为 1；不存在则返回。
- 因而本体的这条专有链查的是 `MavenEASLaserBarrage_start/md1..md6/end`。本轮已读 `TheCollector.ot → TheCollectorBase.ot` 的 StateMachine 只有 `zoom/pre_emerge_fx/recreating/robe`，未见这些 md 状态；**已查的命名 StateMachine 路径不是六目标/光束的调度实现点**。这不等于审完所有 generic Animation/Actor 事件旁路，不能扩大成“客户端绝不自动处理六个 md”的结论。

函数体复核：RE 项目 `Tools/re/out/full/game/decomp/12d/FUN_1412d6a80.c`、`1cb/FUN_141cbc0a0.c`、`19b/FUN_1419bf0b0.c`、`19c/FUN_1419cf8b0.c` / `FUN_1419cfbd0.c` / `FUN_1419cfcf0.c`。本轮只读这些动作/表选择及状态回调路径，没有改原生代码或扩大函数命名。

### 8.2.4 光束与伤害链，不混为 Circle Slam（read-in-build）

`MiscBeams[422] MavenSweepBeam → MiscAnimated[5247] MavenMassLaser → carpet_bomb_01/eyelaser.ao` 是直接 FK 链。eyelaser AO 的 rig 为 `beam_rig.amd`，bone group 为 `beamline false root aux_line` 和 `end false aux_line`；start/loop 粒子分挂 beamline/end，scorch trail 挂 end。这是要配置端点的光束资源，**不是可在随机射线中点放置就能还原的整条激光**。但该链没有给出 Maven 六个具体源骨骼到六 target 的映射。

GE1872 → StatSet1884 → per-level rows16131/16132 在本机表中是 **Fire 2270–3405（Req84 / effect level1）**、**Fire 4827–7241（Req85 / level2）**，不是三元素 Slam；SpellCritChance 为 0，无强制三异常、无 `cannot_be_blocked_or_dodged_or_suppressed`、无本技能穿透 stat。两个 level 的 behaviour variation 分别是 **590 / 948**；GeometryAttack 物理行585/925 按 Id 匹配。Id948 指 `BuffDefinition[1786] maven_cutter_beam_debuff`、值 `[-10,1,1]`，而不是 rotating-beam 的相邻行1785。level2 duration 是10000 ms。

这条辅助落点的静态载荷与下述旧录像“闪电”数据冲突；目前没有证明二者的伤害源可直接互换。当前 `TriBeamVolley` 用 11725 Circle Slam 的三元素包、必三异常/不可格挡法压 flags、0.3秒 tick 和随机120°径向几何，都不是从这条释放链推出来的，不能继续当作已对齐实现。

### 8.2.5 用户指定视频：连续画面与历史伤害实测

BV1R142147ts（bilibili），作者 **Lvanb**，API `pubdate=1721838093`（2024-07-25 00:21:33 +08:00），590秒。作者把该招称“6、飞天拉丝（语音：别动）”，口述左右各三束、每0.1秒一次**闪电法术命中**、可格挡可法压。伤害卡报普通 **1319–3957 / 5%元素穿透**，85级 **2799–8398 / 20%元素穿透**，Uber另有最大元素抗性-10与10秒不能恢复。这是外部作者历史实测，不能称为本机3.29.3c表值，更不能把全片统一倍率直接套进所有技能。

故事板 `want_sec/got_sec` 是稀疏近似标签，不能作为连续时间实证。后续通过同视频公开播放流截取真实短片段：`logs/maven-tribeam-reference/hd-001..080.jpg` 以 **video t=180.0+(帧号-1)×0.1秒** 提取；例如 `hd-033.jpg` 是 **183.2秒**。`reference-180-185-6-sheet.jpg` 是360p流的0.4秒间隔连帧。hd024（182.3秒）未见六条长束、hd025（182.4秒）已见；所查帧到hd051（185.0秒）仍有清楚长束，hd052后开始变成短尾/残效。这只是视觉窗口，不是对象生命周期或伤害起止时刻。

连续帧中的六个“特效团＋相连长线”分成两组三个，**组内长线近似平行且保持排序**，两组相对位置会改变、间隔缩小并通过玩家附近，而不是一副只随镜头共同平移的固定图案；它们**不是绕本体等分360°的六辐射星形**。画面没有显示六条长线共同汇聚到玩家，不能据此称它们持续瞄准玩家。由于相机跟随玩家、场面有冰池遮挡，尚未从屏幕坐标拟合出可靠世界坐标路径，也不以这些0.1秒抽帧独立证明作者的命中频率、完全不追踪玩家或线段世界交点。

### 8.2.6 尚未建立及下一步

1. `md1..6` 到实际 helper 使用的服务端调用/其它客户端旁路，以及六个源骨骼的准确绑定。
2. MoveDaemon 无名列的轨迹公式、坐标空间、目标锁定/动态更新规则；当前只确认了选择子与目标 FK，不能把镜像数值自行命名成角度/秒数。
3. 自然5500ms clip、当前5000ms技能记录与md事件的运行时换算；原始1.5秒不是未经换算的服务端伤害起点。
4. 当前辅助落点Fire表数据与2024视频Lightning实测的来源差异，以及实际命中范围是落点几何、整束线段还是二者分开；未确认前不替换为另一个猜测载荷。

本次只补释放逻辑证据；没有把未知轨迹写成新的随机模型，也没有宣称已在本地客户端修复或验证该招。

### 8.2.7 服务端修复记录（2026-12-19，`MavenTriBeam.cs`）

- 伤害改为 GE **1872 `MavenLaserBeamImpacts`** 的表数据：`GrantedEffectStatSetsPerLevel` 16131（Req 84 / level 1）Fire **2270–3405**，16132（Req 85 / level 2）Fire **4827–7241**，由 `SkillCatalog.HitDamage(1872, rank)` 读取；不再使用旧录像的 Lightning 1319–3957 / 2799–8398。无强制异常、无 `cannot_be_blocked_or_dodged_or_suppressed`、SpellCritChance 0。
- 命中范围读取 level 对应 `skill_behaviour_variation`（590 / 948）指向的 `GeometryAttack` 行：`__col4=1` 圆形，`__col6=14` 格；六个落点实体各自持有 14 格圈，不再使用 3 格开发值。
- level 2 的 `GeometryAttack` Id 948 携带 `BuffDefinition 1786 maven_cutter_beam_debuff`，`AdditionalStatsValues` 的 `base_skill_effect_duration = 10000 ms`；Uber/85 级命中施加 10 秒 Maven's Punishment，玩家属性按 Buff 定义 1786 的 `[949,1936,7958]`（全元素最大抗 −10、不能回复生命、无能量护盾回复）处理。
- 时钟拆分：GE 11739 CastTime **5000 ms** 作为技能记录，`carpet_bomb_01` 自然 **5500 ms** 作为动作占用与动画速度 1；`md1..md6` 在动作开始后 1.5 秒发出，扫线仍采用 4.5 秒结束的显式开发窗口（资源没有 end 事件）。
- 仍为显式开发近似、非解码结论：`MoveDaemon` 行 78–83 的 `__col2/3/4/5/8/24/27/28` 轨迹公式与源骨骼绑定尚未恢复，六落点使用两组三束的线性交叉近似；`TriBeamObject` 仍引用 AO orb 骨骼名。该招尚未实机复测。

## 9. Sources

### PoE Wiki

- [The Maven](https://www.poewiki.net/wiki/The_Maven) — The Maven phases、Nucleus phases、Final phase、Uber boss variant。
- [The Maven’s Crucible](https://www.poewiki.net/wiki/The_Maven%27s_Crucible) — 邀请竞技场。
- [Maven’s Invitation](https://www.poewiki.net/wiki/Maven%27s_Invitation) — 见证与 Kirac 邀请流程。
- [The Maven’s Beacon](https://www.poewiki.net/wiki/The_Maven%27s_Beacon) — Beacon 解锁。
- [The Maven’s Writ](https://www.poewiki.net/wiki/The_Maven%27s_Writ) — Writ 合成与入口。

### 本机客户端数据与逆向文档

- `data/tables/WorldAreas.json` rows 1796–1797。
- `data/tables/MavenFights.json` rows 0–10。
- `data/tables/MonsterVarieties.json` rows 9018–9040。
- `data/tables/GrantedEffects.json` rows 6810–6811、11723–11763。
- `data/tables/GrantedEffectStatSets.json` rows 11673–11713。
- `data/tables/ActiveSkills.json` rows 474、1113、1130、1174、1242、1246、1247、1357、1433、1448、1695–1697。
- `data/tables/ActionTypes.json` rows 1098–1100。
- `data/tables/Animation.json` rows 13、20、24–25、33–35、51。
- `data/tables/Projectiles.json` rows 1060–1065、1070–1072。
- GGPK resource texts: `metadata/monsters/thecollector/thecollector.act`、`metadata/monsters/mavenboss/mavenbrainboss.act`、`metadata/monsters/thecollector/thecollector.ot`、`metadata/monsters/mavenboss/mavenbrainboss.ot`、`metadata/monsters/shapercthulhuboss/thecollectorbrain.ao`。
- `Agents/docs/protocol/21-hideouts.md` §4 and `Agents/docs/re/resource.json` for already-indexed ruleset and action implementation evidence.
- Build fingerprint: `src/GameServer.Core/Protocol/ClientBuilds.cs` row for 3.29.3c build 327984; local `data/extract-report.json` and `data/extract-stamps.json` for table export provenance.

### 二手攻略

- Maxroll's The Maven Boss Guide — seven-segment phase breakdown, Nucleus health thresholds and supplementary skill explanations. Current Wiki takes priority where the two disagree.

## 8.1.11 重力井减速不叠加与减速投射物追踪（2026-12-21 晚间）

- 轮转间隔：`nextDecel` 由开发值 11 s 改为 **20 s**（用户查看参考视频记录到的两次施放间隔约 20 s；客户端表 `Cooldown = 0`，原版节奏在服务端 AI，视频是目前的唯一观测依据）；首次进入核阶段仍为恢复攻击后 3 s。

- **重力井 50% Action Speed slow 不再与冰缓叠加**：`AtlasBosses.PlayerStats` 里先读取 `player.ElementalAilments.Magnitude(Chill, now)`，只补 `max(0, 50 - chill)` 的 `ActionSpeedMinusPct`，合计取 `max(50%, chill)`；此前重力井 50 + 冰缓（最高 30）在同一个 action speed 桶相加，玩家只剩约 20% 动作速度。
- **Decelerating Projectiles（11752/11753/11754）行为**：`ProjectileHostile` 在 `nativeEffect is BrainDecelProjEffect or 11753 or 11754` 时调用 `MavenDeceleratingProjectile.Shape`：`Legs` 首段以发射速度直线飞到瞄准点（玩家施放时刻所在格）；到达后 `FormChange`（`Distance = 落点距离`）触发 `Redirect` → `UpdateForm` 发 `0x1b2 AnimationUpdate(visual, 0, 3, 1)` 把大球换成小球 `proj_ground`（ParticleEffects 1-based 顺序：1 `chargeup`、2 `proj` 大球、3 `proj_ground` 小球、4 `proj_transition`）；同时 `ProjectilePresentation.EventEffect` 在首次 `Redirect`（即落点变小瞬间）用 `EventEffectStartClip = 4` 在落点生成同 AO 的 `proj_transition` 过渡爆闪（含 0.62 s 的 `proj_transition_ping`，对象存活 1.6 s）。随后 `Flight.NextTurn` 每 3 格一段朝玩家当前位置重新瞄准，速度从 38 cells/s 按 5 cells/s² 衰减到 16 cells/s 下限（首版 20/4/5 被用户反馈“太慢”后调高），最长追踪 8 s；接触玩家即结束飞行（命中 + `OnEnd` 在接触格 `QueueGravityWell` 留下重力井），若超时/被挡则原地结束同样落井。

## 8.1.12 Collapse Volatiles「我的!」：闪电追踪球（2026-12-21 深夜）

- 技能：贤主本体（TheMaven）的 `MavenCollapseVolatiles`（GE 11761，调试入口 `collapse`），施法 clip 6 = `detonate_01`，文本 `Mine!`（"我的!"）。
- 触发（用户实机/视频确认）：贤主之核每一波 16 发冰霜弹幕（`StartFrostVolley`）射出后，等**全部弹幕落地成球**（`FrostVolleyShotsInFlight` 由 `QueueFrostOrbAt` 每落一发减 1，`FrostVolleyAwakenPending`）且 `PendingFrostOrbs` 清空；若场上 `s.Orbs.Count > 0`（含这一波新生成的球）则设 `AwakenRequested`，由 `MavenFight` 让本体播 clip 6 + `Announce("Mine!")` 并唤醒所有**非 Detonating** 状态的球（已进入 1 s 引爆倒计时的球不管）；场上无球则不喊不施法。核阶段在 `MavenFight.Intermission` 处理，本体轨道阶段在 `MavenFight.Act` 处理。
- 外观/状态：被唤醒的球 `OrbState.Lightning = true`、记 `ChaseStarted`；`TickOrbs` 检测到需要时发 `0x1b2 AnimationUpdate(oid, 0, OrbEnragedClip = 2, 1)` 切 `sml_projectile.ao` 的 `enraged_idle`（1-based：1 death、2 enraged_idle、3 enraged_spellcast、4 idle…），球变成紫色闪电球；每次 `SlideOrb` 移动后都会重发 `0x1b2 enraged_idle`，因为 `MoveTo` 的 Run 动画会被客户端映射回 `@Idle`（蓝色），不重发球会在移动时变回蓝色。持久化字段 `Lightning/ChaseStarted` 随 `PersistedOrb` 存档。
- 追踪：`LightningOrbChaseSeconds = 5 s` 时限；速度线性由 `LightningOrbChaseStartSpeed = 36 cells/s` 降到 `LightningOrbChaseEndSpeed = 14 cells/s`（玩家步行速度 37 cells/s，可绕圈溜；首版 30→10 被用户要求再快一点）；每 0.25 s 一步朝最近玩家直线滑动（`SlideToRoundedCell`，不受地形阻挡）；**5 s 时限到后不回轨道**，`Phase = Detonating`、`DetonateAt = now`、`BlastAt = 当前位置`，原地自爆并结算同款闪电伤害。
- 引爆：靠近玩家触发距离对闪电球统一为 `LightningOrbContactRadius = 12`（外轨冰霜球 12、内轨 6 不变），延迟：闪电球 `LightningOrbDetonationDelay = 0.5 s`（用户反馈 1 s 太久；普通冰霜球仍为 `OrbDetonationDelay = 1 s`），玩家走开可躲；爆炸半径沿用 `OrbExplosionRadius = 7`（与冰霜球相同）。伤害：84 级闪电 **7908–11863**、5% 元素穿透；85 级约 +7% **8462–12693**、20% 穿透；`NeverAilments`（不感电）。爆炸特效用 `brain/projectiles/enraged_volatile_explode.ao`（冰霜球仍用 `volatile_explode.ao`）。

## 8.1.13 贤主后段机制与最终阶段（2026-12-21 第二轮，本地实机迭代）

- **五连大闪电球（11728 `MavenBrainLargeProjectileBarrage`）**：仅贤主本体出战阶段（核破韧阶段 `nextLargeBarrage = +∞`），冷却 20 s，首次进入本体阶段 +4 s。`BossMoves.Barrages` = `(5, .60)`（5 发、间隔 0.6 s，每发 `orderedAim null` 重新瞄准玩家当前位置）；`AtlasBosses.BrainLargeShot` 速度 375（300→750→375，即 750 的一半）。命中：`ProjectileHostile.BuildMonsterProjectile` 对 11728/11731 设 `DirectDamage = true`、`StopOnEnemy = true`、`EndArea = new("maven-large-lightning-impact", 10.5) { ReplacesDirectContact = true }`、`EndAreaReasons = { Enemy, Terrain, Distance, Lifetime }`，End 事件特效 `brain/projectile2/big_projectile_impact.ao`（`EffectAnimatedFlags = 8`，寿命 1.4 s）。伤害 84 级 3954–11863、5% 穿透；85 级 ×1.07 4231–12693、20% 穿透；`ShockOnlyAilments`（必感电、不点燃/冰缓/冻结，`CannotBeEvaded` 不设，走正常命中判定）。施法 clip 1 `epic_barrage_01`（`BrainSwingClip`，调试入口 `large-barrage` 同路径）。
- **最终阶段五边形（派大星）旋转激光**：`FinalBeamSpeed = OrbitAngularSpeed`（π/16 rad/s），`FinalBeamAngle(t, i) = -t·FinalBeamSpeed + i·72°`（逆时针，屏幕坐标）。每束一个沿激光匀速往返的缺口：`FinalGapMinRadius = 14`、`FinalGapMaxRadius = 76`、`FinalGapSpeed = 8 cells/s`，`FinalGapCentre(t, i)` 在 [min,max] 线性往返，5 束初始相位 `i·period/5` 固定错开。视觉：每束拆成两段 `rotating_fbb/orb_beams.ao`（内段 中心→缺口近端，外段 缺口远端→场地边缘），`MakeFinalBeams` 创建时发 `0x1b2 clip 1`（loop，含两端蓝色大光球）；每 tick 用 `EffectRotation`（0x2bc mask 0x08）+ `EffectShape`（mask 0x20，y-stretch = 段长/82.85 格）+ 外段 `InstanceProtocol.Teleport(..., FollowTerrainZ)` 跟随缺口（旧的 0x1ba `MoveTo` 会让外段乱走）。伤害 30 hits/s（`nextFinalBeamTick = now + 1/30`）：`FinalBeamDamage` 每下物理 13–19 + 三元素各 207–310（85: ×1.07），5%/20% 穿透，`NeverAilments`（不附带异常），`CannotBeEvaded`，命中刷新 `MavenNoRegenUntil = now + 10` 并施加 `MavenPunishmentRow`（仅在剩余 <1 s 时重发 buff 与刷新属性）。激光**常驻**：`StartMemoryGame`/`FinishMemory` 不再 Stop/Start，记忆游戏期间照常旋转与伤害。
- **核破韧阶段**：`MavenBrainFight.Act` 在 `s.NucleusActive && !s.NucleusDone` 只保留每 12 s `AddSummonedBoss`（最多 3 个），不再放霜弹幕/Ion/球/减速弹；`nextLargeBarrage = +∞`。`ResolveBrainBlast` 在中心放置永久重力井（`Radius = GravityWellRadius = 29`，`Until = now + 3600`，`VoidZoneArt`）。核自身不动，仅 `Ticks` 维持一字型细光束。
- **重力井半径**：`GravityWellRadius = 29`（`void_zone/rig.ao` 网格 ±242 单位 × scale 1.3 ≈ 29 格可见半径），井内 DoT 每 0.5 s 一次 1053–1580 冰霜伤害并续 `GravityWellUntil = now + 1.5`；重力井的 50% 减速取 `max(50, chill)` 不叠冰缓。
- **最终阶段贤主与核**：`MavenFight.Intermission` 在 `NucleusBar >= 2` 且核生命 ≤9% `MaxLife` 时拦下击杀（`DamageImmune`、`Aggro = false`、`LifePhases.Finish()`、`SetInvulnerable(..., MavenStasisBuffRow)`、`Teleport` 到中心），置 `Final = true`、`NucleusActive = false`、`MavenBar = 3`，核以卡在中心的形态留下（`MavenBrainFight.Act` 开头 `if (s.Final) return;`）；贤主传送到 `OuterArenaSpot(44..68)` 外圈战斗。`MavenFight.Act` 在本体阶段 `distance > 28 || (s.Final && distance < 14)` 时传送，最终阶段落点半径 44–68。`FinishMemory`（成功/失败）后若 `Final` 也传送回外圈。
- **Brain Blast 状态机**：通道搬到 `MavenBrainFight.Ticks`（`!blastCast && brainAtCentre` 时播 `CastBlip clip 3`、`CenterExplodeArt` + `AnimationUpdate clip 1`、写 `s.BlastStart = now`、`s.BlastAt = now + BlastSeconds`），不受 `busyUntil` 影响；`MavenFight.Intermission` 转阶段只写 `BlastAt = 0`、`BlastHit = false`，并调用 `HaltRings`、`SetOuterPlatforms(true)`、`FlashSafePlatforms`。核从轨道滑到中心加 1.5 s 缓冲：`brainGlideUntil` + `SlideToRoundedCell(fromPos, centre, 1.5, now)` + `MoveTo`，到期才 `brainAtCentre = true` 并开始脑爆。伤害只在 `BlastAt > 0 && now >= BlastAt` 结算。
- **画圈为牢（Circle Slam）**：本体 `MavenBar >= 1` 且距离 ≤95 时冷却 7 s；`CastClip(..., 24)` + `Announce("Do what I say!")`；牢笼/爆炸只用 `spellcast_aoe_01/aoe.ao`（`CircleCageArt`，3.0 s，scale 1.2），`pending` 的 `ImpactArt` 传空串（`Ticks` 仅当非空才再放特效），因此只炸一次且有伤害。伤害 `CircleSlamAttack`：84 物理 297–446 + 三元素各 4854–7281（5% 穿透）；85 物理 634–951 + 各 10352–15527（20% 穿透）；`AlwaysAilments`（100% 点燃/感电/冻结）、`CannotBeBlockedDodgedOrSuppressed`、`CannotBeEvaded`；爆炸半径 12。
- **记忆游戏惩罚**：踩错 `memChargeSpeed *= MemoryWrongSpeedup (2.5)`，**连续踩错叠乘、无上限**（旧的 `MemoryMaxSpeed` 封顶已移除）；踩对 `*= 0.8` 并回退 8%。
- **火球（11750 Sun Projectile）**：`MavenSuperFireShot` 碰撞半径 4 → 8。
- **时序对齐（2026-12-21 深夜，用户实机反馈“经常没伤害”“多一个火球”）**：
  - 画圈为牢：`spellcast_aoe_01/aoe.ao` 的 `once` clip 爆炸粒子事件在 1.866 s（boom_grdup）与 1.972 s（explode_cy），对象 3.0 s 寿命只是多留 1 s；原先伤害在施放后 3.0 s 才结算，视觉早已炸完，走开就无伤害。`CircleSlamBoomSeconds = 1.97`，`pending` 改为 `now + CircleSlamBoomSeconds`，与可见爆炸同帧结算（普通与调试入口同改）。
  - 核大激光 Ion Cannon：`rectbeam.ao` 的爆发事件在 clip 的 t=1.7 s；原 `ionBeamFxAt = now + IonCastSeconds - IonBeamLeadSeconds`（=1.7 s）让爆发发生在 3.4 s，伤害却在 6.0 s（晚 2.6 s，且对象 3.2 s 寿命在 4.9 s 就消失）。改为 `ionBeamFxAt = now + IonBeamLeadSeconds`（4.3 s），爆发正好落在 6.0 s 施放结束与 `ionHitAt` 同刻。
  - 超级火球（11750 Sun）：`sun/sun.ao` 与命中 End 特效会在 3.0 s clip 结束后 0.2 s 内与下一个技能（常为飞天拉丝）重叠，看起来像多出一个火球；施放后把 `busyUntil` 延到 `now + 4.4` 留出余韵，并在飞天拉丝开始前显式 `RemoveEffect(SunFx)`。
- **飞天拉丝（Tri-Beam Claws，`MavenTriBeam.cs`）**：中轴 = 施法瞬间贤主朝向 `Axis = atan2(player - Maven)`（`target.Walk.Position(started)` 与 `origin`）；局部坐标 `forward` 沿中轴、`lateral` 垂直中轴。两条三连组横向 `side * TriBeamStartLateral (24) ± TriBeamLaneSpacing (8)`，沿中轴从 `-side*90` 扫到 `+side*90`（`TriBeamSweepRange = 90`，总行程 180 格 = 竞技场直径）；扫掠窗口 `TriBeamSweepEndSeconds = 5.25`（1.5 s 标记后 3.75 s = 48 格/s，取旧 ~16 与新 82 的均值），`busyUntil = started + TriBeamSweepEndSeconds + 0.2`。每条拉丝有独立高空锚点 `TriBeamAnchorPoint`（`forward = 0`、与球同 lateral、`TriBeamAnchorHeightCells = 45`、`BlobWriter.FixedHeight`、不可见 `orb.ao` scale 0.01），锚点与贤主共线于过贤主且垂直于中轴的直线，拉丝从锚点到球的俯视投影平行于中轴。

## 8.1.14 审查意见修复（2026-12-25，针对 #2545 review）

- **胜利/奖励结算**：`MapBossFights.StoneOf(0)` 的 Defeat 改为贤主本体（`TheMaven`/`TheMavenEnraged_`/`TheMavenEnragedGauntlet`），`AtlasModule.IsPinnacleOrAtziriBoss`/`RecordPinnacleBossFlags`、成就映射同步改为本体；`KillRewards` 在 MavenBoss 区域把贤主本体的 `dropBossId` 映射为 `AtlasBosses.MavenBrain`（掉落池与 Uber 判定）并跳过早期核死亡掉落；`MavenArena.Step` 只在贤主本体倒下时结束竞技场；`QuestEngine` 移除不可达的 Nucleus `FormsAfter` 分支与 `SpawnMavenRing`。
- **核缺失/门控**：`MavenFight.Intermission` 不再把 `FindBrain` 为空当作死亡——`EnsureNucleus` 在中心重建（按当前条带 100/66/33% 设血并发送 LifeUpdate）；条带 0/1 只由核自己的生命门 `NucleusDone`（或确认死亡）结束，最后一条只由 ≤9% 塌缩阈值或确认死亡进入最终阶段；`ResolveBrainBlast` 交接时也保证核存在并把新核的无敌门清掉。
- **投递隔离**：`Intermission` 初始状态与 `ResolveBrainBlast` 的 `BlastHit/BlastRunning/NucleusActive/NucleusBar/NucleusAttackAt` 先写入并 `Save`，所有 Announce/平台/环/命中/清理经 `TrySend` 隔离；发送失败只记录日志，不阻断状态机，也不会重复结算（`ResolveBrainBlast` 以 `s.BlastHit` 防重入）。
- **记忆游戏**：成功判定改为 `TickMemory` 每 tick 复检存活玩家（一人完成、另一人离场/死亡后仍会成功）；失败爆炸改为 `Memory.Failing` 状态 + `memFailAt`/`memFailCentre`，由 `TickMemory` 在遭遇时钟上单次结算 `ResolveMemoryFailure`（拔掉 runner/断线/暂停不再丢免疫解除、爆炸或光束恢复）。
- **重力井归属**：只有 `MavenFight` 拥有井的伤害与视觉；核只在 `Sync.Wells` 记录 `FxId = 0` 的井，`MavenFight.Ticks` 统一创建 3600 s 寿命的 `void_zone` 特效并在到期/清场时同时移除两者（Uber/最终阶段仍持久化）。
- **安全平台 fallback**：`EnsurePlatforms` 的 fallback 从对角线 `(centre+34,+34)`（r≈48，不在安全楔形内）改为东侧安全楔形中心 `(centre.X + 98, centre.Y)`，与 `OnPlatform` 的 r 84..122、±18° 判定一致。
- **重载状态**：`Persisted` 新增 `Adds`、`Wells`、`NucleusAttackAt`；读档时恢复召唤物列表（每 tick 清理失效 id）、恢复井记录（`FxId=0` 由下一次 tick 重建视觉）、未完成的 Brain Blast 通道清零时钟让下一次 Ticks 重建罩子并重新计时；`FinalBeamsOn` 为真但特效数组为空（重载/特效被清）时由 `Ticks` 调 `StartFinalBeams` 重建内外段（`StartFinalBeams` 自己记录 `FinalBeamsStart` 并先清旧对象）；球的武装/自爆/引爆/移除都会 `Save` 且移除后的存档不再含该球（不会重复爆炸）。
- **延迟回调与带病 Buff**：`SwingClip`/`BrainSwingClip` 延迟 `0x1b2` 校验 `ActionGeneration`；`FlashSafePlatforms` 的 0.6 s 恢复校验 `Running` 且 Blast 仍在进行；记忆游戏失败的全环延迟移除保留 `memCircleFx` 引用由 `OnCleanup` 兜底；胼胝/飞拉丝的 cutter beam 行 1786 纳入 `AtlasBosses.ClearPlayerEffects`、`MavenFight` 过期清理与 `OnCleanup`，并单独定义为 `MavenCutterBeamRow`。
- **Brain Blast 与并发施法**：`MavenBrainFight.Ticks` 在 `BlastRunning && !BlastHit` 时取消 Ion Cannon、清掉细光束，保证条带在 Ion 施放 0.1 s 后被打空时不会在 6 s 后追加 Ion 伤害；罩子与 `BlastAt` 在 `Ticks` 内同步起算，固定 4 s 预警。
- **调试工具**：`MavenDebug` 默认完全不读文件，必须由进程环境变量 `Game_MAVEN_DEBUG` 显式指向 JSON 才启用；解析限制 32 KiB、拒绝重复 key、超长字符串与非法值，替换文件格式错误时重置为 inert（不再保留旧控制）；`Consume` 不再提前回执，Maven/Brain 在确有存活目标并执行后才 `Acknowledge`。
- **API/投射物/性能**：`BossMoves.BarrageOf` 恢复 4 参数重载并转发，删除未用的 3 参数重载，count override 统一 `Clamp(1, 256)`；`MonsterProjectileProfile` 透传 `projectile.Pierce`（Cascade 的 `Pierce = -1` 真正生效）；`TickOrbs` 不再每 tick 拷贝字典或为每个球分配 `Watchers()` 数组，Tri-Beam 逐次日志改为 `Trace` 门控；`MavenFight.MemoryMaxSpeed` 死常量移除。
- **文档**：`status/monsters.md` 的 Maven 段落压缩为 4 行并链接本文；`maven.md` §8.1.5/旧绕场球/2 s 缓冲段标注已作废，Ion 形态改为 ±2.5 格平行束、命中半宽 5；`MavenArena.SetForcefieldVisual/SetOuterPlatforms` 的重复 summary 分开；移除不存在的 `scripts/dev/maven_iterate.ps1` 引用。

## 8.1.15 审查第三轮修复（2026-12-25，against fbe9c0f74）

- **Cascade 穿透**：`ProjectileHostile` 的 `alwaysPierce` 加入 `profile.Pierce < 0`，catalog 的
  `Pierce = -1`（`MavenCannonColdProjectile`）不再被 `Math.Clamp(..., 0, 64)` 夹回 0。
- **记忆失败时序**：`FinishMemory` 在第一个 `await` 之前同时写入 `mem = Failing`、`memFailAt = now + 4.0`、
  `memFailCentre = centre`，重入的 `TickMemory` 不会看到 `memFailAt == 0` 而提前爆炸。
- **迭代快照**：`TickOrbs` 用 `s.Orbs.ToArray()` 快照并逐次复查 `TryGetValue/ReferenceEquals` 后才修改或标记移除；
  `Intermission` 与 `OnCleanup` 的井清理用 `s.Wells.ToArray()`。
- **Ion Cannon 收尾**：`TickIonCannon` 的早退改为 `if (!ionActive && !ionBeamAlive) return;`，命中判定加
  `ionActive` 条件，光束对象在 `ionBeamUntil` 仍被清理。
- **Uber 石头旗标**：`MavenWitnessing` 的 `LqfMavenVoidstoneUnlocked` 同时匹配 `TheMaven`、`TheMavenEnraged_`、
  `TheMavenEnragedGauntlet`。
- **存档有限性与井上限**：`Restore` 对所有持久化 double 经 `MavenEncounter.Finite`（非有限归 0），井半径
  `Clamp(1,200)`；`MavenEncounter.WellMaxCount = 24`，`MavenFight.Ticks` 超出时淘汰最旧井并移除其特效。
- **飞天拉丝细节**：`Enumerable.Range` 改为 `for` 循环；`await HitTraced` 后复查
  `!peer.Closed && !peer.LeavingArea && peer.PlayerLife > 0` 再改 Buff/刷新属性；`ClearTriBeam` 同步清
  `pendingFlyingLasers`。
- **中断清理**：`MavenFight.OnIntermissionAborted` 增删 `memRingFx`、`memFailAt`、`memSolved`、`memDetonated`、
  `memLastStepAt`；`MavenBrainFight.OnIntermissionAborted` 不再无条件写 `NucleusDone = true`（恢复后由生命门
  Intermission 再置位）。
- **MavenDebug**：递归校验嵌套对象的重复 key；空 `Request.Id` 忽略；文件替换/非法文件重置 `consumedId`；
  `Consume` 不提前标记，`Acknowledge` 成功后才记 `consumedId`（失败则请求保持 pending）；`ForcePhase` 先
  `Trim()` 再小写；修正日志中空 request 的格式化。
- **杂项**：修正 `AtlasBosses.cs`/`Monsters.cs` 注释里的字面 `/n`；本轮新增 C# 行均折到 <=120 字符。
- **验证状态**：`e3515c764` 已在客户端实机验证通过（最终五束激光、平台开关/泛金、Ion 爆发对齐 6.0 s、
  记忆游戏失败 4 s 爆炸与惩罚、最终血条结算）；仍缺 `AtlasBosses.PlayerStats` 分支的 `stat-builds` 前后 CPU 数值。

## 8.1.16 最终 Maven 掉落与经验门控（2026-12-25，实机反馈“击杀 Maven 没有任何奖励”）

- 根因：`TheMaven` 的 MonsterVarieties 行带 `ModsKeys` 6883 = `MonsterNoDropsOrExperience`，即使去掉
  `SpawnedMonster.NoRewards`，`BossMods.GivesNoItems`/`NoRewards` 仍会拦下 `RollKillLoot` 与经验；而原本的掉落池
  是按 `MavenBrainBoss` 配置的。
- 修复：`KillRewards.RewardsFinalMaven(player, m)` 仅对 `MavenBoss` 区域内的贤主本体三变体放行；`RollKillLoot`
  的 `MonsterGivesNoItems` 门控与 `MonsterKilledBy` 的经验门控在此时放行，`dropBossId` 映射为
  `AtlasBosses.MavenBrain`，使最终血条击杀掉落 Nucleus 的 Boss 掉落池并给经验；核的提前死亡仍无奖励。
- 井上限淘汰循环改为先 `RemoveAt(0)` 并保存、再 `await RemoveEffect(oldest.FxId)`，避免 `await` 期间列表被清空
  后越界。
