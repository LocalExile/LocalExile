using System.Runtime.CompilerServices;
using GameServer.Core.World;

// Death's Oath: "Trigger Level 20 Death Aura when Equipped" is a damage aura (DamageAuras.cs) around the wearer: chaos
// damage over time to the hostile monsters in its radius (30, grown by area), each marked with unique_deaths_oath_aura
// (its buff visual also draws the ring on the source). Walls block it like other area damage. "You take 450 Chaos
// Damage per second for 3 seconds on Kill" is the unique_deaths_oath_debuff on the killer (refreshes, does not stack).
public static partial class Game
{
    const string DeathAuraEffect = "DeathAura";
    const ushort DeathsOathAuraBuffRow = 218, DeathsOathDebuffRow = 219;
    const int DeathAuraBaseRadius = 30;

    sealed class DeathAuraState
    {
        public WornGrantedSkills.Grant Grant;
        public object? Area, Owner;
        public bool Live = true, Ring;
        public byte SentRadius;
        public readonly Dictionary<uint, ushort> Marks = [];
        public int Radius = DeathAuraBaseRadius;
        public int Hit, Blocked;
        public double NextLog;
    }

    static readonly ConditionalWeakTable<Player, DeathAuraState> DeathAuras = new();
    static readonly string[] DeathAuraScaledDpsInputs = ["basis_dps", "aura_effect_pct", "increased_pct"];

    // Starts, keeps or stops the aura from the worn grant (called when the stats change and on entering an area).
    static void ReconcileDeathAura(Player player)
    {
        WornGrantedSkills.Grant? grant = !player.Closed && !player.LeavingArea && !InTown(player) && CurrentGameRules
            ? AllWornGrantedSkillsOf(player).Where(w => w.EffectId == DeathAuraEffect && !w.Support
                && !IsInactive(player, w.Host) && LeagueFor(player).Rules.AllowsGemEffect(w.EffectId))
                .Select(w => (WornGrantedSkills.Grant?)w).FirstOrDefault() : null;
        DeathAuras.TryGetValue(player, out var state);
        if (state is { Live: true } && grant is { } same && state.Grant.Identity == same.Identity && state.Grant.Level == same.Level
            && ReferenceEquals(state.Area, player.Area) && ReferenceEquals(state.Owner, CombatLifetime))
        {
            state.Radius = DeathAuraRadius(player, same, DeathAuraOwnStats(player, same), CharacterPlayerStats(player));
            return;
        }
        if (state is not null) StopDeathAura(player, state, grant is null ? "no worn grant" : "restarted");
        if (grant is not { } g) return;
        var s = new DeathAuraState { Grant = g, Area = player.Area, Owner = CombatLifetime };
        var own = DeathAuraOwnStats(player, g);
        s.Radius = DeathAuraRadius(player, g, own, CharacterPlayerStats(player));
        DeathAuras.AddOrUpdate(player, s);
        StartDamageAura(player, new DamageAura
        {
            Name = "Death Aura",
            Radius = () => s.Radius,
            BuffRow = DeathsOathAuraBuffRow,
            Skill = 0,
            Marks = s.Marks,
            Running = () => s.Live && !player.Closed && ReferenceEquals(player.Area, s.Area),
            SourceCurrent = () => s.Live && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
                && ReferenceEquals(player.Area, s.Area) && !InGracePeriod(player),
            Active = () =>
            {
                // The ring: the aura's buff on its source (AuraSource) draws the radius effect, like other auras. The
                // buff ends on death (CancelOnDeath), so it comes back with the next frame alive.
                bool alive = player.PlayerLife > 0;
                byte clampedRadius = (byte)Math.Clamp(s.Radius, 1, 255);
                if (alive && (!s.Ring || clampedRadius != s.SentRadius))
                {
                    s.SentRadius = clampedRadius;
                    player.Area.Buffs.Keep(player.Id, new(DeathsOathAuraBuffRow, player.Id, AuraSource: true, DisplayState: 0)
                    {
                        AuraRadius = clampedRadius,
                        AuraFilter = 0x00004004u,
                    });
                }
                if (alive != s.Ring)
                {
                    s.Ring = alive;
                    if (!alive)
                    {
                        s.SentRadius = 0;
                        player.Area.Buffs.Clear(player.Id, DeathsOathAuraBuffRow, player.Id, auraSource: true);
                    }
                    if (GameServer.Core.Diagnostics.ServerTrace.Skills) Console.WriteLine($"[gateway] Death Aura ring {(alive ? "shown" : "hidden")}");
                }
                return alive && !InGracePeriod(player);
            },
            Sees = (origin, target) =>
            {
                bool clear = MeleeArcSight(player, origin, target);
                if (clear) s.Hit++; else s.Blocked++;
                return clear;
            },
            Damage = seconds =>
            {
                using var scope = new PlayerStatScope(player, fresh: true);
                var stats = new Dictionary<uint, int>(CharacterPlayerStats(player));
                var ownStats = DeathAuraOwnStats(player, s.Grant);
                double now = AreaTime(player);
                double perSecond = DeathAuraDps(stats, ownStats, lifetapActive: player.Lifetap.Until > now);
                s.Radius = DeathAuraRadius(player, s.Grant, ownStats, stats);
                if (GameServer.Core.Diagnostics.ServerTrace.Skills && now >= s.NextLog && s.Hit + s.Blocked > 0)
                {
                    Console.WriteLine($"[gateway] Death Aura: {perSecond:0} chaos/s, radius {s.Radius}, monster-frames hit {s.Hit}, behind walls {s.Blocked}");
                    s.NextLog = now + 1; s.Hit = s.Blocked = 0;
                }
                return (new SkillDamageContext(SkillHitKind.Spell, stats).OverTime(new DamageOverTime(DamageType.Chaos, perSecond, seconds)),
                    stats, KillLootSupport.Read(ownStats));
            },
        });
        if (GameServer.Core.Diagnostics.ServerTrace.Skills) Console.WriteLine($"[gateway] Death Aura on (level {g.Level}): base {own.GetValueOrDefault(Stat.BaseChaosDamageToDealPerMinute) / 60d:0} chaos/s, radius {s.Radius}");
    }

