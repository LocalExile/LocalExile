using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string ViolentPaceEffect = "ViolentPace";
    public const string DeathWalkEffect = "DeathWalk";
    public const string ArcaneWakeEffect = "ArcaneWake";
    public const string UnseenStrikeEffect = "UnseenStrike";
    public const string ShieldShatterEffect = "ShieldShatter";
    public const string TriggeredStarfallEffect = "TriggeredStarfall";

    // BuffDefinitions rows verified in data/client.db:
    // 1007 = death_walk_display_buff (Id2=''), 921 = harbinger_action_speed_aura (Id2='').
    public const ushort DeathWalkBuffRow = 1007;
    public const ushort ArcaneWakeBuffRow = 921;

    public static bool IsItemWalkOrUtilityTriggerEffect(string? effectId) =>
        effectId is ViolentPaceEffect or DeathWalkEffect or ArcaneWakeEffect
            or UnseenStrikeEffect or ShieldShatterEffect or TriggeredStarfallEffect;

    sealed class ItemWalkState(Player player, double now)
    {
        public readonly PlayerWalk Walk = player.Walk;
        public readonly int Epoch = player.ProjectileEpoch;
        public (double Moving, int Teleports) Observed = player.Walk.ObserveTravel(now);
        public double Accrued;
        public double NextUnseenAt;

        public bool Matches(Player owner) => ReferenceEquals(owner.Walk, Walk) && owner.ProjectileEpoch == Epoch;
    }

    static readonly RuleTable<Player, ItemWalkState> ItemWalkStates = new();

    static void TickItemWalkTriggersLocked(Player player, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused
            || player.PlayerLife == 0 || InTown(player))
        {
            if (ItemWalkStates.TryGetValue(player, out _))
            {
                ItemWalkStates.Remove(player);
                player.Area?.Buffs.Clear(player.Id, DeathWalkBuffRow, player.Id);
            }
            return;
        }

        var skills = SkillsFor(player);
        bool hasDeathWalk = false, hasViolentPace = false, hasUnseen = false;
        foreach (var source in GemSkillEffects(player))
        {
            switch (skills.EffectId(source.Effect))
            {
                case DeathWalkEffect: hasDeathWalk = true; break;
                case ViolentPaceEffect: hasViolentPace = true; break;
                case UnseenStrikeEffect: hasUnseen = true; break;
            }
        }

        if (!hasDeathWalk)
            player.Area.Buffs.Clear(player.Id, DeathWalkBuffRow, player.Id);
        else
            player.Area.Buffs.Keep(player.Id, new(DeathWalkBuffRow, player.Id));

        if (!hasDeathWalk && !hasViolentPace && !hasUnseen)
        {
            ItemWalkStates.Remove(player);
            return;
        }

        if (!ItemWalkStates.TryGetValue(player, out var state) || !state.Matches(player))
        {
            state = new ItemWalkState(player, now) { NextUnseenAt = now };
            ItemWalkStates.AddOrUpdate(player, state);
            return;
        }

        if (hasDeathWalk || hasViolentPace)
        {
            var obs = state.Walk.ObserveTravel(now);
            state.Accrued = obs.Teleports != state.Observed.Teleports ? 0
                : state.Accrued + Math.Max(0, obs.Moving - state.Observed.Moving);
            state.Observed = obs;
            if (state.Accrued >= 0.45)
            {
                state.Accrued %= 0.45;
                StepItemWalkTriggersLocked(player, now);
            }
        }

        if (hasUnseen && now >= state.NextUnseenAt)
        {
            state.NextUnseenAt = now + 0.5;
            TriggerUnseenStrikeWhilePhasingLocked(player, now);
        }
    }

    // S-418 (ViolentPace) & S-426 (DeathWalk): executes one walking footstep pulse for equipped walk-trigger skills.
    internal static int StepItemWalkTriggersLocked(Player player, double now)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
            || player.Paused || player.PlayerLife == 0 || InTown(player))
            return 0;

        var skills = SkillsFor(player);
        var origin = player.Walk.Position(now);
        int triggered = 0;
        foreach (var source in GemSkillEffects(player))
        {
            if (skills.EffectId(source.Effect) is not { } effectId) continue;
            if (effectId == ViolentPaceEffect)
            {
                var gem = SupportedSkill(player, source.Id);
                if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;
                if (ExecuteItemSpellBurstLocked(player, source.Id, gem, effectId, origin, now,
                        extraFireFlat: 0, baseRadius: 18))
                    triggered++;
            }
            else if (effectId == DeathWalkEffect)
            {
                var gem = SupportedSkill(player, source.Id);
                if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null) continue;
                if (ExecuteDeathWalkStepLocked(player, source.Id, gem, origin, now))
                    triggered++;
            }
        }
        return triggered;
    }

    static bool ExecuteDeathWalkStepLocked(Player player, ushort skillId, SupportedGem gem, (int X, int Y) origin, double now)
    {
        var playerStats = CharacterPlayerStats(player);
        int radius = SkillRadius(player, 24, gem.Stats, spell: true, gem.Effect, playerStats);
        uint bestId = 0;
        SpawnedMonster? bestCorpse = null;
        double bestDist = double.MaxValue;
        foreach (var (id, monster) in player.Area.Monsters)
        {
            if (!IsCorpse(monster) || monster.Ailments.Shattered || monster.CorpseConsumed) continue;
            double d = Dist(origin, monster.Walk.Position(now));
            if (d <= radius && d < bestDist)
            {
                bestDist = d;
                bestId = id;
                bestCorpse = monster;
            }
        }
        if (bestCorpse is null) return false;

        int lifePct = Math.Max(1, gem.Stats.GetValueOrDefault(Stat.CorpseExplosionMonsterLifePct, 5));
        int fireFlat = (int)Math.Clamp((long)bestCorpse.MaxLife * lifePct / 100L, 1L, int.MaxValue);
        var corpseAt = bestCorpse.Walk.Position(now);
        using (ProjectileMutation(player, advance: false))
        {
            var session = ProjectilesFor(player);
            if (!session.Active) return false;
            session.ConsumeSpellCorpse(bestId, bestCorpse, now);
        }
        return ExecuteItemSpellBurstLocked(player, skillId, gem, DeathWalkEffect, corpseAt, now,
            extraFireFlat: fireFlat, baseRadius: 22);
    }

    static int TriggerUnseenStrikeWhilePhasingLocked(Player player, double now) => 0;
}
