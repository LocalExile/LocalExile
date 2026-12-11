# The Maven

这份记录说明贤主本体战的公开战斗机制、邀请与解锁流程，以及客户端表和资源中可核对的技能、动作类别、动画 clip、投射物和特效路径。这里的 **The Maven’s Crucible** 指邀请战场，**Absence of Mercy and Empathy** 才是使用 The Maven’s Writ 开启的贤主本体战场。

本报告以 PoE Wiki《The Maven》当前条目为公开机制主来源，以客户端表和少量 GGPK 元数据核对对象与表现资源。来源直接陈述的规则标作 **Wiki 直接记载**。客户端表和 ACT/O​​T/AO 内容标作 **read-in-build**。按命名相似度关联、但没有表外键或资源边证明的内容标作 **候选关联**。Maxroll 仅补充阶段编号和阈值，标作 **二手资料**。

静态调查的客户端可执行文件 `F:/LxClient/Game.exe` SHA-256 为 `cc8aa38345be2a837575215d2ce142ebecf7b007345843265b335ebb8ac5964c`，与 `ClientBuilds.cs` 中的 3.29.3c release build 327984 相同。当前表导出来自 `F:/LxClient`，`extract-stamps.json` 的 `tables` 记录为 version 6、2026-11-14；`extract-report.json` 记载 942 张表已解码且 schema mismatch 为 0。该 stamp 没有单独保存 GGPK build id，所以这里以可执行文件哈希确定客户端代码 build，以同目录导出表和本地 GGPK 资源作配套证据。

## 1. 遭遇身份与进入流程

| 对象 | 客户端表证据 | 确认内容 |
|---|---|---|
| 邀请战场 | `WorldAreas` row 1796，`Id=MavenHub` | 名称为 The Maven’s Crucible，区域等级 68。它是邀请战场，不是 Maven 本体战场。 |
| Maven 本体战场 | `WorldAreas` row 1797，`Id=MavenBoss` | 名称 Absence of Mercy and Empathy，区域等级 84，boss key 为 `[9018, 9021]`。 |
| The Maven | `MonsterVarieties` row 9018 | `Id=Metadata/Monsters/MavenBoss/TheMaven`，`BaseMonsterTypeIndex=Metadata/Monsters/TheCollector/TheCollector`，主体模型和 ACT 为 `TheCollector.ao/.act`。 |
| Nucleus of the Maven | `MonsterVarieties` row 9021 | `Id=Metadata/Monsters/MavenBoss/MavenBrainBoss`，主体 AO 为跨目录资源 `Metadata/Monsters/ShaperCthulhuBoss/TheCollectorBrain.ao`，ACT 为 `Metadata/Monsters/MavenBoss/MavenBrainBoss.act`。 |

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

