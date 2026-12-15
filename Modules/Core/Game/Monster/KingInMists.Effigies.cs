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
    const double ShadowPulseInterval = 2, ShadowEffigyDuration = 18, ShadowDeathAnimation = 4;
    const double ShadowIconDuration = 4.5, ShadowStackDuration = 5, ShadowDamageDuration = 0.5;
    const int ShadowMaximumMultiplier = 1_500_000;
    static readonly Store<InstanceState, List<ShadowEffigy>> ShadowEffigies = new();
    static readonly Store<Player, ShadowSurge> ShadowSurges = new();

    sealed record ShadowEffigy(uint Id, SpawnedMonster Owner, SpawnedMonster Actor, double Radius, double BaseDamage,
        double Expires)
    {
        public double NextPulse { get; set; }
        public double? RemoveAt { get; set; }
    }

    sealed class ShadowSurge
    {
        public uint Source { get; set; }
        public double IconUntil { get; set; }
        public double ResetAt { get; set; }
        public ushort Stacks { get; set; }
    }

    internal static int ShadowSurgeDamagePerMinute(double baseDamage, ushort stacks)
    {
        double multiplier = Math.Min(ShadowMaximumMultiplier, Math.Pow(2, stacks));
        return (int)Math.Clamp(Math.Round(baseDamage * multiplier * 0.01 * 60 / ShadowDamageDuration), 1, int.MaxValue);
    }

    static async Task ClearEffigyDebuffs(Player player)
    {
        ShadowSurges.Remove(player);
        player.Area.Buffs.ClearRow(player.Id, ShadowSurgeRow);
        PlayerMiasmas.TryGetValue(player, out var miasma);
        PlayerMiasmas.Remove(player);
        await RemoveTimedPlayerDebuff(player, ShadowDamageRow);
        if (miasma is not null) await ReleasePlayerDebuff(player, miasma);
    }

    static async Task SummonShadowEffigy(Player player, SpawnedMonster owner, (int X, int Y) origin)
    {
        if (Monsters.Find(DeathEffigy) is not { Supported: true } variety) return;
        var instance = player.Instance;
        var catalog = Game.SkillsFor(player);
        var pulse = BossKits.AttackFor(player, variety, owner.Level, ShadowPulseEffect, ShadowPulseSkill);
        var stats = WithBehaviourVariation(player, ShadowPulseEffect, pulse.SkillStats());
        if (catalog.FindByRow(ShadowPulseSkill, ShadowPulseEffect, owner.Level, stats) is not { } skill) return;
        var at = player.Layout.Near((origin.X + 6, origin.Y - 6));
        double radius = BossKits.AreaRadius(catalog, ShadowPulseEffect, owner.Level) ?? 20;
        double baseDamage = owner.Attack?.Damage.AverageTotal ?? 1;
        double now = AreaTime(player);
        await SpawnMonster(player, variety, owner.Level, MonsterRarity.Normal, at.X, at.Y, log: false, alone: true,
            scripted: true, ownedSkills: [skill],
            ownedAdmission: () => AvailableIn(player, instance) && !owner.Dead && owner.Life > 0,
            owned: (id, actor) => ShadowEffigies.GetValue(instance, _ => []).Add(
                new(id, owner, actor, radius, baseDamage, now + ShadowEffigyDuration) { NextPulse = now + 1 }));
    }

    public static async Task TickShadowEffigies(Player player)
    {
        var instance = player.Instance;
        double now = AreaTime(player);
        if (ShadowSurges.TryGetValue(player, out var mark))
        {
            if (player.PlayerLife == 0)
            {
                player.Area.Buffs.ClearRow(player.Id, ShadowSurgeRow);
                ShadowSurges.Remove(player);
            }
            else
            {
                if (now >= mark.IconUntil) player.Area.Buffs.Clear(player.Id, ShadowSurgeRow, mark.Source);
                if (now >= mark.ResetAt) ShadowSurges.Remove(player);
            }
        }
        if (!IsMonsterRunner(player) || !ShadowEffigies.TryGetValue(instance, out var effigies)) return;

        bool Current() => ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea;
        foreach (var effigy in effigies.ToArray())
        {
            if (!Current()) return;
            if (effigy.Actor.Dead || effigy.Actor.Life == 0)
            {
                effigy.RemoveAt ??= now + ShadowDeathAnimation;
                if (now < effigy.RemoveAt) continue;
            }
            else if (now < effigy.Expires && !effigy.Owner.Dead && effigy.Owner.Life > 0
                && instance.World.Area.Monsters.GetValueOrDefault(effigy.Id) == effigy.Actor)
            {
                if (now >= effigy.NextPulse) await PulseShadowEffigy(player, instance, effigy);
                continue;
            }

            effigies.Remove(effigy);
            RemoveEncounterActor(instance, effigy.Id);
            await SendEncounterRemoval(player, instance, effigy.Id);
        }
    }

    static async Task PulseShadowEffigy(Player runner, InstanceState instance, ShadowEffigy effigy)
    {
        bool Current() => ReferenceEquals(runner.Instance, instance) && !runner.Closed && !runner.LeavingArea
            && !effigy.Actor.Dead && !effigy.Owner.Dead
            && instance.World.Area.Monsters.GetValueOrDefault(effigy.Id) == effigy.Actor;
        Player[] targets = [];
        double pulseAt = 0;
        if (!await SendWorldRecord(runner, effigy.Id, () =>
        {
            pulseAt = AreaTime(runner);
            effigy.NextPulse = pulseAt + ShadowPulseInterval;
            var center = effigy.Actor.Walk.Position(pulseAt);
            targets = [.. instance.PlayersExcept(0).Where(p => AvailableIn(p, instance)
                && Dist(p.Walk.Position(pulseAt), center) <= effigy.Radius)];
            ushort sequence = SequenceForAction(runner, effigy.Actor, swing: false)!.Value;
            return InstanceProtocol.ActionStartedNow(effigy.Id, center.X, center.Y, center.X, center.Y,
                ShadowPulseSkill, sequence, runner.MonsterOrderFlags, effigy.Id);
        }, "King in the Mists effigy pulses Shadow Surge", still: Current)) return;

        List<Task> pulses = [];
        foreach (var target in targets)
        {
            if (!AvailableIn(target, instance) || InGracePeriod(target)) continue;
            double elapsed = AreaTime(target) - pulseAt;
            if (elapsed >= ShadowStackDuration) continue;
            var mark = ShadowSurges.GetValue(target, _ => new());
            if (pulseAt >= mark.ResetAt) mark.Stacks = 0;
            if (mark.Source != 0 && mark.Source != effigy.Id)
                target.Area.Buffs.Clear(target.Id, ShadowSurgeRow, mark.Source);
            mark.Source = effigy.Id;
            if (mark.Stacks < ushort.MaxValue) mark.Stacks++;
            mark.IconUntil = pulseAt + ShadowIconDuration;
            mark.ResetAt = pulseAt + ShadowStackDuration;
            if (elapsed < ShadowIconDuration)
                target.Area.Buffs.Set(target.Id, new(ShadowSurgeRow, effigy.Id,
                    U68: Buff.Seconds(ShadowIconDuration - elapsed), Stacks: mark.Stacks));
            pulses.Add(AddPlayerDebuff(target, ShadowDamageRow, effigy.Id, new Dictionary<uint, int>
            {
                [Stat.BasePhysicalDamageTakenPerMinute] = ShadowSurgeDamagePerMinute(effigy.BaseDamage, mark.Stacks)
            }, ShadowDamageDuration, endsOnDeath: true));
        }
        await Task.WhenAll(pulses);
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
                if (!ReferenceEquals(player.Instance, instance) || player.Closed || player.LeavingArea) return;
                if (miasma.RemoveAt is not null || now >= miasma.Until
                    || miasma.Owner.Dead || miasma.Owner.Life == 0 || miasma.Effigy.Dead || miasma.Effigy.Life == 0
                    || !player.Area.Monsters.TryGetValue(miasma.Id, out var current) || current != miasma.Effigy)
                {
                    if (runner) await CloseTreantEffigy(player, instance, effigies, miasma, now);
                    continue;
                }
                if (player.PlayerLife > 0 && Dist(at, miasma.Effigy.Walk.Position(now)) <= MiasmaRadius)
                    exposure ??= miasma;
            }
        }

        if (!ReferenceEquals(player.Instance, instance) || player.Closed || player.LeavingArea) return;
        if (PlayerMiasmas.TryGetValue(player, out var previous) && !ReferenceEquals(previous, exposure))
        {
            PlayerMiasmas.Remove(player);
            await ReleasePlayerDebuff(player, previous);
        }
        if (exposure is not null && AvailableIn(player, instance))
        {
            PlayerMiasmas.AddOrUpdate(player, exposure);
            await HoldPlayerDebuff(player, exposure, MysticMiasmaRow, exposure.Id, exposure.Damage);
        }
    }

    static async Task CloseTreantEffigy(Player player, InstanceState instance, List<Miasma> effigies, Miasma miasma, double now)
    {
        bool Current() => ReferenceEquals(player.Instance, instance) && !player.Closed && !player.LeavingArea;
        if (miasma.RemoveAt is not double remove)
        {
            miasma.RemoveAt = now + MiasmaFade;
            var effigy = miasma.Effigy;
            bool wasAlive = !effigy.Dead && effigy.Life > 0;
            effigy.Dead = true;
            effigy.Life = 0;
            effigy.ActionGeneration++;
            if (effigy.States is { } states && effigy.Variety is { } variety
                && variety.ComponentsOrBase.ToList().IndexOf("StateMachine") is int index && index >= 0)
            {
                effigy.States = states.Set("death_aura", 0);
                await SendWorldRecord(player, miasma.Id,
                    InstanceEntities.StateMachineUpdate(miasma.Id, (byte)index, effigy.States), null, still: Current);
            }
            if (wasAlive && Current())
                await SendWorldRecord(player, miasma.Id, InstanceProtocol.LifeUpdate(miasma.Id, 0), null, still: Current);
            return;
        }
        if (now < remove || !Current()) return;
        effigies.Remove(miasma);
        RemoveEncounterActor(instance, miasma.Id);
        await SendEncounterRemoval(player, instance, miasma.Id);
    }

    static void CleanupEffigiesOnUnload()
    {
        foreach (var (instance, effigies) in ShadowEffigies)
            RetireEncounterObjects(instance, [.. effigies.Select(effigy => effigy.Id)]);
        foreach (var (instance, effigies) in Miasmas)
            RetireEncounterObjects(instance, [.. effigies.Select(effigy => effigy.Id)]);
        foreach (var player in ShadowSurges.Select(pair => pair.Key).Concat(PlayerMiasmas.Select(pair => pair.Key)).Distinct())
            _ = ClearEffigyDebuffs(player);
    }

}