    static void StopDeathAura(Player player, DeathAuraState state, string why)
    {
        state.Live = false;
        if (DeathAuras.TryGetValue(player, out var current) && ReferenceEquals(current, state)) DeathAuras.Remove(player);
        if (ReferenceEquals(player.Area, state.Area))
        {
            foreach (uint id in state.Marks.Keys) player.Area.Buffs.Clear(id, DeathsOathAuraBuffRow, player.Id);
            if (state.Ring) player.Area.Buffs.Clear(player.Id, DeathsOathAuraBuffRow, player.Id, auraSource: true);
        }
        state.Ring = false;
        state.Marks.Clear();
        if (GameServer.Core.Diagnostics.ServerTrace.Skills) Console.WriteLine($"[gateway] Death Aura off ({why})");
    }

    // Radius 30 grown by area, aura area (base_aura_area_of_effect_+%, Pools.AuraAreaPct) included as for Pyroclast's aura.
    static int DeathAuraRadius(Player player, WornGrantedSkills.Grant grant, IReadOnlyDictionary<uint, int> own,
        IReadOnlyDictionary<uint, int> stats)
    {
        var scaling = SkillAreaStats(player, own, grant.Effect, stats);
        return SkillArea.Radius(DeathAuraBaseRadius, key => scaling.GetValueOrDefault(key)
            + (key == SkillArea.Increase ? player.Pools.AuraAreaPct : 0), spell: true);
    }

    // Support more multipliers applicable to Death Aura's chaos area damage over time (not spell damage).
    static readonly uint[] DeathAuraSupportMore =
    [
        Stat.SupportVoidManipulationChaosDamagePlusPctFinal,
        Stat.SupportAreaConcentrateAreaDamagePlusPctFinal,
        Stat.SupportEfficacyDamageOverTimePlusPctFinal,
        Stat.SupportRapidDecayDamageOverTimePlusPctFinal,
        Stat.SupportReducedDurationDamagePlusPctFinal,
        Stat.CrueltyDamageOverTimePlusPctFinal,
    ];

