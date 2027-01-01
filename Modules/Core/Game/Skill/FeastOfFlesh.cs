using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    public const string FeastOfFleshEffect = "FeastOfFlesh";
    public const int FeastOfFleshIntervalMs = 5_000;
    public const int FeastOfFleshBaseRadius = 60;

    sealed class FeastOfFleshTimer(uint host)
    {
        public readonly uint Host = host;
    }

    static readonly RuleTable<PlayerUpdatesState, FeastOfFleshTimer> FeastOfFleshTimers = new();

    static void ReconcileFeastOfFleshLocked(Player player)
    {
        if (player.PlayerUpdatesState is not PlayerUpdatesState updates || !PlayerUpdatesCurrent(player, updates)) return;
        foreach (var source in PlayerSkillSourcesLocked(player))
        {
            if (!source.Active || source.WornGrant is not { } grant || grant.EffectId != FeastOfFleshEffect
                || IsInactive(player, grant.Host))
                continue;
            if (FeastOfFleshTimers.TryGetValue(updates, out var running) && running.Host == grant.Host) return;
            var timer = new FeastOfFleshTimer(grant.Host);
            FeastOfFleshTimers.AddOrUpdate(updates, timer);
            EveryAsPlayer(player, FeastOfFleshIntervalMs,
                () => PlayerUpdatesCurrent(player, updates)
                    && FeastOfFleshTimers.TryGetValue(updates, out var current) && current == timer,
                p => TriggerFeastOfFlesh(p, updates, timer));
            return;
        }
        FeastOfFleshTimers.Remove(updates);
    }

    static async Task TriggerFeastOfFlesh(Player player, PlayerUpdatesState updates, FeastOfFleshTimer timer)
    {
        if (!PlayerUpdatesCurrent(player, updates)
            || !FeastOfFleshTimers.TryGetValue(updates, out var current) || current != timer)
            return;
        await ExecuteFeastOfFleshPulse(player, timer.Host);
    }

    /// <summary>Executes one Feast of Flesh pulse, consuming up to <c>number_of_corpses_to_consume</c> nearby corpses
    /// and restoring Life, Mana, and Energy Shield per consumed corpse.</summary>
    public static async Task<int> ExecuteFeastOfFleshPulse(Player player, uint? requiredHost = null)
    {
        int consumed = 0;
        bool lifeChanged = false, manaChanged = false, shieldChanged = false;
        using (ProjectileMutation(player, advance: false))
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PendingTransfer is not null
                || player.Paused || player.PlayerLife == 0 || InTown(player))
                return 0;

            var source = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active
                && s.WornGrant is { } grant && grant.EffectId == FeastOfFleshEffect
                && !IsInactive(player, grant.Host)
                && (requiredHost is null || grant.Host == requiredHost.Value));
            if (source is null) return 0;

            var gem = SupportedSkill(player, source.Id);
            if (GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null)
                return 0;

            var session = ProjectilesFor(player);
            if (!session.Active) return 0;

            double now = AreaTime(player);
            var origin = player.Walk.Position(now);
            var playerStats = CharacterPlayerStats(player);
            int maxCorpses = Math.Max(1, gem.Stats.GetValueOrDefault(Stat.NumberOfCorpsesToConsume, 10));
            int radius = SkillRadius(player, FeastOfFleshBaseRadius, gem.Stats, spell: true, gem.Effect, playerStats);

            consumed = ConsumeFeastCorpsesLocked(player, session, origin, now, radius, maxCorpses);
            if (consumed == 0) return 0;

            long lifeGain = (long)consumed * gem.Stats.GetValueOrDefault(Stat.FeastOfFleshGainXLifePerCorpseConsumed);
            long manaGain = (long)consumed * gem.Stats.GetValueOrDefault(Stat.FeastOfFleshGainXManaPerCorpseConsumed);
            long shieldGain = (long)consumed * gem.Stats.GetValueOrDefault(Stat.FeastOfFleshGainXEnergyShieldPerCorpseConsumed);

            if (lifeGain > 0 && playerStats.GetValueOrDefault(Stat.CannotRecoverLife) == 0
                && !LifeRecovery.NonLeechBlocked(playerStats.GetValueOrDefault))
            {
                double carry = 0;
                // RecoverLife commits the gain itself when a mod observes recovery: compare with life before the call.
                uint lifeBefore = player.PlayerLife;
                uint nextLife = Math.Min(LifeCap(player), PetrifiedBlood.RecoverLife(player, player.PlayerLife, lifeGain, ref carry,
                    ceilingPct: PetrifiedBlood.RecoveryCeilingPct(playerStats)));
                if (nextLife > lifeBefore)
                {
                    player.PlayerLife = nextLife;
                    lifeChanged = true;
                }
            }
            if (manaGain > 0 && !ManaRecoveryBlocked(player, now))
            {
                uint manaCap = (uint)Math.Max(0, player.Pools.Mana - ReservedMana(player));
                uint nextMana = (uint)Math.Min(manaCap, (long)player.PlayerMana + manaGain);
                if (nextMana > player.PlayerMana)
                {
                    player.PlayerMana = nextMana;
                    manaChanged = true;
                }
            }
            if (shieldGain > 0)
            {
                uint beforeEs = player.EnergyShield.Current;
                player.EnergyShield.Recover((uint)Math.Min(uint.MaxValue, shieldGain), EnergyShieldGainCeiling(player));
                shieldChanged = player.EnergyShield.Current != beforeEs;
            }

            var action = InstanceProtocol.InstantAction(player.Id, source.Id, origin.X, origin.Y,
                sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
                flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
            session.Enqueue(() => SendWorldRecord(player, player.Id, action,
                $"0x01ce FeastOfFlesh consumed {consumed} corpse(s)"));
        }

        if (lifeChanged)
            await SendWorldRecord(player, player.Id, PlayerLifeUpdate(player), "life after Feast of Flesh");
        if (manaChanged)
            await SendPlayerMana(player, "mana after Feast of Flesh");
        if (shieldChanged)
            await SendPlayerEnergyShield(player);
        return consumed;
    }

    public static int ConsumeFeastCorpsesLocked(Player player, ProjectileSession session, (int X, int Y) origin,
        double now, int radius, int count)
    {
        var candidates = new List<(uint Id, SpawnedMonster Monster, double Distance)>();
        foreach (var (id, monster) in player.Area.Monsters)
        {
            if (!IsCorpse(monster) || monster.Ailments.Shattered || monster.CorpseConsumed) continue;
            double distance = Dist(origin, monster.Walk.Position(now));
            if (distance <= radius) candidates.Add((id, monster, distance));
        }
        candidates.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        int consumed = 0;
        for (int i = 0; i < Math.Min(count, candidates.Count); i++)
        {
            var (id, corpse, _) = candidates[i];
            if (corpse.CorpseConsumed) continue;
            session.ConsumeSpellCorpse(id, corpse, now);
            consumed++;
        }
        return consumed;
    }
}
