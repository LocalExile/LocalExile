using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string DarktongueKissEffect = "DarktongueKiss";
    // BuffDefinitions row 915 (darktongue_kiss, Name="Darktongue's Kiss", Stats=['base_chaos_damage_taken_per_minute']).
    public const ushort DarktongueKissBuffRow = 915;

    static readonly RuleTable<GameArea, Dictionary<uint, AreaChaosDot>> DarktongueKissDots = new();

    static bool HasDarktongueKissDamage(GameArea area) =>
        DarktongueKissDots.TryGetValue(area, out var dots) && dots.Count > 0;

    static MonsterContagion.Cast? DarktongueKissCast(Player player, ushort skillId, int effect, SupportedGem gem)
    {
        var own = gem.Stats;
        var playerStats = CharacterPlayerStats(player);
        var merged = MergeSkillStats(playerStats, own);
        int Get(uint k) => merged.GetValueOrDefault(k);
        int Own(uint k) => own.GetValueOrDefault(k);
        int Player(uint k) => playerStats.GetValueOrDefault(k);

        double perSecond = Get(Stat.BaseChaosDamageToDealPerMinute) / 60.0;
        if (!(perSecond > 0) || DamageStats.ProhibitedOverTime(DamageType.Chaos, Get)) return null;
        double increased = DamageStats.GlobalDamageIncrease(Get) + DamageStats.SpellIncrease(Get)
            + Get(Stat.AreaDamagePlusPct) + Get(Stat.ChaosDamagePlusPct)
            + Get(Stat.DamageOverTimePlusPct) + Get(Stat.ChaosDamageOverTimePlusPct)
            + Get(Stat.DamageOverTimePlusPctWithSpells);
        double more = ChaosAreaDotSupportMore.Aggregate(1.0, (m, name) => m * Math.Max(0, 1 + Own(name) / 100.0));
        double multiplier = 1 + ((double)Get(Stat.DotMultiplierPlus) + Get(Stat.ChaosDotMultiplierPlus)
            + Get(Stat.DamageOverTimeMultiplierPlusWithSpells)) / 100.0;
        double dps = perSecond * Math.Max(0, 1 + increased / 100.0) * more * Math.Max(0, multiplier)
            * Game.SupportedDotMore(DamageType.Chaos, Get);
        double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Player, Own);
        if (seconds <= 0) return null;
        int radius = SkillRadius(player, own, spell: true, effect);
        return new(dps, seconds, radius, 1, skillId, Caster: player)
        {
            Loot = KillLootSupport.Read(own),
        };
    }

    static void TriggerDarktongueKiss(Player player, ushort sourceSkill, (int X, int Y) aim, uint target, Func<bool> current)
    {
        int effect = SkillsFor(player).EffectRow(DarktongueKissEffect);
        if (effect < 0) return;

        using var mutation = ProjectileMutation(player, advance: false);
        if (!current() || !CurrentGameWork || player.Closed || player.LeavingArea || player.Paused
            || player.PendingTransfer is not null || player.PlayerLife == 0 || InTown(player)) return;
        var session = ProjectilesFor(player);
        if (!session.Active) return;

        var source = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Active && s.Id != sourceSkill
            && s.WornGrant is { EffectId: DarktongueKissEffect } grant && !IsInactive(player, grant.Host));
        if (source is null) return;
        var gem = SupportedSkill(player, source.Id);
        int chance = gem.Stats.GetValueOrDefault(Stat.CastWhenCastCursePct);
        if (chance <= 0 || GemSkillInstanceDisabled(player, gem.Effect, source.Id, triggered: true) is not null)
            return;

        double now = ProjectileWorldTime(player);
        var aimed = player.Area.Monsters.GetValueOrDefault(target);
        if (aimed is { Hostile: true, Dead: false, Life: > 0 })
            aim = aimed.Walk.Position(now);

        if (!RandomRolls.Chance(chance, 100, AreaRng(player))) return;

        var cooldown = CooldownForSkill(player, source.Id);
        if (cooldown is not null)
        {
            if (!TryBeginCooldownUseCore(player, gem.Effect, cooldown, instant: true, () => { }, out var ticket,
                    null, true, null, source.Id, null, reserveAttack: false, triggered: true, advanceProjectiles: false,
                    cooldownAt: now)
                || ticket?.TryExecute(player, gem.Effect) != true) return;
            CommitItemTrigger(player, source.Id, ticket);
            if (ticket.Paid is { } paid && (paid.Mana > 0 || paid.Life > 0))
                session.Enqueue(() => SendSkillCost(player, paid.Life, "Darktongue's Kiss cost"));
        }
        else if (!PayMana(player, source.Id, out uint mana, out uint life, 100, triggered: true))
        {
            return;
        }
        else if (mana > 0 || life > 0)
        {
            session.Enqueue(() => SendSkillCost(player, life, "Darktongue's Kiss cost"));
        }

        if (DarktongueKissCast(player, source.Id, gem.Effect, gem) is not { } cast) return;
        ApplyDarktongueKissLocked(player, aim, cast, now);

        var action = InstanceProtocol.InstantAction(player.Id, source.Id, aim.X, aim.Y,
            sequence: player.Connection.LockstepClient ? NextLockstepSequence(player) : (ushort)0xffff,
            flags: player.Connection.LockstepClient ? (ushort)0x101 : (ushort)0, triggered: true);
        PublishItemTrigger(player, session, action, "0x01ce Darktongue's Kiss triggered on curse cast");
    }

    internal static int ApplyDarktongueKissLocked(Player player, (int X, int Y) centre, MonsterContagion.Cast cast, double now)
    {
        if (cast.DamagePerSecond <= 0 || cast.Seconds <= 0) return 0;
        var dots = DarktongueKissDots.GetOrCreateValue(player.Area);
        int affected = 0;
        foreach (var (id, target) in player.Area.MonstersNear(centre, cast.Radius))
        {
            if (!target.Hostile || target.Dead || target.Life == 0 || target.OwnerId is not null
                || target.Invulnerable || target.WorldHidden || target.Effects[Stat.BaseCannotBeDamaged] != 0
                || ArenaHazards.Untargetable(player, target))
                continue;
            if (Dist(target.Walk.Position(now), centre) > cast.Radius) continue;
            if (!dots.TryGetValue(id, out var entry) || !ReferenceEquals(entry.Monster, target))
                dots[id] = entry = new(target, new());
            var dot = entry.Damage;
            var previous = dot.ApplicationAt(now)?.Cast;
            dot.Apply(now, cast, trackContagion: false, target.RecipientDebuffRate);
            if (dot.Buff is null || !ReferenceEquals(previous, dot.ApplicationAt(now)?.Cast))
                PresentDarktongueKissDamage(player, id, dot, now);
            affected++;
        }
        return affected;
    }

    static void PresentDarktongueKissDamage(Player player, uint id, MonsterContagion dot, double now)
    {
        if (dot.ApplicationAt(now) is not { } active)
        {
            EndDot(player, id, ref dot.Buff, dot.BuffSource);
            return;
        }
        ShowDot(player, id, ref dot.Buff, ref dot.BuffSource, new(DarktongueKissBuffRow, active.Cast.Caster?.Id ?? 0,
            active.Cast.SkillId, U68: Buff.Seconds(dot.Until - now)));
    }

    static void RetimeDarktongueKissDamage(GameArea area, uint id, SpawnedMonster monster, double now, double oldRate, double rate)
    {
        if (DarktongueKissDots.TryGetValue(area, out var dots) && dots.TryGetValue(id, out var state) && state.Monster == monster)
            state.Damage.RetimeExpiry(now, oldRate, rate);
    }
}
