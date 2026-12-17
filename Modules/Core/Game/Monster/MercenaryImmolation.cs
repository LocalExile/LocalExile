using System.Diagnostics;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    internal const int MercenaryImmolationEffect = 9575;

    sealed class MercenaryImmolation(uint owner, SpawnedMonster source, MonsterAttack first, ushort sequence)
    {
        public readonly uint Owner = owner;
        public readonly SpawnedMonster Source = source;
        public MonsterAttack Attack = first;
        public ushort Sequence = sequence, Charges;
        public double Expires;
        public bool BurstPending;
    }

    static readonly RuleTable<GameArea, List<MercenaryImmolation>> MercenaryImmolationByArea = new();

    static void ChargeMercenaryImmolation(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        double now, ushort sequence = MonsterActionSequence)
    {
        // The explosion is an area attack with the same skill identity, but cannot charge itself.
        if (attack.Effect != MercenaryImmolationEffect || attack.AreaRadius > 0 || !source.CanFight(player)
            || !source.Hostile || !MonsterPresent(player, id, source) || MonsterDamageSuppressed(source, now))
            return;
        var stats = GolemData.Skill(SkillsFor(player), MercenaryImmolationEffect, source.Level).Stats;
        double time = SkillDurationModifiers.Seconds(stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            key => source.Effects[key], stats.GetValueOrDefault);
        if (time <= 0) return;

        var marks = MercenaryImmolationByArea.GetOrCreateValue(player.Area);
        var mark = marks.FirstOrDefault(m => ReferenceEquals(m.Source, source) && !m.BurstPending && m.Expires > now);
        if (mark is null)
        {
            mark = new(id, source, attack, sequence);
            marks.Add(mark);
        }
        mark.Charges++;
        Debug.Assert(mark.Charges <= InfernalBlowChargeLimit);
        if (mark.Charges == InfernalBlowChargeLimit)
        {
            // Expiry uses the strike that started the mark. A full mark uses the strike that filled it and bursts on the
            // next tick regardless of any lag between the projectile clock (`now`) and the area clock.
            mark.Attack = attack;
            mark.Sequence = sequence;
            mark.BurstPending = true;
            mark.Expires = double.NegativeInfinity;
            player.Area.Buffs.Clear(id, InfernalBlowDebuffRow, id);
        }
        else
        {
            mark.Expires = now + time;
            player.Area.Buffs.Set(id, new(InfernalBlowDebuffRow, id,
                Values: [0u], U68: Buff.Seconds(time), Stacks: mark.Charges));
        }
    }

    static async Task TickMercenaryImmolation(Player player)
    {
        var area = player.Area;
        if (!MercenaryImmolationByArea.TryGetValue(area, out var marks) || marks.Count == 0) return;
        List<(MercenaryImmolation Mark, (int X, int Y) At)> explode = [];
        await SendWorldBatch(player, [], _ =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused
                || !ReferenceEquals(area, player.Area)) return null;
            double now = AreaTime(player);
            foreach (var mark in marks.ToArray())
            {
                bool present = MonsterPresent(player, mark.Owner, mark.Source);
                if (present && !mark.BurstPending && mark.Expires > now) continue;
                marks.Remove(mark);
                if (!marks.Any(other => other.Owner == mark.Owner && !other.BurstPending && other.Expires > now))
                    area.Buffs.Clear(mark.Owner, InfernalBlowDebuffRow, mark.Owner);
                if (present) explode.Add((mark, mark.Source.Walk.Position(now)));
            }
            return null;
        });
        if (explode.Count == 0) return;
        var peers = AreaPlayers(player).ToArray();
        foreach (var (mark, at) in explode)
        {
            var stats = GolemData.Skill(SkillsFor(player), MercenaryImmolationEffect, mark.Source.Level).Stats;
            int Get(uint key) => stats.GetValueOrDefault(key);
            double radius = SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: false)
                * mark.Source.Effects.AreaScaleFactor;
            double scale = Get(Stat.InfernalBlowExplosionDamagePctOfTotalPerStack) * mark.Charges / 100d;
            if (radius <= 0 || scale <= 0) continue;
            var blast = mark.Attack with { Ranged = true, AreaRadius = radius, Damage = mark.Attack.Damage.Scale(scale) };
            await SpawnMonsterAreaEffect(player, area, mark.Owner, mark.Source, at, InfernalBlowChargeArt, radius, 2);
            await Task.WhenAll(peers.Select(peer => MonsterPeerAreaHit(peer, area, mark.Owner, mark.Source,
                blast, at, radius, mark.Sequence, current: () => MonsterPresent(peer, mark.Owner, mark.Source))));
        }
    }

    static void RemoveMercenaryImmolationOnUnload()
    {
        foreach (var (area, marks) in MercenaryImmolationByArea)
        {
            void Remove(GameArea world)
            {
                foreach (uint owner in marks.Select(mark => mark.Owner).Distinct())
                    world.Buffs.Clear(owner, InfernalBlowDebuffRow, owner);
                marks.Clear();
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
    }
}
