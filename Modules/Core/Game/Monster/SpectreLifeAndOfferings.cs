using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const int SpectreFireOffering = 5543, SpectreChaosOffering = 5545, JudgementSkeletonAura = 6860;
    const int SpectreAidRadius = 60, SpectreInfernomageBuff = 6824;

    static bool TryReserveSpectreInfernomageBuffLocked(Player player, GolemState.Golem spectre, (int X, int Y) at, double now)
    {
        if (spectre.Abilities.FirstOrDefault(a => a.Effect == SpectreInfernomageBuff && GolemReady(spectre, a, now)) is not { } spell)
            return false;
        var target = AreaPlayers(player).SelectMany(owner => UtilityFighters(owner)
                .Where(ally => InfernomageBuffTarget(player, spectre, owner, ally, at, now)))
            .OrderBy(ally => Dist(at, ally.Monster.Walk.Position(now))).ThenBy(ally => ally.Id).FirstOrDefault();
        if (target is null) return false;
        GolemReserveLocked(player, spectre, spell, target.Id, target.Monster, target.Monster.Walk.Position(now), now);
        return true;
    }

    static bool InfernomageBuffTarget(Player player, GolemState.Golem spectre, Player owner,
        GolemState.Golem ally, (int X, int Y) at, double now) =>
        ReferenceEquals(owner.Area, player.Area) && !ReferenceEquals(ally, spectre)
        && !ally.Monster.Hostile && !ally.Monster.Dead && ally.Monster.Life > 0 && !ally.Monster.EntranceGrace
        && owner.PlayerLife > 0 && GolemCurrent(owner, ally)
        && Dist(at, ally.Monster.Walk.Position(now)) <= MonsterSkills.MonsterAllyBuffRange;

    static void ReleaseSpectreInfernomageBuffLocked(Player player, GolemState.Golem spectre, GolemState.Action action, double now)
    {
        if (MonsterSkills.UseOf(SkillsFor(player), SpectreInfernomageBuff, spectre.Monster.Level) is not { BuffRow: > 0 } buff)
            return;
        var at = spectre.Monster.Walk.Position(now);
        foreach (var owner in AreaPlayers(player))
        {
            if (OwnedFighter(owner, action.Target) is not { } ally || !ReferenceEquals(ally.Monster, action.Victim)
                || !InfernomageBuffTarget(player, spectre, owner, ally, at, now)) continue;
            System.Diagnostics.Debug.Assert(buff.Stats.GetValueOrDefault(Stat.BaseDamageTakenPlusPct) < 0
                && buff.Stats.GetValueOrDefault(Stat.PhysicalDamagePctToAddAsFire) > 0);
            AddMinionStatBuff(owner, ally, spectre, buff.BuffRow, spectre.Id, buff.Stats, buff.Seconds);
            return;
        }
    }
    // ItemisedCorpse specifies the 20% exhaustion threshold and the share healed. Spell cost and recovery rate are
    // modelled estimates until the native AI values can be measured.
    const int SanguimancerSpellLifeCostPct = 10, SanguimancerExhaustedLifePct = 20, SanguimancerRecoveryPctPerSecond = 20;
    const ushort SanguimancerExhaustedBuff = 2388, SanguimancerSpellBuff = 2389;
    sealed class SanguimancerLifeState { public bool Exhausted, LowLifeAura; }
    static readonly RuleTable<GolemState.Golem, SanguimancerLifeState> SanguimancerLife = new();

    static bool IsSanguimancer(GolemState.Golem spectre) => spectre.Monster.Variety?.Row is 10214 or 10215 or 10216;

    static bool SpectreCanSpendLife(GolemState.Golem spectre, GolemState.Ability ability) =>
        !ability.Attack.Spell || !IsSanguimancer(spectre)
        || 100L * spectre.Monster.Life > SanguimancerExhaustedLifePct * (long)spectre.Monster.MaxLife
            && (!SanguimancerLife.TryGetValue(spectre, out var state) || !state.Exhausted);

    static bool TryPaySpectreLifeLocked(Player player, GolemState.Golem spectre, GolemState.Ability ability, double now)
    {
        if (!ability.Attack.Spell || !IsSanguimancer(spectre)) return true;
        if (!SpectreCanSpendLife(spectre, ability)) return false;
        uint cost = (uint)Math.Min(spectre.Monster.Life - 1L, Math.Max(1L, (long)spectre.Monster.MaxLife * SanguimancerSpellLifeCostPct / 100));
        spectre.Monster.Life -= cost;
        player.Minions.OutputQueue.Add(new([], "sanguimancer spell life cost", spectre.Id, spectre.Monster, PlayerMinions.OutputKind.Life));
        if (spectre.Monster.Variety?.Row is 10215 or 10216 && cost >= 10)
        {
            var at = spectre.Monster.Walk.Position(now);
            uint healing = cost / 10;
            Heal(player);
            foreach (var ally in player.Instance.PlayersExcept(player.Id))
                if (ReferenceEquals(ally.Area, player.Area)) Heal(ally);

            void Heal(Player recipient)
            {
                if (recipient.PlayerLife > 0 && recipient.PlayerLife < recipient.PlayerUnreservedLife
                    && Dist(recipient.Walk.Position(now), at) <= SpectreAidRadius
                && !LifeRecovery.NonLeechBlocked(PlayerStatValues(recipient).GetValueOrDefault))
                {
                    double carry = 0;
                    recipient.PlayerLife = PetrifiedBlood.RecoverLife(recipient, recipient.PlayerLife, healing, ref carry);
                    recipient.Frames.Area?.Life.Resend(recipient);
                }
                foreach (var ally in UtilityFighters(recipient))
                {
                    var body = ally.Monster;
                    if (ReferenceEquals(body, spectre.Monster) || body.Life >= body.MaxLife
                        || !GolemCurrent(recipient, ally) || Dist(body.Walk.Position(now), at) > SpectreAidRadius) continue;
                    body.Life = (uint)Math.Min(body.MaxLife, (long)body.Life + healing);
                    recipient.Minions.OutputQueue.Add(new([], "sanguimancer ally recovery", ally.Id, body, PlayerMinions.OutputKind.Life));
                }
            }
        }
        _ = SpectreLifeRecoveryLocked(player, spectre, 0, now);
        return true;
    }

    static double SpectreLifeRecoveryLocked(Player player, GolemState.Golem spectre, double elapsed, double now)
    {
        if (!IsSanguimancer(spectre)) return 0;
        var body = spectre.Monster;
        var state = SanguimancerLife.GetOrCreateValue(spectre);
        bool exhausted = state.Exhausted ? body.Life < body.MaxLife
            : 100L * body.Life <= SanguimancerExhaustedLifePct * (long)body.MaxLife;
        if (exhausted != state.Exhausted)
        {
            state.Exhausted = exhausted;
            if (exhausted) player.Area.Buffs.Set(spectre.Id, new(SanguimancerExhaustedBuff, spectre.Id,
                Values: [(uint)(SanguimancerRecoveryPctPerSecond * 60)]));
            else player.Area.Buffs.Clear(spectre.Id, SanguimancerExhaustedBuff, spectre.Id);
        }
        bool low = spectre.Monster.Variety?.Row == 10216 && 2L * body.Life <= body.MaxLife;
        if (low != state.LowLifeAura)
        {
            state.LowLifeAura = low;
            var aura = NativeMinionAuraStates.GetOrCreateValue(spectre);
            var ability = spectre.Abilities.FirstOrDefault(a => a.Effect == 6865);
            aura.Auras = low && ability is not null ? [NativeMinionAura(ability.Id, SanguimancerSpellBuff, SpectreAidRadius,
                [(Stat.SpellDamagePlusPct, GolemStat(ability.Stats, Stat.SpellDamagePlusPct))])] : [];
            if (player.Minions.All.FirstOrDefault(m => m.Id == spectre.Id) is { } source)
                SyncSharedMinionAuras(player, source, aura.Auras, now, double.PositiveInfinity, registered: false);
        }
        return exhausted ? body.MaxLife * elapsed * SanguimancerRecoveryPctPerSecond / 100d : 0;
    }

    static void ReleaseSpectreOfferingLocked(Player player, GolemState.Golem spectre, GolemState.Action action, double now)
    {
        var ability = action.Ability;
        bool fire = ability.Effect == SpectreFireOffering;
        var type = fire ? DamageType.Fire : DamageType.Chaos;
        double seconds = GolemStat(ability.Stats, Stat.BaseSkillEffectDuration) / 1000d;
        uint term = fire ? Stat.BaseFireDamageToDealPerMinute : Stat.BaseChaosDamageToDealPerMinute;
        var (dps, basis, increase) = GolemHazardDamage(player, spectre, now, GolemStat(ability.Stats, term) / 60d, area: true);
        if (seconds <= 0 || dps <= 0) return;
        uint? art = null;
        var at = action.Aim;
        if (GroundKindOf(fire ? "FireOfferingOfJudgement" : "ChaosOfferingOfJudgement") is { } kind)
        {
            art = player.TakeObjectId();
            float scale = kind.ArtCells > 0 ? (float)(ability.Radius / kind.ArtCells) : 1;
            var ground = new GroundEffectObject(at.X, at.Y, kind.ArtRow, kind.Art, (float)seconds) { Scale = scale, Team = 0 };
            player.Minions.OutputQueue.Add(new(InstanceEntities.CreateObject(art.Value,
                InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath), ground.Blob()), null, WorldId: art, CreatesObject: true));
            player.Minions.OutputQueue.Add(new(InstanceProtocol.EnterWakeZone(art.Value), null, WorldId: art));
        }
        spectre.Hazards.Add(new(ability.Effect, at, now + seconds, ability.Radius, dps, type,
            UnitDamagePerSecond: basis, NormalDamageIncrease: increase) { LastAt = now, Object = art });
    }

    static readonly uint[] JudgementAttackDamage =
    [
        Stat.AttackMinimumAddedFireDamage, Stat.AttackMaximumAddedFireDamage,
        Stat.AttackMinimumAddedChaosDamage, Stat.AttackMaximumAddedChaosDamage,
    ];

    const int SpiderMatriarchBuff = 6862;
    const int SpiderMatriarchRadius = 80;
    static readonly uint[] SpiderMatriarchAttackDamage = [Stat.AttackMinimumAddedChaosDamage, Stat.AttackMaximumAddedChaosDamage];

    static void AddSpectreFamilyDamage(Player player, GolemState.Golem recipient, Dictionary<uint, int> stats,
        double now, int effect, int variety, int perfectVariety, int radius, uint[] damageStats, bool eligible)
    {
        if (!eligible) return;
        var at = recipient.Monster.Walk.Position(now);
        GolemState.Ability? strongest = null;
        int largest = 0;
        Include(player);
        foreach (var peer in player.Instance.PlayersExcept(player.Id))
            if (ReferenceEquals(peer.Area, player.Area)) Include(peer);
        if (strongest is null) return;
        foreach (var key in damageStats)
            stats[key] = ActorScale.Saturate((long)stats.GetValueOrDefault(key) + GolemStat(strongest.Stats, key));

        void Include(Player owner)
        {
            foreach (var spirit in owner.Summons.Fighters.Values)
            {
                if (spirit.Id == recipient.Id || spirit.Monster?.Variety?.Row is not int row || row != variety && row != perfectVariety
                    || spirit.Monster.Dead || spirit.Monster.Life == 0 || owner.PlayerLife == 0
                    || !GolemCurrent(owner, spirit) || Dist(spirit.Monster.Walk.Position(now), at) > radius
                    || spirit.Abilities.FirstOrDefault(a => a.Effect == effect) is not { } aura) continue;
                int strength = damageStats.Sum(key => GolemStat(aura.Stats, key));
                if (strength > largest) (strongest, largest) = (aura, strength);
            }
        }
    }
}
