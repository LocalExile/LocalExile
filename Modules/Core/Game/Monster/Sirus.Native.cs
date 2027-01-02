using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

static partial class Sirus
{
    static double Distance((int X, int Y) a, (int X, int Y) b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
    internal const string Area = "AtlasExilesBoss5", Root = "Metadata/Monsters/AtlasExiles/",
        // 8378 `AtlasExile5Apparition`, not 8379 `...ApparitionDetached`: only 8378's kit carries the full-size
        // meteor rain (`10145`, whose clip has the 401-unit forward landing point) and the full beam sweep (`10941`).
        Body = Root + "AtlasExile5", Throne = Root + "AtlasExile5Throne", Apparition = Root + "AtlasExile5Apparition",
        Detached = Apparition + "Detached",
        ApparitionDaemon = Root + "AtlasExile5ApparitionDaemon",
        PortalEscapeNpc = "Metadata/NPC/Epilogue/AtlasExile5PortalEscape",
        ZanaPostFightNpc = "Metadata/NPC/Epilogue/ZanaOrionPostFight",
        OriathDocksArea = "2_10_town",
        Storm = "Metadata/Monsters/InvisibleFire/InvisibleFireOrionDeathZone",
        StationaryStorm = "Metadata/Monsters/InvisibleFire/InvisibleFireOrionDeathZoneStationary";
    const string EnvKey = "sirus";
    const ushort EnvIntro = 78, EnvBurning1 = 82, EnvBurning2 = 83, EnvBurning3 = 84, EnvCompleted = 85;
    internal const byte RulesetRow = 101;
    // Retail Cap #6 (`AtlasExilesBoss5`, conn 18 & 20): S->C 0x02c9 row=101 len=4 [0x0c, 0x03, 0x00, 0x00].
    static readonly byte[] RulesetPayload = [0x0c, 0x03, 0x00, 0x00];
    internal static (byte Row, byte? PreloadGroup)? Header(Player player) =>
        player.Layout.Id == Area ? (RulesetRow, null) : null;
    internal static async Task Enter(Player player)
    {
        if (player.Layout.Id != Area) return;
        var area = player.Area;
        var instance = player.Instance;
        bool StillPresent() => area is not null && !player.Closed && !player.LeavingArea
            && !Program.OutputEnded(player) && ReferenceEquals(player.Area, area)
            && player.Instance == instance;
        if (!StillPresent()) return;
        try
        {
            await Send(player, InstanceRulesets.Data(RulesetRow, RulesetPayload), "0x02c9 AtlasOrionFightRules",
                still: StillPresent);
        }
        catch (Exception ex) when (ErebixDarkness.IsOutputFailure(player, ex)) { }
    }
    static readonly string[] OriathCivilians =
    [
        Root + "OrionArenaObjects/OriathCivilianMale1",
        Root + "OrionArenaObjects/OriathCivilianMale2",
        Root + "OrionArenaObjects/OriathCivilianFemale1_",
        Root + "OrionArenaObjects/OriathCivilianFemale2",
        Root + "OrionArenaObjects/OriathCivilianFemale3",
        Root + "OrionArenaObjects/OriathCivilianFemale4",
    ];
    const string Art = "Metadata/Effects/Spells/monsters_effects/AtlasExiles/Orion/";
    internal static bool IsActor(MonsterCatalog.Variety? v) =>
        v?.Id is Body or Throne or Apparition or Detached or ApparitionDaemon or Storm or StationaryStorm
            or Kirac or Zana;
    /// <summary>How fast he drifts out of the newly formed storm while on the throne, in cells per second. The live
    /// intermission takes 15-30 s to cross the storm's reach (~52 cells at 3.5 cells/s = ~15 s).</summary>
    internal const double ThroneDriftCellsPerSecond = 3.5;
    /// <summary>How close a player has to get for him to leave the throne. The wiki's rule is "close proximity with
    /// Sirus after the Deatomization Storm is created" — they have to walk underneath him, not merely into the
    /// arena, so this is deliberately tighter than the 48-cell re-engage distance.</summary>
    internal const double ThroneDismountCells = 24;
    internal static LifePhaseGate? Phases(MonsterCatalog.Variety v) => v.Id == Body ? new([75, 50, 25]) : null;
    /// <summary>Area level 85 is Uber Sirus (Awakening Fragments, `MapDeviceRecipes` row 56 `UberBossSirus`,
    /// which sets level 85 on `MapRunOf(c)?.Area.Level`; the level-84 crest fight is the ordinary one). The client's
    /// own level-85 rows are the Uber twins: `7013`/`7014` for the spam beam, `8101` for the clone beam, `10974` for
    /// the beam bomb, and `10970`-`10972` for the apparition's sweep.</summary>
    internal static bool Uber(Player c) => LevelFor(c) >= 85;
    internal static int LevelFor(Player c) =>
        (MapRunOf(c) is { Area.Level: > 0 } run ? run.Area.Level : ServerLevels.AreaLevel(c.Layout.Id)) >= 85 ? 85 : 84;
    // The map modifier may already be included by MonsterModEffects.DamageTaken.
    internal static int BaselineDamage(Player c, SpawnedMonster m) =>
        Uber(c) && m.Effects[global::Stat.MapMonsterDamageTakenPlusPctFinalFromAtlasKeystone] == 0 ? 30 : 100;
    static int Pick(Player c, int normal, int uber) => Uber(c) ? uber : normal;
    internal static StateMachineData? StartStates(MonsterCatalog.Variety v) => !IsActor(v) ? null
        : v.StateMachine?.Set("boss_life_bar", 0).Set("disable_life_bar", 1);
    // The client's `GrantedEffectsKeys` order, which is also the order the wire skill id counts in:
    // `Skill` is `0x4000 + index`, so a missing entry shifts every later skill onto the wrong one.
    // `AtlasBosses.SirusEffects` is the same list and is what `SkillsFor` sends; this aliases it so the two
    // can never drift apart again.
    static int[] BodyEffects => AtlasBosses.SirusEffects;
    static readonly RuleTable<SkillCatalog, ConcurrentDictionary<(int, byte), (int Level, Dictionary<uint, int> Stats, double Multiplier, int Crit)>> Native = new();
    static (int Level, Dictionary<uint, int> Stats, double Multiplier, int Crit) Data(Player c, int effect, byte level) =>
        Native.GetValue(Game.SkillsFor(c), _ => new()).GetOrAdd((effect, level), p => GolemData.Skill(Game.SkillsFor(c), p.Item1, p.Item2));
    static int Stat(Player c, int effect, byte level, uint name) => name is var key ? Data(c, effect, level).Stats.GetValueOrDefault(key) : 0;
    static IReadOnlyList<int> Effects(MonsterCatalog.Variety v) => v.Id == Body ? BodyEffects
        : v.Id is Apparition or Detached ? v.GrantedEffects ?? [] : [];
    static ushort Skill(MonsterCatalog.Variety v, int effect)
    {
        var effects = Effects(v);
        for (int i = 0; i < effects.Count; i++)
            if (effects[i] == effect) return (ushort)(0x4000 + i);
        throw new InvalidOperationException($"{v.Id} does not grant Sirus effect {effect}");
    }
    static IReadOnlyList<(uint, int)> SkillStats(Player c, MonsterCatalog.Variety v, byte level, int effect)
    {
        var own = WithBehaviourVariation(c, effect, Attack(c, v, level, effect).InPlaceSkillStats()).ToList();
        var raw = Data(c, effect, level).Stats;
        // Client action classes read the virtual duration stats (`0x168 skill_effect_duration`,
        // `0xca1 secondary_skill_effect_duration`) and the maze ring count (`10845`) from the skill's
        // stat block (`OrionBeamBomb` slot 161 `0x141d19f10`, `OrionCircleMazeBlast` `0x141d1c420`),
        // and `MonsterProjectileSkillStats` strips only cast-time/mana keys when forwarding the rest.
        if (raw.GetValueOrDefault(global::Stat.BaseSkillEffectDuration) is > 0 and int dur
            && own.All(s => s.Item1 != global::Stat.SkillEffectDuration))
            own.Add((global::Stat.SkillEffectDuration, dur));
        if (raw.GetValueOrDefault(global::Stat.BaseSecondarySkillEffectDuration) is > 0 and int secDur
            && own.All(s => s.Item1 != global::Stat.SecondarySkillEffectDuration))
            own.Add((global::Stat.SecondarySkillEffectDuration, secDur));
        var taken = own.Select(s => s.Item1).Concat(MonsterSkillStatsNotSent).ToHashSet();
        foreach (var (k, val) in raw)
            if (!taken.Contains(k)) own.Add((k, val));
        return own;
    }
    internal static IReadOnlyList<GrantedSkill>? SkillsFor(Player c, MonsterCatalog.Variety v, byte level) =>
        !IsActor(v) || Effects(v).Count == 0 ? null : [.. Effects(v).Select(e => Game.SkillsFor(c).FindByRow(Skill(v, e), e,
            Data(c, e, level).Level, SkillStats(c, v, level, e))).OfType<GrantedSkill>()];
    internal static MonsterAttack Attack(Player c, MonsterCatalog.Variety v, byte level, int effect)
    {
        var damage = DamagePacket.Empty;
        foreach (var type in DamageTypes.ConversionOrder)
        {
            string slug = type.ToString().ToLowerInvariant();
            int min = Stat(c, effect, level, global::Stat.Of($"spell_minimum_base_{slug}_damage")), max = Stat(c, effect, level, global::Stat.Of($"spell_maximum_base_{slug}_damage"));
            if (max == 0) { min = Stat(c, effect, level, global::Stat.Of($"minimum_base_{slug}_damage")); max = Stat(c, effect, level, global::Stat.Of($"maximum_base_{slug}_damage")); }
            if (max > 0) damage = damage.Add(type, new(min, max));
        }
        var physical = damage[DamageType.Physical];
        double remaining = 1;
        var converted = DamagePacket.Empty;
        foreach (var type in DamageTypes.ConversionOrder.Where(t => t != DamageType.Physical))
        {
            string slug = type.ToString().ToLowerInvariant();
            double fraction = Math.Min(remaining, Math.Max(0, Stat(c, effect, level, global::Stat.Of("skill_physical_damage_%_to_convert_to_" + slug)) / 100d));
            converted = converted.Add(type, damage[type]).Add(type, physical.Scale(fraction)); remaining -= fraction;
        }
        damage = converted.Add(DamageType.Physical, physical.Scale(remaining));
        return new(Skill(v, effect), Math.Max(.1, Game.SkillsFor(c).CastTimeMs(effect) / 1000d), 200, damage)
        {
            Spell = true, Scripted = true,
            CorruptedBlood = CorruptedBloodOnHit.From(name => Stat(c, effect, level, name)),
            Ailments = IncomingAilmentSettings(name => Stat(c, effect, level, name)),
        };
    }

    // The monster set, not the throne or the invulnerable projection, owns the encounter reward. The loot itself is
    // rolled from world.db drop_boss_pools by KillRewards (normal or uber group), like every other pinnacle boss.
    internal static bool OwnsKill(Player c, MonsterCatalog.Variety? v) => c.Layout.Id == Area && v?.Id == Body;

    // True once per instance, on the death that completes the last life phase.
    internal static bool ClaimRewards(Player c, SpawnedMonster m) =>
        OwnsKill(c, m.Variety) && m.Dead && m.LifePhases?.Completed == 3 && c.Instance.SetState(Flag("Rewards"));
}