    static IReadOnlyDictionary<uint, int> DeathAuraOwnStats(Player player, WornGrantedSkills.Grant grant)
    {
        var equipment = ItemsOf(player).EquipmentSnapshot();
        if (equipment.Any(e => e.Item.Id == grant.Host))
            return WornSupportedSkill(player, grant, equipment, null).Stats;
        return SkillsFor(player).EffectStats(grant.Effect, grant.Level)
            .GroupBy(p => p.Item1).ToDictionary(p => p.Key, p => p.Sum(v => v.Item2));
    }

    // Base chaos per second from the skill (base_chaos_damage_to_deal_per_minute), scaled by non-curse enemy aura effect
    // (including The Sundered Will's chaos aura share), increases (excluding spell damage: DeathAura lacks
    // spell_damage_modifiers_apply_to_skill_dot), socketed support more multipliers, DoT multipliers, Malevolence and charges.
    static double DeathAuraDps(IReadOnlyDictionary<uint, int> stats, IReadOnlyDictionary<uint, int> own,
        bool lifetapActive = false)
    {
        int Own(uint key) => own.GetValueOrDefault(key);
        if (DamageStats.ProhibitedOverTime(DamageType.Chaos, Own)) return 0;
        double Get(uint key) => (double)stats.GetValueOrDefault(key) + own.GetValueOrDefault(key);
        double basis = Own(Stat.BaseChaosDamageToDealPerMinute) / 60d;
        double auraEffect = stats.GetValueOrDefault(Stat.NonCurseAuraEffectPlusPct)
            + stats.GetValueOrDefault(Stat.AuraEffectPlusPct)
            + (stats.GetValueOrDefault(Stat.NumberOfActiveLinks) > 0
                ? stats.GetValueOrDefault(Stat.NonCurseAuraEffectPlusPctWhileLinked) : 0)
            + ChaosDamageAuraEffectPct(stats);
        double increased = Get(Stat.DamagePlusPct) + Get(Stat.OnWeaponGlobalDamagePlusPct) + Get(Stat.ChaosDamagePlusPct)
            + Get(Stat.DamageOverTimePlusPct) + Get(Stat.ChaosDamageOverTimePlusPct) + Get(Stat.AreaDamagePlusPct);
        double dps = basis * Math.Max(0, 100 + auraEffect) / 100 * Math.Max(0, 100 + increased) / 100;
        if (Quantities.HasOverrides)
            dps = Quantities.OfDouble("death_aura_scaled_dps", dps, DeathAuraScaledDpsInputs,
                [basis, auraEffect, increased]);
        foreach (uint stat in DeathAuraSupportMore) dps *= Math.Max(0, 1 + Own(stat) / 100d);
        dps *= DotSupportMore(key => ActorScale.Saturate((long)Get(key)), lifetap: false);
        if (lifetapActive && Own(Lifetap.DamageStat) is int lifetap and not 0)
            dps *= Math.Max(0, 1 + lifetap / 100d);
        dps = dps * Math.Max(0, 100 + Get(Stat.DotMultiplierPlus) + Get(Stat.ChaosDotMultiplierPlus)) / 100;
        int deliriumMore = stats.GetValueOrDefault(Stat.DeliriumAuraDamageOverTimePlusPctFinal);
        return dps * Math.Max(0, 1 + deliriumMore / 100d) * ChargeDamageMore(stats) * TricksterDamageOverTimeMore(stats)
            * Math.Max(0, 1 + Get(Stat.OccultistChaosDamagePlusPctFinal) / 100d);
    }

    // GameEvents.MonsterKilled: the killer wearing Death's Oath takes its chaos degeneration for its duration.
    public static async Task DeathsOathKilled(MonsterKill kill)
    {
        var player = kill.Player;
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        var stats = CharacterPlayerStats(player);
        int perMinute = stats.GetValueOrDefault(Stat.DeathsOathDebuffOnKillBaseChaosDamageToDealPerMinute);
        int ms = stats.GetValueOrDefault(Stat.DeathsOathDebuffOnKillDurationMs);
        if (perMinute <= 0 || ms <= 0) return;
        await AddPlayerDebuff(player, DeathsOathDebuffRow, player.Id,
            new Dictionary<uint, int> { [Stat.BaseChaosDamageTakenPerMinute] = perMinute }, ms / 1000d);
    }
}
