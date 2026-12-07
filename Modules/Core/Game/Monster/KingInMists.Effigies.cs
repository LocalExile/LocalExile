using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

public static partial class KingInMists
{
    const string TreantEffigy = "Metadata/Monsters/LeagueAzmeri/VoodooKingBoss/VoodooKingBoss3DeathAuraEffigy";
    const double MiasmaRadius = 18, MiasmaDuration = 15, MiasmaFade = 0.6;
    static readonly Store<InstanceState, List<Miasma>> Miasmas = new();
    static readonly Store<Player, Miasma> PlayerMiasmas = new();
    const int ShadowPulseEffect = 7599;
    const ushort ShadowPulseSkill = 0x4000, ShadowSurgeRow = 2349, ShadowDamageRow = 2350;
    const double ShadowPulseInterval = 2, ShadowEffigyDuration = 18, ShadowPulseWindow = 0.2;
    const int ShadowMaximumStacks = 12;
    static readonly Store<InstanceState, List<ShadowEffigy>> ShadowEffigies = new();
    static readonly Store<Player, ShadowSurge> ShadowSurges = new();

    sealed record ShadowEffigy(uint Id, SpawnedMonster Owner, SpawnedMonster Actor, double Radius, int PerStack,
        double Expires)
    {
        public double LastPulse { get; set; } = double.NegativeInfinity;
        public double NextPulse { get; set; }
    }

    sealed class ShadowSurge(ShadowEffigy source)
    {
        public ShadowEffigy Source { get; } = source;
        public double LastPulse { get; set; } = double.NegativeInfinity;
        public int Stacks { get; set; }
    }

    static async Task SummonShadowEffigy(Player player, SpawnedMonster owner, (int X, int Y) origin)
    {
        if (Monsters.Find(DeathEffigy) is not { Supported: true } variety) return;
        var instance = player.Instance;
        var catalog = Game.SkillsFor(player);
        var pulse = BossKits.AttackFor(player, variety, owner.Level, ShadowPulseEffect, ShadowPulseSkill);
        if (catalog.FindByRow(ShadowPulseSkill, ShadowPulseEffect, owner.Level, pulse.SkillStats()) is not { } skill) return;
        var at = player.Layout.Near((origin.X + 6, origin.Y - 6));
        double radius = BossKits.AreaRadius(catalog, ShadowPulseEffect, owner.Level) ?? 20;
        int perStack = Math.Max(1, (int)Math.Round((owner.Attack?.Damage.AverageTotal ?? 1) * 0.04 * 60));
        double now = AreaTime(player);
        await SpawnMonster(player, variety, owner.Level, MonsterRarity.Normal, at.X, at.Y, log: false, alone: true,
            scripted: true, ownedSkills: [skill],
            ownedAdmission: () => ReferenceEquals(player.Instance, instance) && !player.LeavingArea && !owner.Dead && owner.Life > 0,
            owned: (id, actor) => ShadowEffigies.GetValue(instance, _ => []).Add(
                new(id, owner, actor, radius, perStack, now + ShadowEffigyDuration) { NextPulse = now + 1 }));
    }

    public static async Task TickShadowEffigies(Player player)
    {
        var instance = player.Instance;
        double now = AreaTime(player);
        ShadowEffigy? source = null;
        if (ShadowEffigies.TryGetValue(instance, out var effigies))
        {
            bool runner = IsMonsterRunner(player);
            var at = player.Walk.Position(now);
            double closest = double.PositiveInfinity;
            foreach (var effigy in effigies.ToArray())
            {
                if (now >= effigy.Expires || effigy.Owner.Dead || effigy.Owner.Life == 0
                    || effigy.Actor.Dead || effigy.Actor.Life == 0
                    || !player.Area.Monsters.TryGetValue(effigy.Id, out var current) || current != effigy.Actor)
                {
                    if (runner)
                    {
                        effigies.Remove(effigy);
                        player.Area.Monsters.Remove(effigy.Id);
                        instance.World.MonsterOrigins.TryRemove(effigy.Id, out _);
                        await SendWorldRemoval(player, effigy.Id);
                    }
                    continue;
                }

                var center = effigy.Actor.Walk.Position(now);
                if (runner && now >= effigy.NextPulse)
                {
                    effigy.NextPulse = now + ShadowPulseInterval;
                    ushort sequence = SequenceForAction(player, effigy.Actor, swing: false)!.Value;
                    if (await SendWorldRecord(player, effigy.Id,
                        () => InstanceProtocol.ActionStarted(effigy.Id, center.X, center.Y, center.X, center.Y,
                            ShadowPulseSkill, sequence, player.MonsterOrderFlags),
                        "King in the Mists effigy pulses Shadow Surge",
                        still: () => ReferenceEquals(player.Instance, instance) && !effigy.Actor.Dead && !effigy.Owner.Dead))
                        effigy.LastPulse = now;
                }
                double distance = Dist(at, center);
                if (player.PlayerLife > 0 && distance <= effigy.Radius && distance < closest)
                {
                    closest = distance;
                    source = effigy;
                }
            }
        }

        if (ShadowSurges.TryGetValue(player, out var mark) && !ReferenceEquals(mark.Source, source))
        {
            ShadowSurges.Remove(player);
            player.Area.Buffs.Clear(player.Id, ShadowSurgeRow, mark.Source.Id);
            await ReleasePlayerDebuff(player, mark);
            mark = null;
        }
        if (source is null || now - source.LastPulse > ShadowPulseWindow) return;
        mark ??= ShadowSurges.GetValue(player, _ => new(source));
        if (source.LastPulse <= mark.LastPulse) return;
        mark.LastPulse = source.LastPulse;
        if (mark.Stacks >= ShadowMaximumStacks) return;
        mark.Stacks++;
        player.Area.Buffs.Set(player.Id, new(ShadowSurgeRow, source.Id, Stacks: (ushort)mark.Stacks,
            List: [(uint)mark.Stacks], KeepInstance: true));
        await HoldPlayerDebuff(player, mark, ShadowDamageRow, source.Id, new Dictionary<uint, int>
        {
            [Stat.BasePhysicalDamageTakenPerMinute] = source.PerStack * mark.Stacks
        });
    }