来源：[The Maven — Maven phases / Nucleus phases / Final phase](https://www.poewiki.net/wiki/The_Maven#Maven_phases)、[Maxroll The Maven Boss Guide — Phases](https://maxroll.gg/poe/bosses/the-maven-boss-guide)。

## 3. 可见机制、动作预警与规避

| 使用者 | 招式 | 预警与动作 | 命中或场地结果 |
|---|---|---|---|
| The Maven | 普通投射物 | 单发瞄准玩家的投射物。Wiki 未列专属语音。 | 闪电伤害。客户端 `MavenProjectile` 资源记录提供独立投射物 AO。 |
| The Maven | Tri-Beam Claws | 台词 “Stand still!” 后，两组三束地面激光向相反方向移动。 | 高额元素伤害。要离开光束扫过的地面区域。 |
| The Maven | Cascade of Pain / Frost Projectiles | 台词 “A cascade of pain!” 后连续发射五枚穿透冰球。 | 冰伤害。Wiki 记载 Uber Maven 额外发射两枚。 |
| The Maven | Sun / Super Fire Projectile | Maxroll 描述 Maven 跟踪玩家并蓄起大型火球，发射后可横向闪避。 | 命中爆炸并造成火伤害与 Ignite。Wiki 的 Uber 变化说明其额外发射四枚。 |
| The Maven | Collapse Volatiles | 台词 “Mine!”。场内 Volatile Orbs 转为紫色并追逐玩家，随后爆炸。 | 追踪压力与闪电爆炸。此前 Nucleus 已生成的球会转变行为。 |
| The Maven | Memory Game | 台词 “Death will not be an escape.” 后传送到 arena 中心并无敌。等待后以紫色闪光依次提示左、右、上三个区域。 | 玩家按相同顺序经过区域。Wiki 记载此机制有 60 秒冷却，并在后续 Maven 段及最终段出现。 |
| The Maven | Memory Game Blast | 台词 “Scurry, scurry!” 后开始从中心扩大的全场爆炸，正确区域会闪绿，错误步骤会闪红并加快扩张。 | 踩入已充能区域、完整区域被爆炸覆盖或完成序列时会触发高伤害爆炸。进入危险区域会获得 Maven’s Game，造成火、冰、闪电持续伤害并降低移动速度。 |
| The Maven | Circle Slam | 台词 “Do what I say!” 后先蓄力一个小圆区域，再爆发。 | 高额物理转元素伤害，必定施加 Ignite、Shock、Freeze，绕过 Block 与 Dodge。Wiki 将其列为 Maven Phase 2 与 3 技能。 |
| Nucleus | Volatile Orbs | 连续发射多枚球，随后沿 arena 环绕。 | 延迟接触爆炸，造成闪电伤害。部分存活球可被 Maven 的 Collapse Volatiles 转为追踪球。 |
| Nucleus | Ball Lightning | 五枚慢速球连续横穿 arena。 | 碰撞爆炸并造成闪电伤害。 |
| Nucleus | Decelerating Projectiles / Gravity Well | 三枚投射物减速后转向追逐玩家，随后以冷伤爆炸。 | 爆炸位置留下冷伤持续区域，并造成 50% action speed slow。Wiki 描述这些区域会随 Maven 段切换重置，但最终阶段不会清除。Uber Maven 中 Gravity Wells 持续全场。 |
| Nucleus | Ion Cannon | 台词 “Death made real.” 后蓄力宽光束。 | 高额冰与闪电伤害，必定三种元素异常，绕过 Block 与 Dodge。Wiki 将其列为 Maven Phase 2 与 3 同场技能。 |
| Nucleus | Brain Blast | 脑体蓄力全场爆炸，台词包括 “Pain will be returned tenfold.”、“Time contorts.”、“Reality bends.”，落爆时说 “Space aligns.” 两侧小平台暂时开放。 | 玩家必须在爆炸前移至一个外侧平台。爆炸清除剩余 Volatile Orbs，造成极高多段物理转元素伤害并绕过 Block 与 Dodge。 |
| Nucleus | Brain Beam 与召唤首领 | 脑体阶段从两侧平台方向生成两束旋转光束，并持续召唤地图首领。 | 触碰光束施加 Maven’s Punishment，最大元素抗性降低 10%，10 秒内停止 Life 与 Energy Shield 恢复。 |
| Nucleus | 最终五束 Brain Beam | Nucleus 在中心塌缩后生成五束旋转光束。每束带一个会移动的安全缺口。 | 触线施加 Maven’s Punishment。Wiki 明确写 Leap Slam 不能跳过光束。 |

Wiki 特别说明 Memory Game 从错误区域开始时未必会计作错误，正确起步才会以绿色闪烁确认第一步。该注记与攻略“错步后几乎无法完成”的简化说法不同，应以 Wiki 的更具体规则为准。普通遭遇、Uber 遭遇与不同游戏版本的球体持留规则也有差别。

来源：[The Maven](https://www.poewiki.net/wiki/The_Maven)、[Maxroll The Maven Boss Guide — Skills Breakdown](https://maxroll.gg/poe/bosses/the-maven-boss-guide)。

## 4. Maven 的客户端技能表与动作

`MonsterVarieties.GrantedEffectsKeys` 是 variety 到 GrantedEffects 的直接表关系。以下 CastTime 均来自 GrantedEffects，单位为毫秒。**CastTime 是技能数据的动作时长，不是 Wiki 所说的冷却间隔，也不足以单独确定伤害结算时刻。** `Animation` 是 Animation 表行号；为空表示该行没有显式动画类别，不能据此推断客户端无动画。

| variety / GrantedEffects 行 | 客户端技能名 | CastTime | 动作类别与 ACT 线索 | 可以确认的关联 |
|---|---|---:|---|---|
| The Maven 9018 → 6810 | `TeleportMaven` | 1500 | Animation 51 `HeavyStrike`，ACT `HeavyStrike = teleport_01` | 表行直接连到 HeavyStrike 类别，动作 clip 名来自 TheCollector.act。 |
| The Maven 9018 → 6811 | `TeleportMavenToCentre` | 2500 | Animation 51 `HeavyStrike`，ACT `HeavyStrike = teleport_01` | 同一类别，不同 CastTime；中心传送用途来自技能名和 Wiki 阶段叙述。 |
| The Maven 9018 → 11748 | `MavenProjectile` | 1500 | Animation 为空。TheCollector.act 有通用 `SpellProjectile` 动作链 | Projectiles row 1065 同名资源为 `MavenProjectile`，速度 2250、碰撞半径 3、AO 指向 `.../Maven/basic_projectile2/b_projectile2.ao`。GrantedEffects 与 Projectiles 之间没有显式外键，伤害技能和 projectile row 的连接是候选关联。 |
| The Maven 9018 → 11739 | `MavenEASLaserBarrage` | 5000 | Animation 33 `SpellAreaOfEffectCold`，ACT clip `carpet_bomb_01` | 这是直接的技能类别到 ACT clip 关联。没有数据直接证明它就是 Wiki 的 Tri-Beam Claws。 |
| The Maven 9018 → 11740 | `MavenEASCannon` | 3500 | Animation 34 `SpellAreaOfEffectLightning`，ACT clip `cannon_01` | TheCollector.act 显式将 clip 关联到 `.../Maven/on_act/cannon_01/ao/rig.ao`。 |
| The Maven 9018 → 11741 | `MavenEASCircleSlam` | 3000 | Animation 35 `SpellAreaOfEffectChaos`，ACT clip `spellcast_aoe_01` | clip 类别有直接关联，具体与 Wiki Circle Slam 的关系没有独立外键证明。 |
| The Maven 9018 → 11725 | `MavenCircleSlam` | 1000 | Animation 为空，ActiveSkill 是 `effect_driven_spell` | Wiki 的 Circle Slam 招式名相同，静态表没有对应 ACT clip 字段。 |
| The Maven 9018 → 11736–11738 | `MavenMemoryGame`, `MavenMemoryGame2`, `MavenMemoryGame3` | 7500 | 均使用 ActiveSkill `maven_memory_game`、ActionType `MavenMemoryGame`，Animation 为空 | `GrantedEffectStatSets` 的 `upheaval_number_of_spikes` 分别为 3、5、6，持续时间字段为 12000。这个数值说明客户端有三个参数变体，单凭字段名不能把它直接等同于 Wiki 的记忆序列长度。 |
| The Maven 9018 → 11749 | `MavenCannonColdProjectile` | 1000 | Animation 为空 | 同名 Projectiles row 1063 指向冷色投射物 AO，速度 1500、碰撞半径 4。该表间关系由命名与项目资源行吻合，未看到显式 FK。 |
| The Maven 9018 → 11750 | `MavenSuperFireProjectile` | 3000 | Animation 24 `SpellProjectileFire`，ACT clip `cannon_super_01` | TheCollector.act 显式关联 `.../Maven/on_act/cannon_super_01/ao/onact_cannon_super.ao`。Projectiles row 1064 同名，AO 为 `.../cannon_01/fire_projectiles/f_projectile.ao`，速度 750、碰撞半径 4。Maxroll 将大型火球称作 Sun Projectile。 |
| The Maven 9018 → 11751 | `MavenSuperFireProjectileImpact` | 1000 | Animation 为空 | 命中后的区域辅助 effect，ActiveSkill 指向 `geometry_spell`。 |
| The Maven 9018 → 11761 | `MavenCollapseVolatiles` | 2500 | Animation 13 `GroundSlam`，ACT clip `detonate_01` | 该 effect 名称与 Wiki 的 Collapse Volatiles 对应。ACT 只证明动作类别和 clip，不证明被改变的 orb 在画面中的逐帧表现。 |
| Enraged variant 9019/9020 → 11734/11735 | `MavenRotatingBeams`, `MavenRotatingBeamsBackwards` | 各 1000 | ActionType 为 `MavenRotatingBeams`，Animation 为空 | 只出现在 Enraged variety 的 granted-effect 列表。不能据此把它直接等同最终阶段 Nucleus 的五束 Brain Beam。 |
| The Maven 9018 → 11742–11747 | `MavenLaserBarrageMoveDaemon1–6` | 各 1000 | ActiveSkill `move_daemon`，无 Animation | 六个 helper effect 与六个 InvisibleFire target variety 9030–9035 同属 Maven 数据。它们说明 beam barrage 有分开的移动/目标实体，不足以单独推出六道可伤害光束的完整时序。 |

**read-in-build：** `Animation[24/25/33/34/35/51]` 分别为 `SpellProjectileFire`、`SpellProjectileCold`、`SpellAreaOfEffectCold`、`SpellAreaOfEffectLightning`、`SpellAreaOfEffectChaos`、`HeavyStrike`。`TheCollector.act` 将这些动作类别映射到上述 clip。除明确写出 `effect "..."` 的动作外，ACT 没有给每个 skill 单独连接一个 AO 文件。

## 5. Nucleus 技能、投射物与辅助 effect

Nucleus row 9021 的 GrantedEffectsKeys 共有 16 项。主技能与辅助 effect 分开记录，避免把内部投射物碰撞处理误当成额外的玩家招式。

| GrantedEffects 行 | 客户端技能名 | CastTime | 动作 / 资源证据 | Wiki 能力对应 |
|---|---|---:|---|---|
| 11723 | `MavenBrainChargeBeam` | 3000 | ActiveSkill row 1695 `maven_brain_charge_beam`，ActionType row 1098 `MavenBrainChargeBeam`，HASH16 6037。Animation 为空，ACT 无同名 action key。 | 与脑体束光类能力相符，但不能仅据名字指定为 Brain Beam 或 Ion Cannon。 |
| 11724 | `MavenBrainIonCannon` | 6000 | ActiveSkill `effect_driven_spell`，Animation 为空。MavenBrainBoss.act 有 `SpellAreaOfEffect = ion_cannon_01`，但 GrantedEffects 行没有 animation 关联，二者的逐行连接未证实。 | Wiki 的 Ion Cannon，phase 2/3 蓄力宽束。 |
| 11726 | `MavenBrainBeamBlast` | 4000 | Animation 24 `SpellProjectileFire` → MavenBrainBoss.act 的 `epic_beam_01`。ACT 没有给这行附加 AO。 | 名称与 Brain Blast/束光类语义相似，但 Wiki 的全场爆炸并未由这行的资源字段单独证明。 |
| 11727 | `MavenBrainProjectileBlast` | 3000 | Animation 25 `SpellProjectileCold` → `epic_projectile_01`，ACT 显式连接 `.../brain/on_act/epic_proj_01/ao/rig.ao`。 | 投射物类动作。Wiki 的 Ball Lightning 与 Nucleus 投射物叙述可作行为参考，不把它们强行合并为同一招。 |
| 11728 | `MavenBrainLargeProjectileBarrage` | 8000 | Animation 20 `SpellProjectile` → `epic_barrage_01`。 | Wiki 名称为 Nucleus 的投射物弹幕。 |
| 11729 | `MavenBrainSmallProjectileBarrage` | 4000 | Animation 20 `SpellProjectile` → `epic_barrage_01`。 | 小型弹幕变体。 |
| 11752–11754 | `MavenBrainDeceleratingProjectile`, `...2`, `...3` | 各 1000 | 无显式 Animation。Projectiles rows 1070–1072 指向共同的 `.../brain/decelerating_projectile/rig.ao`，速度 750、碰撞半径 3、使用目标位置。 | Wiki 的三枚减速追踪弹与 Gravity Well。 |
| 11730–11732 | `MavenBrainProjectileBlastMPS`, `MavenBrainLargeProjectileBarrageMPS`, `MavenBrainSmallProjectileBarrageMPS` | 各 1000 | helper 行，Animation 为空，ActiveSkill 为通用 projectile spell。 | 辅助投射物处理，不单列成新招式。 |
| 11733 | `MavenBrainLargeProjectileImpactGS` | 1000 | ActiveSkill `geometry_spell`，Animation 为空。 | 大型弹幕的命中辅助 effect。 |
| 11756 | `MavenBrainProjectileBarrageExplode` | 1000 | 区域命中辅助 effect，Animation 为空。 | 不足以证明一个独立的额外 boss 招式。 |
| 11762–11763 | `MavenBrainBeamVolatileExplode`, `MavenBrainIonCannonVolatileExplode` | 各 1000 | 区域爆炸辅助 effect，Animation 为空。 | 用于束光或 Ion Cannon 相关的 Volatile 爆炸路径，具体调度逻辑未由表单独揭示。 |

投射物表还给出 MavenBrainProjectileBlast row 1060，AO 为 `.../brain/projectiles/sml_projectile.ao`，速度 750、碰撞半径 2；LargeProjectileBarrage row 1061，AO 为 `.../brain/projectile2/big_projectile.ao`，速度 300、半径 3；SmallProjectileBarrage row 1062 使用 sml_projectile AO，速度 750、半径 3；MavenCannonColdProjectile row 1063 和 MavenSuperFireProjectile row 1064 的路径与属性见上一节。Projectiles 表没有 `ActiveSkill` 或 `GrantedEffect` 外键字段，因此这些行与技能的关系以行名、技能 stat set 和资源命名交叉核对，不能称为一条显式表 FK。

### Nucleus 的 ACT 与 AO 层次

`MavenBrainBoss.act` 的动作类别包括 `Melee = epic_projectile_01`、`Emerge = intro_01`、`SpellAreaOfEffect = ion_cannon_01`、`SpellProjectile = epic_barrage_01`、`SpellProjectileFire = epic_beam_01`、`SpellProjectileCold = epic_projectile_01`。`SpellProjectileCold` 显式连接 on-act AO `.../brain/on_act/epic_proj_01/ao/rig.ao`。Nucleus 主体 AO 是 `TheCollectorBrain.ao`，不能和该 on-act projectile AO 混为一项资源。

主 Maven 对象的 ACT 还把 `Emerge` 映射为 `start_fight_01` 并连接 intro rig AO，把 `SpellProjectile` 后续动作连接到 `spellcast_projectile_02` rig AO。Memory Game 相关动作标签包括 `ChangeToStance4=memory_start_01`、`HookOut=memory_start_01`、`Cyclone=memory_channel_chill_01`、`BlastRain=memory_chill_to_angry_01`、`LongOpen=memory_channel_angry_01`、`HookIn=memory_finish_01`。这些是 ACT 中的 clip/action 名，Wiki 的区域规则解释其玩家用途；仅凭标签无法还原动画的每一帧和同步时间。

抽样 `.ot` 对象还显示主 Maven 从 base object 加载 alive、death、memory-game teleport 与 revive 等 EPK；Nucleus `.ot` 有 brain bodyfx、beam-down energy、beam-shield AO 路径。`MonsterVarieties.EPKFile` 对 Maven 和 Nucleus 都为空，这表示该字段没直接给 EPK 文件名，不是否定 `.ot` 的 AddEffectPack/RemoveEffectPack 资源引用。

### 子实体及非终局 Maven 变体

| MonsterVarieties 行 | 对象 | `GrantedEffectsKeys` / 资源 | 作用边界 |
|---|---|---|---|
| 9023 | `MavenBrainOrbitDaemon`，显示名 Volatile Core | effects `[406,11757,11758,11759,11760]`；ACT `TheCollectorBrainOrbitDaemon.act`；AO `.../brain/projectiles/sml_projectile.ao` | `406` 是通用 `Melee`；11757/11758 是 `MavenBrainOrbitDaemonExplode` 的普通/Enraged 变体；11759/11760 是普通/紫色 `MavenVolatileExplodeNoCast`。它是 Nucleus 发出的 orb 子实体，不计作一个新 boss 主招式。 |
| 9024–9025 | `MavenBrainVoidsandDaemon` 与 Gauntlet 变体，显示名 Volatile Core | normal effect `[8844,11755]`，Gauntlet `[8847,11755]`；AO `.../brain/decelerating_projectile/rig.ao` | 8844/8847 是 `MavenBrainVoidsand` 变体，11755 是 `MavenBrainDeceleratingProjectileExplode`。与减速投射物/Gravity Well 的关联由同组资源路径和表名支持。 |
| 9030–9035 | 六个 `MavenLaserBarrageTarget` Invisible variety | 每个都带 effect 1872 `MavenLaserBeamImpacts`，共用 InvisibleFire ACT/AO | 表明 laser barrage 使用多个独立目标/影响实体。六个目标数据不能单独证明光束数量、转速或落点时序。 |
| 9026–9029、9036–9040 | `TheMavenMap` / supporter / proving-ground 与 Chill、Degen、Volatile、Beam Orb 变体 | `MonsterVarieties` 指向 `TheCollectorMap*.act`、supporter AO 与 `buffing_orbs/buff_orbs.ao` | 这些是地图见证/辅助对象的另一套 kit。它们不属于 Maven Writ 本体战中 The Maven + Nucleus 的核心 GrantedEffects 列表。 |

**read-in-build：** 主体与子实体之间由 `MonsterVarieties` 的 `GrantedEffectsKeys` 连接。表中的 `MavenBrainOrbitDaemonExplode`、`MavenBrainDeceleratingProjectileExplode` 和 Invisible target effect 说明实现会拆分主体施法、orb 实体和命中处理。当前 client resource layer 没有把这些所有子实体与每个公开 Wiki 招式做完整外键映射，以上只按原始 FK、同组表名和路径描述。

## 6. 资源与代码交叉证据

| 结论 | 证据链 | 等级 |
|---|---|---|
| 最终战同时配置 The Maven 与 Nucleus | `WorldAreas row 1797` → variety keys `[9018,9021]` → 两条 `MonsterVarieties` 对象记录 | read-in-build |
| The Maven 资源使用 TheCollector 身份目录 | Maven row 9018 的 BaseMonsterTypeIndex / ACTFiles / AOFiles 指向 `TheCollector`；GGPK 中对应 `.ot/.act/.ao` | read-in-build |
| Nucleus 主体与技能效果文件跨目录 | MavenBrainBoss variety 的 ACT/主体 AO 路径，GrantedEffects 与 Projectile 行指向 Maven/brain 下的 projectile 与 on-act AO | read-in-build，部分 projectile 子关系为候选关联 |
| MavenBossFightRules 控制 arena rings 与 Memory Game visuals | Rulesets row 112；S→C `0x001e` 的 start/stop ring 字符串及 `0x02c9` 子 id 0/1/2 的状态、浮点参数、stop/start 控制路径 | 已登记的 read-in-disassembler 证据，见 `21-hideouts.md` |
| Nucleus charge beam 有动作构造函数链接 | ActionType row 1098 `MavenBrainChargeBeam` / HASH16 6037；resource layer 记录其实现锚点 `0x14198242d` 与 `0x14127a43d` | read-in-disassembler，引用 `Agents/docs/re/resource.json` 的既有实现链接 |
| Maven Memory Game 与 Rotating Beams 有动作构造函数链接 | ActionTypes rows 1100/1099，resource layer anchors `0x141bc0b7f` / `0x141bc1c80` | read-in-disassembler |

`read-in-disassembler` 的动作实现链接来自现成 RE resource layer。这里复述索引中保存的符号/锚点，不为这些函数新增名字，也不把调用边扩大解释成完整技能调度逻辑。

## 7. Uber 变化与版本分歧

当前 PoE Wiki 写明 Uber Maven 由四个 Reality Fragments 开启，区域等级 85，区域带 70% less damage taken；Cascade of Pain 多两枚、Sun projectile 多四枚、Gravity Wells 全程保留、Tri-Beam Claws 施加 Maven’s Punishment、Memory Game 更快。Maxroll 页面仍写五个 Reality Fragments。此处采用 Wiki 当前页面规则，Maxroll 只用于阶段拆分和招式导览。

| 项目 | 标准 Maven | Uber Maven |
|---|---|---|
| 入口 | The Maven’s Writ | 四个 Reality Fragments（当前 Wiki） |
| Arena modifier | Wiki 未列该 Uber modifier | 70% less damage taken |
| Cascade of Pain | 五枚顺序冰球 | 多两枚 |
| Sun projectile | 基础火球 | 多四枚 |
| Gravity Wells | 按 Maven phase 重置，最终段保留 | 全程持续 |
| Tri-Beam Claws | 地面扫线 | 另施加 Maven’s Punishment |
| Memory Game | 标准节奏 | 播放更快 |

来源：[The Maven — Uber boss variant](https://www.poewiki.net/wiki/The_Maven#Uber_boss_variant)、[Maxroll The Maven Boss Guide — Uber Maven](https://maxroll.gg/poe/bosses/the-maven-boss-guide)。

## 8. 证据边界与未决项

- 当前资料足以列出公开招式、玩家可见预警、阶段用途和多条表行/动画/资源路径。静态表没有完整 boss AI 状态机，因此不能从中复原每招的随机选择权重、冷却调度、目标更新频率或每个 build 的伤害数字。
- `GrantedEffects.Animation` 是 Animation 类别的行号，ACT 将类别映射为 clip。该字段为空的技能不因此变成“无动画”；它可能依赖 `ActionType`、stance、effect-driven spell 或脚本驱动。本报告没有把 `Animation=null` 的技能猜成静止动作。
- 当前本地 `re.db` 的 `animation_clip` 表为 0 行。clip 名直接从少量 Maven `.act` 样本读取，未批量提取所有 AO/EPK，也未检查游戏运行时画面。因此报告可以确认资源引用和动作类别，不能用静态资源名保证最终渲染长相或技能命中时刻。
- 三套 Memory Game StatSet 的 `upheaval_number_of_spikes` 为 3、5、6。Maxroll 简化描述主要阶段为 3 格与 6 格，Wiki 页面则记载部分记忆规则；这些数据不足以把每个 spike 值直接解释为完整序列长度。
- `MavenEASLaserBarrage`、`MavenEASCannon`、`MavenEASCircleSlam` 是 Maven 主体实际引用的 GrantedEffects。EAS 前缀的项目内部含义未在所查表字段中定义。它们不能仅凭名字就与 Wiki 的 Tri-Beam、Ion Cannon 或 Circle Slam 一一绑定。
- `MavenRotatingBeams` / `MavenRotatingBeamsBackwards` 出现在 Enraged variety 的 effect 列表中，Wiki 最终五束光则归于 Nucleus collapse 阶段。二者名称相似，但目前没有直接资源外键证明为同一技能。
- `MavenBrainChargeBeam` 有 ActionType HASH16 和实现锚点，但其 GrantedEffects.Animation 为空，Nucleus ACT 也没有同名类别。本次不能为它指定专属 clip 或 AO。
- Maxroll 阶段指南与当前 Wiki 对 Uber 入场碎片数量不同。来源存在直接冲突时，本报告按当前 Wiki 条目写规则，并保留 Maxroll 作为阶段流程的次级佐证。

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

- [Maxroll The Maven Boss Guide](https://maxroll.gg/poe/bosses/the-maven-boss-guide) — seven-segment phase breakdown, Nucleus health thresholds and supplementary skill explanations. Current Wiki takes priority where the two disagree.
