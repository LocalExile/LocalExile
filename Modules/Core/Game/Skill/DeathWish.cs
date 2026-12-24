using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string DeathWishEffect = "DeathWish";
    // BuffDefinitions rows verified in data/client.db:
    // 1627 = death_wish (minion buff: attack/cast/movement speed +40%),
    // 1629 = death_wish_display_stages (player stack counter, ShowCount=1).
    public const ushort DeathWishMinionBuffRow = 1627;
    public const ushort DeathWishStagesBuffRow = 1629;

    static bool IsDeathWish(string? effect) => effect == DeathWishEffect;

    sealed class DeathWishChannel(SupportedGem source, ushort skill, int action, int generation, int epoch,
        int interruption, ushort sequence, double startedAt)
    {
        public readonly SupportedGem Source = source;
        public readonly ushort Skill = skill, Sequence = sequence;
        public readonly int Action = action, Generation = generation, Epoch = epoch, Interruption = interruption;
        public readonly double StartedAt = startedAt;
        public readonly int Maximum = Math.Max(1, source.Stats.GetValueOrDefault(Stat.DeathWishMaxStages));
        public readonly List<uint> MarkedMinions = [];
        public readonly HashSet<uint> MarkedSet = [];
        public int Stages;
    }

    static readonly RuleTable<Player, DeathWishChannel> DeathWishChannels = new();

    static void BeginDeathWish(Player player, SupportedGem source, ushort skill, int action, int generation, ushort sequence)
    {
        DeathWishChannels.AddOrUpdate(player, new(source, skill, action, generation, player.ProjectileEpoch,
            player.ActionInterruptionGeneration, sequence, AreaTime(player)));
    }

    static bool DeathWishCurrent(Player player, DeathWishChannel channel) =>
        channel.Skill == player.ChannelSkill && channel.Generation == player.ChannelGeneration
            && channel.Action == player.ActionCount && channel.Interruption == player.ActionInterruptionGeneration;

    static (int Attack, int Cast, int Move) DeathWishMinionSpeeds(Player player, uint id)
    {
        if (!DeathWishChannels.TryGetValue(player, out var channel) || channel.Epoch != player.ProjectileEpoch
            || !DeathWishCurrent(player, channel) || !channel.MarkedSet.Contains(id)) return default;
        var stats = channel.Source.Stats;
        return (stats.GetValueOrDefault(Stat.DeathWishAttackSpeedPlusPct),
            stats.GetValueOrDefault(Stat.DeathWishCastSpeedPlusPct),
            stats.GetValueOrDefault(Stat.DeathWishMovementSpeedPlusPct));
    }

    static bool SelectNextDeathWishMinionLocked(Player player, DeathWishChannel channel, double now)
    {
        if (channel.Stages >= channel.Maximum) return false;
        var origin = player.Walk.Position(now);
        SpawnedMonster? best = null;
        double bestDist = double.PositiveInfinity;
        foreach (var (id, m) in player.Area.Monsters)
        {
            if (channel.MarkedSet.Contains(id)) continue;
            if (m is not { Dead: false, Life: > 0, Invulnerable: false, WorldHidden: false }) continue;
            var fighter = OwnedFighter(player, id);
            if (fighter is null || !ReferenceEquals(fighter.Monster, m) || !GolemCurrent(player, fighter)) continue;
            double d = Dist(origin, m.Walk.Position(now));
            if (d < bestDist)
            {
                bestDist = d;
                best = m;
            }
        }
        if (best is null) return false;

        channel.MarkedMinions.Add(best.ObjectId);
        channel.MarkedSet.Add(best.ObjectId);
        channel.Stages++;
        player.Area.Buffs.Set(best.ObjectId, new(DeathWishMinionBuffRow, player.Id, channel.Skill));
        player.Area.Buffs.Set(player.Id, new(DeathWishStagesBuffRow, player.Id, channel.Skill,
            Stacks: (ushort)Math.Clamp(channel.Stages, 1, ushort.MaxValue)));
        return true;
    }

    static async Task TickDeathWish(Player player, DeathWishChannel channel, double now, bool prepaid, LyciaChannel? lycia)
    {
        uint mana = 0, life = 0;
        bool stopped;
        lock (LevelUpdatesFor(player).Gate)
        {
            if (!DeathWishCurrent(player, channel)) return;
            stopped = !prepaid && !PayMana(player, channel.Skill, out mana, out life, 100,
                useSpell: false, triggered: true, channelSeconds: now - channel.StartedAt, upfront: false);
            if (stopped)
            {
                ReleaseDeathWishLocked(player, now, lycia);
                AbortStartedChannel(player, channel.Generation);
                if (player.Connection.LockstepClient) player.LockstepSkill.Clear();
            }
            else
            {
                SelectNextDeathWishMinionLocked(player, channel, now);
            }
        }
        if (stopped)
        {
            await SendPlayerMana(player, "Death Wish channel stopped");
            if (player.Connection.LockstepClient)
                await SendWorldRecord(player, player.Id, ChannelFinishedRecord(player, channel.Sequence, null),
                    $"0x01ae Death Wish 0x{channel.Sequence:x4} ended");
        }
        else if (mana > 0 || life > 0)
        {
            await SendSkillCost(player, life, $"Death Wish channel cost {mana} mana, {life} life");
        }
    }

    internal static void RetireDeathWishLocked(Player player, int generation)
    {
        if (!DeathWishChannels.TryGetValue(player, out var channel) || channel.Generation != generation) return;
        DeathWishChannels.Remove(player);
        ClearDeathWishBuffsLocked(player, channel);
    }

    static void ClearDeathWishBuffsLocked(Player player, DeathWishChannel channel)
    {
        if (player.Area is null) return;
        foreach (uint minionId in channel.MarkedMinions)
            player.Area.Buffs.Clear(minionId, DeathWishMinionBuffRow, player.Id);
        player.Area.Buffs.Clear(player.Id, DeathWishStagesBuffRow, player.Id);
    }

    static void ReleaseDeathWishLocked(Player player, double now, LyciaChannel? lycia)
    {
        if (!DeathWishChannels.TryGetValue(player, out var channel) || channel.Generation != player.ChannelGeneration)
            return;
        DeathWishChannels.Remove(player);
        ClearDeathWishBuffsLocked(player, channel);
        if (player.PlayerLife == 0 || channel.MarkedMinions.Count == 0
            || !DeathWishCurrent(player, channel) || PlayerActionBlocked(player, now, now))
            return;

        double pact = lycia?.Generation == channel.Generation ? lycia.Pact.DamageMore : 1;
        double focus = FocusedChannelMore(now - channel.StartedAt,
            channel.Source.Stats.GetValueOrDefault(Stat.SupportFocusChannelDamagePlusPctFinalPerSecondChannellingUpTo60Pct));
        DetonateDeathWishMinionsLocked(player, channel.Skill, channel.Source, [.. channel.MarkedMinions],
            channel.Stages, now, pact * focus);
    }

    /// <summary>Explodes the marked player minions for Death Wish (19% minion max life + spell fire base, scaled by stage).</summary>
    internal static int DetonateDeathWishMinionsLocked(Player player, ushort skillId, SupportedGem source,
        IReadOnlyList<uint> minionIds, int stages, double now, double extraMore = 1)
    {
        if (minionIds.Count == 0 || player.Area is null) return 0;
        var session = ProjectilesFor(player);
        if (!session.Active) return 0;

        int perStagePct = source.Stats.GetValueOrDefault(Stat.DeathWishHitAndAilmentDamagePlusPctFinalPerStage);
        double stageMore = Math.Max(0, 1 + Math.Max(0, stages) * perStagePct / 100d) * extraMore;
        var playerStats = CharacterPlayerStats(player);
        int radius = SkillRadius(player, 24, source.Stats, spell: true, source.Effect, playerStats);

        // Build base spell fire hit packet (444..666 at level 20, scaled by stageMore).
        int minFire = source.Stats.GetValueOrDefault(Stat.SpellMinimumBaseFireDamage);
        int maxFire = source.Stats.GetValueOrDefault(Stat.SpellMaximumBaseFireDamage);
        var combined = MergeSkillStats(playerStats, source.Stats);
        int Get(uint stat) => GolemStat(combined, stat);
        var conversion = DamageStats.Conversion(combined, Stats, attack: null);
        var modifiers = source.Supports.SelectMany(s => s.Stats)
            .Where(s => player.PlayerLife == 0 || s.Key != Stat.CastOnDeathDamagePlusPctFinalWhileDead)
            .Select(s => (s.Key, s.Value)).ToList();
        var types = Supports.Of(source.Effect)?.Types.ToHashSet() ?? [];
        var spellBase = DamagePacket.Of(DamageType.Fire, minFire, maxFire);
        var spellPacket = maxFire > 0
            ? new SkillDamageContext(SkillHitKind.Spell, playerStats).Hit(
                PlayerHitDamage.Resolve(spellBase, Get, conversion,
                    spell: true, area: true, projectile: false, supportModifiers: modifiers, skillTypes: types)).Scale(stageMore)
            : DamagePacket.Empty;

        var rng = AreaRng(player);
        var hitRolls = HitRollsFor(playerStats).ForSkill(source.Stats.GetValueOrDefault, spell: true, elementalSkill: true, area: true);
        var mods = HitResistMods(playerStats, source.Stats);
        var penetration = Penetration.Of(playerStats, Stats, attack: false, source.Stats);
        var criticalRoll = CaptureSkillCriticalRoll(player, skillId);
        var ignite = WithOverheat(player, skillId, WithIgniteSpread(
            IgniteWithTargetCondition(AilmentPanelStats.Ignite(new("spell", Spell: true), spellBase, conversion, Get, additionalIncreased: 0),
                new("spell", Spell: true), spellBase, conversion, Get, Get, 0, player: player),
            playerStats, source.Stats, spell: true, "spell")).ScaleDamage(stageMore);
        int critChance = SupportedCriticalChanceFor(player, source, release: false, extraIncrease: 0,
            weaponCritical: null, extraBaseCrit: 0, caster: playerStats);
        int baseCritMult = SupportedCriticalMultiplier(player, source, null, playerStats);

        int detonated = 0;
        foreach (uint minionId in minionIds)
        {
            var fighter = OwnedFighter(player, minionId);
            if (fighter is null || !GolemCurrent(player, fighter)) continue;
            var minion = fighter.Monster;
            if (minion.Dead || minion.Life == 0) continue;

            var at = minion.Walk.Position(now);
            uint minionLife = minion.MaxLife;
            GolemDieLocked(player, fighter, now, ownerConsumed: true);   // the owner's own skill, not a kill
            detonated++;

            // 1. Secondary minion-life Fire explosion (19% of minion max life scaled by stageMore).
            if (minionLife > 0)
                session.ApplyCorpseExplosion(skillId, minionLife, at, radius, now, more: stageMore, minionExplosion: true);

            // 2. Spell base Fire damage component around the exploded minion.
            if (!spellPacket.IsZero)
            {
                foreach (var (id, monster) in player.Area.MonstersNear(at, radius).ToArray())
                {
                    if (monster is not { Hostile: true, Dead: false, Life: > 0, Invulnerable: false, Asleep: false, OwnerId: null }
                        || MonsterAsleep(player, id) || Dist(monster.Walk.Position(now), at) > radius
                        || !MonsterPresent(player, id, monster))
                        continue;
                    // Rolled before the hit is applied: a stun can give that same hit Culling Strike.
                    StunHit stun = default;
                    if (ApplyItemHitLocked(player, id, monster, now, playerStats, source, false, critChance,
                        baseCritMult, criticalRoll, hitRolls, spellPacket, mods, penetration, rng, out int damage,
                        out bool critical, out _, out _, out _, beforeHit: (cull, amount, parts, crit) =>
                        {
                            stun = ItemSkillStun(player, source, monster, amount, parts, false, crit, playerStats);
                            return StunCullsLocked(ref stun, cull, monster, playerStats, source.Stats, now, rng);
                        }) is not { } accepted)
                        continue;
                    if (damage > 0 && !accepted.StageStarts && ignite.Max > 0)
                        foreach (var packet in IgniteOnHitLocked(player, id, monster, ignite, critical, now) ?? [])
                            player.Minions.OutputQueue.Add(new(packet, "Death Wish ignite", id, monster));
                    if (accepted.StageStarts)
                    {
                        CommitProjectileBossStage(session, id, monster, session.Runtime.Now);
                        accepted = accepted with { StageStarts = false };
                    }
                    ArcaneSurgeOnSpellHitLocked(player, playerStats, monster);
                    CommitAcceptedHitLocked(player, id, monster, accepted, damage, now, "Death Wish", playerKill: true,
                        skill: source.Stats, stun: stun);
                }
            }
        }
        return detonated;
    }
}