    sealed record Miasma(uint Id, SpawnedMonster Owner, SpawnedMonster Effigy, IReadOnlyDictionary<uint, int> Damage,
        double Until)
    {
        public double? RemoveAt { get; set; }
    }

    static async Task SummonTreantEffigy(Player player, SpawnedMonster treant, (int X, int Y) origin)
    {
        if (Monsters.Find(TreantEffigy) is not { Supported: true, StateMachine: { } states } variety) return;
        var instance = player.Instance;
        var at = player.Layout.Near((origin.X + 6, origin.Y - 6));
        bool Current() => ReferenceEquals(player.Instance, instance) && !player.LeavingArea
            && !player.Closed && !treant.Dead && treant.Life > 0;
        int damage = Math.Max(1, (int)Math.Round((treant.Attack?.Damage.AverageTotal ?? 1) * 0.08 * 60));
        var stats = new Dictionary<uint, int>
        {
            [Stat.BaseColdDamageTakenPerMinute] = damage,
            [Stat.BaseChaosDamageTakenPerMinute] = damage
        };
        await SpawnMonster(player, variety, treant.Level, MonsterRarity.Normal, at.X, at.Y,
            log: false, alone: true, scripted: true, ownedAdmission: Current,
            shape: obj => obj with { StateMachine = states.Set("death_aura", 1) },
            owned: (id, effigy) => Miasmas.GetValue(instance, _ => []).Add(
                new(id, treant, effigy, stats, AreaTime(player) + MiasmaDuration)));
    }

    public static async Task TickTreantEffigies(Player player)
    {
        var instance = player.Instance;
        double now = AreaTime(player);
        Miasma? exposure = null;
        if (Miasmas.TryGetValue(instance, out var effigies))
        {
            bool runner = IsMonsterRunner(player);
            var at = player.Walk.Position(now);
            foreach (var miasma in effigies.ToArray())
            {
                if (miasma.RemoveAt is not null || now >= miasma.Until
                    || miasma.Owner.Dead || miasma.Owner.Life == 0 || miasma.Effigy.Dead || miasma.Effigy.Life == 0
                    || !player.Area.Monsters.TryGetValue(miasma.Id, out var current) || current != miasma.Effigy)
                {
                    if (runner) await CloseTreantEffigy(player, effigies, miasma, now);
                    continue;
                }
                if (player.PlayerLife > 0 && Dist(at, miasma.Effigy.Walk.Position(now)) <= MiasmaRadius)
                    exposure ??= miasma;
            }
        }

        if (PlayerMiasmas.TryGetValue(player, out var previous) && !ReferenceEquals(previous, exposure))
        {
            PlayerMiasmas.Remove(player);
            await ReleasePlayerDebuff(player, previous);
        }
        if (exposure is not null)
        {
            PlayerMiasmas.AddOrUpdate(player, exposure);
            await HoldPlayerDebuff(player, exposure, MysticMiasmaRow, exposure.Id, exposure.Damage);
        }
    }

    static async Task CloseTreantEffigy(Player player, List<Miasma> effigies, Miasma miasma, double now)
    {
        if (miasma.RemoveAt is not double remove)
        {
            miasma.RemoveAt = now + MiasmaFade;
            var effigy = miasma.Effigy;
            if (effigy.States is { } states && effigy.Variety is { } variety
                && variety.ComponentsOrBase.ToList().IndexOf("StateMachine") is int index && index >= 0)
            {
                effigy.States = states.Set("death_aura", 0);
                await SendWorldRecord(player, miasma.Id,
                    InstanceEntities.StateMachineUpdate(miasma.Id, (byte)index, effigy.States), null);
            }
            return;
        }
        if (now < remove) return;
        effigies.Remove(miasma);
        player.Area.Monsters.Remove(miasma.Id);
        player.Instance.World.MonsterOrigins.TryRemove(miasma.Id, out _);
        await SendWorldRemoval(player, miasma.Id);
    }
}
