using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryConflagrationEffect = 11063;

    sealed record MercenaryArrow(uint Owner, SpawnedMonster Monster, (int X, int Y) At, ushort Sequence,
        MonsterAttack Landing, MonsterAttack Detonation, double FallsAt, double Lifetime, int Limit)
    {
        public uint Id;
        public double EndsAt;
        public bool Detonated;
    }

    static readonly RuleTable<GameArea, List<MercenaryArrow>> MercenaryArrows = new();

    static void ReleaseMercenaryConflagration(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        (int X, int Y) aim, ushort sequence, double startedAt)
    {
        var stats = GolemData.Skill(SkillsFor(player), MercenaryConflagrationEffect, monster.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        double lifetime = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), k => monster.Effects[k], Get);
        double burnSeconds = SkillDurationModifiers.Seconds(Get(Stat.BaseSecondarySkillEffectDuration),
            k => monster.Effects[k], Get, SkillDurationModifiers.Kinds.Secondary);
        int burn = (int)Math.Clamp(Math.Round(monster.Effects.OverTime(Get(Stat.BaseFireDamageToDealPerMinute), DamageType.Fire)
            * SigilEnemyDamageFactor(player, monster, AreaTime(player))), 0, int.MaxValue);
        int spread = Math.Max(0, (int)Math.Round(SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, spell: false)
            * monster.Effects.AreaScaleFactor));
        double explosionRadius = SkillArea.Radius(Get(Stat.ActiveSkillBaseTertiaryAreaOfEffectRadius), Get, spell: false)
            * monster.Effects.AreaScaleFactor;
        int limit = Math.Clamp(Get(Stat.NapalmArrowMaximumNumberOfUnprimedArrowsAllowed), 0, 20);
        int count = Math.Max(ConflagrationArrowCount(Get), attack.Projectile?.Count ?? 0)
            + Math.Max(0, attack.AdditionalProjectiles);
        var conversion = new DamageConversion().AddSkill(DamageType.Physical, DamageType.Fire,
            Get(Stat.SkillPhysicalDamagePctToConvertToFire));
        var payload = attack with
        {
            Projectile = null,
            AdditionalProjectiles = 0,
            Damage = MonsterModEffects.ConvertHit(attack.Damage, conversion),
            AreaRadius = attack.AreaRadius * monster.Effects.AreaScaleFactor,
        };
        var explosion = payload with
        {
            AreaRadius = explosionRadius,
            Damage = payload.Damage.Scale(Math.Max(0, 1 + Get(Stat.NapalmArrowDetonationHitDamagePlusPctFinal) / 100d)),
            Debuffs = burn > 0 && burnSeconds > 0
                ? [.. payload.Debuffs, new(ConflagrationBurnBuff, new Dictionary<uint, int> { [Stat.BaseFireDamageTakenPerMinute] = burn }, burnSeconds)]
                : payload.Debuffs,
        };
        var rng = new AnimationVariantSelector.NativeRandom([sequence, 1, id, 0, 0, 0, 0, 0]);
        int arrowSpeed = Get(Stat.ProjectileSpeedPlusPct) + Get(Stat.BaseArrowSpeedPlusPct);
        double preFall = .325 * Math.Min(2.4, 100d / (100 + Math.Max(-99, arrowSpeed)));
        double first = Math.Max(AreaTime(player), startedAt + preFall + .33);
        double spacing = Get(Stat.BlastRainArrowDelayMs) / 1000d;
        var arrows = MercenaryArrows.GetOrCreateValue(player.Area);
        for (int i = 0; i < count; i++)
        {
            var at = ConflagrationLanding(ref rng, aim, spread, i);
            if (player.Layout.WalkableFor(at.X, at.Y, 0) && !player.Barrier.Contains(at)
                && (player.Layout.Sight is not { } sight || !ClientPathfinder.LineBelow(aim, at, sight, 1)))
                arrows.Add(new(id, monster, at, sequence, payload, explosion, first + spacing * i, lifetime, limit));
        }
    }

    static async Task TickMercenaryConflagration(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !IsMonsterRunner(player)) return;
        var area = player.Area;
        if (!MercenaryArrows.TryGetValue(area, out var arrows) || arrows.Count == 0) return;
        var hits = new List<(MercenaryArrow Arrow, MonsterAttack Attack)>();
        await SendWorldBatch(player, [], admission =>
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused || !ReferenceEquals(player.Area, area)) return null;
            double now = AreaTime(player);
            var records = new WorldRecordBuilder(player, admission);
            foreach (var arrow in arrows.ToArray())
            {
                if (!MonsterPresent(player, arrow.Owner, arrow.Monster) || arrow.Id != 0 && now >= arrow.EndsAt)
                    Remove(arrow);
                else if (arrow.Id == 0 && now >= arrow.FallsAt)
                {
                    hits.Add((arrow, arrow.Landing));
                    if (arrow.Limit <= 0 || arrow.Lifetime <= 0)
                    {
                        Remove(arrow);
                        continue;
                    }
                    var planted = arrows.Where(other => other.Owner == arrow.Owner && other.Id != 0 && !other.Detonated).ToArray();
                    if (planted.Length >= arrow.Limit) Remove(planted[0]);
                    arrow.Id = player.TakeObjectId();
                    arrow.EndsAt = now + arrow.Lifetime;
                    records.Create(arrow.Id, ConflagrationPod(arrow.Id, arrow.At));
                    records.Presentation(arrow.Id, InstanceProtocol.EnterWakeZone(arrow.Id));
                }
            }

            var chain = new Queue<MercenaryArrow>();
            foreach (var arrow in arrows)
            {
                if (arrow.Id == 0 || arrow.Detonated
                    || Dist(arrow.At, arrow.Monster.Walk.Position(now)) > ConflagrationTriggerRadius) continue;
                Detonate(arrow);
                while (chain.TryDequeue(out var trigger))
                    foreach (var nearby in arrows)
                        if (nearby.Owner == trigger.Owner && nearby.Id != 0 && !nearby.Detonated
                            && Dist(nearby.At, trigger.At) <= trigger.Detonation.AreaRadius)
                            Detonate(nearby);
            }
            return records.Count > 0 ? records.Build() : null;

            void Remove(MercenaryArrow arrow)
            {
                if (arrow.Id != 0) records.Remove(arrow.Id);
                arrows.Remove(arrow);
            }

            void Detonate(MercenaryArrow arrow)
            {
                arrow.Detonated = true;
                arrow.EndsAt = now + .35;
                records.Presentation(arrow.Id, InstanceEntities.TransitionableUpdate(arrow.Id, ConflagrationTransition, 3));
                hits.Add((arrow, arrow.Detonation));
                chain.Enqueue(arrow);
            }
        });
        if (hits.Count == 0) return;
        var peers = AreaPlayers(player).ToArray();
        foreach (var (arrow, payload) in hits)
            await Task.WhenAll(peers.Select(peer => MonsterPeerAreaHit(peer, area, arrow.Owner, arrow.Monster,
                payload, arrow.At, payload.AreaRadius, arrow.Sequence)));
    }

    static void RemoveMercenaryConflagrationOnUnload()
    {
        foreach (var (area, arrows) in MercenaryArrows)
        {
            void Remove(GameArea world)
            {
                foreach (var arrow in arrows)
                    if (arrow.Id != 0) world.Delta.RemoveSharedObject(arrow.Id, InstanceProtocol.RemoveObject(arrow.Id));
                arrows.Clear();
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
    }
}
