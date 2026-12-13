using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static CampaignBossHelpers;

public static partial class MapAmbushes
{
    const string ShaperMod = "MonsterModUberMapShaperTouched";

    internal static MonsterModSet ShaperTouched(MonsterModSet mods)
    {
        if (MonsterModRolls.Mods.ById(ShaperMod) is not { } mod || mods.Mods.Any(m => m.Hash == mod.Hash)) return mods;
        return mods with { Mods = [.. mods.Mods, new ItemMod(ModSection.Implicit, mod.Hash, [])] };
    }

    // Mod 6105 -> spawner 10306 -> GE 3604 summons one rewardless fragment (10307).
    // Its three skills are native. The order, distance and interval between appearances are estimates.
    sealed class ShaperApparitions
    {
        const int Beam = 6094, Projectiles = 6107, Slam = 6091;
        const int Reach = 80;
        sealed class Link(SpawnedMonster owner, double due)
        {
            public readonly SpawnedMonster Owner = owner;
            public double Due = due;
            public int Index;
            public uint Actor;
            public double Ends;
            public (int X, int Y) From, To;
            public DamagePacket BeamDamage = DamagePacket.Empty;
            public readonly Dictionary<Player, ArenaHazards.Exposure> Exposures = [];
        }

        readonly Dictionary<uint, Link> links = [];

        public async Task Step(Field field, Player runner, IReadOnlyList<Player> present, double now)
        {
            if (MonsterModRolls.Mods.ById(ShaperMod) is not { } mod) return;
            var area = runner.Area;
            foreach (var player in present)
                if (Available(player))
                    foreach (var (id, m) in area.MonstersNear(player.Walk.Position(now), Reach))
                        if (m.Rarity == MonsterRarity.Rare && m.Hostile && m.Aggro && !m.Dead && !links.ContainsKey(id)
                            && m.Mods.Mods.Any(x => x.Hash == mod.Hash))
                            links.Add(id, new(m, now + 2));

            foreach (var (id, link) in links.ToArray())
            {
                if (!field.Current) return;
                var owner = link.Owner;
                var at = owner.Walk.Position(now);
                bool Alive() => !owner.Dead && owner.Life > 0 && owner.Hostile && owner.Aggro
                    && ReferenceEquals(area.Monsters.GetValueOrDefault(id), owner);
                var target = Alive() ? present.Where(Available)
                    .Where(p => Distance(p.Walk.Position(now), at) <= Reach)
                    .MinBy(p => Distance(p.Walk.Position(now), at)) : null;
                if (target is null) links.Remove(id);
                if (link.Actor != 0 && (target is null || now >= link.Ends || !area.Monsters.ContainsKey(link.Actor)))
                {
                    await RetireMonsters(runner, [link.Actor]);
                    link.Actor = 0;
                    link.Exposures.Clear();
                }
                if (!field.Current || target is null) continue;
                if (link.Actor == 0 && now >= link.Due)
                    await Cast(field, target, link, now, Alive);
                if (link.Actor == 0 || link.BeamDamage.IsZero || now < link.Ends - 3) continue;
                foreach (var peer in present)
                {
                    if (!Available(peer)) continue;
                    if (!link.Exposures.TryGetValue(peer, out var exposure)) link.Exposures[peer] = exposure = new();
                    await ArenaHazards.Ground(peer, exposure, now, (pos, _) =>
                        ShaperFight.InsideBeam(pos, link.From, link.To) ? link.BeamDamage : DamagePacket.Empty,
                        () => field.Current && Alive() && Available(peer), affectsMinions: false);
                }
            }

            bool Available(Player p) => !p.Closed && !p.LeavingArea && p.PlayerLife > 0 && p.Connection.PlayerSent
                && ReferenceEquals(p.Instance, field.Instance) && !InGracePeriod(p);
        }

        static async Task Cast(Field field, Player player, Link link, double now, Func<bool> alive)
        {
            link.Due = now + 8;
            if (Monsters.Find(10307) is not { Supported: true } variety) return;
            int effect = (link.Index++ % 3) switch { 0 => Beam, 1 => Projectiles, _ => Slam };
            byte level = link.Owner.Level;
            var attack = BossKits.AttackFor(player, variety, level, effect, 0x4000) with
            {
                NoContact = effect == Beam, Scripted = true, Effect = effect,
            };
            // Projectile 220 starts at speed 5 and accelerates. The monster flight uses an estimated constant speed.
            if (effect == Projectiles)
                attack = attack with { Ranged = true, Projectile = new("Metadata/Projectiles/ShaperProjectile", 375, false, 4) };
            var stats = WithBehaviourVariation(player, effect, attack.SkillStats());
            if (SkillsFor(player).FindByRow(attack.SkillId, effect, level, stats) is not { } skill) return;
            var aim = player.Walk.Position(now);
            var at = effect == Slam ? aim : link.Owner.Walk.Position(now);
            bool Current() => field.Current && alive() && ReferenceEquals(player.Instance, field.Instance)
                && !player.LeavingArea && !player.Closed;
            uint id = await SpawnMonster(player, variety, level, MonsterRarity.Normal, at.X, at.Y,
                log: false, instanceOwned: true, scripted: true, nonBlocking: true, ownedSkills: [skill],
                ownedCurrent: Current, owned: (_, m) =>
                {
                    m.DamageImmune = true;
                    m.NoRewards = true;
                    m.ExcludedFromRemaining = true;
                });
            if (id == 0 || !field.Instance.World.Area.Monsters.TryGetValue(id, out var actor)) return;
            link.Actor = id;
            link.Ends = now + (effect == Beam ? 3.6 : attack.Seconds + .6);
            link.BeamDamage = DamagePacket.Empty;
            if (!Current()) return;
            var executor = ExecutorFor(player.Area);
            int action = actor.ActionGeneration + 1;
            if (executor.Start(actor, action, () =>
                {
                    actor.ActionGeneration = action;
                    return MonsterSwing(player, id, actor, action, attack, effect == Slam, effect == Slam ? 9 : 0);
                }) is null || effect != Beam) return;
            link.From = actor.Walk.Position(now);
            link.To = aim;
            link.BeamDamage = AtlasBosses.DamageOverTime(player, effect, level);
        }

        public async Task Leave(Field field, Player player)
        {
            foreach (var link in links.Values) link.Exposures.Remove(player);
            if (field.Present.Any()) return;
            var ids = links.Values.Select(l => l.Actor).Where(id => id != 0).ToArray();
            links.Clear();
            if (ids.Length > 0) await RetireMonsters(player, ids);
        }

        public void Retire(Field field, GameArea area)
        {
            RetireMonsters(area, field.Instance.World, links.Values.Select(l => l.Actor).Where(id => id != 0));
            links.Clear();
        }
    }
}
