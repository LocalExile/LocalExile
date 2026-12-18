using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    internal const int DesecrateBaseRadius = 20;

    static bool IsDesecrateEffect(string? effect) => effect is "Desecrate" or "DesecrateRoyale";

    public static async Task<bool> Desecrate(Player player,
        ushort source, (int X, int Y) aim, Func<bool> current, bool triggered = false, bool totem = false,
        (int X, int Y)? casterAt = null)
    {
        var gem = SupportedSkill(player, source);
        var areas = new List<(int X, int Y)> { aim };
        double release = AreaTime(player) + (triggered ? 0 : (CastMs(player, gem.Effect, source) ?? 1000) / 1000d);
        var lifetime = CombatLifetime;
        bool Current() => CurrentGameWork && ReferenceEquals(lifetime, CombatLifetime) && current()
            && !player.Closed && !player.LeavingArea && player.PlayerLife > 0;
        while (AreaTime(player) < release || player.Paused)
        {
            if (!Current()) return false;
            await AreaWait(PlayerUpdateRole.Minions, 25);
        }
        using (ProjectileMutation(player))
        {
            if (!Current() || !SameTriggerSource(gem, SupportedSkill(player, source))) return false;
            // A spell-totem proxy originates its cascade from the totem, not the owner.
            var origin = totem && casterAt is { } proxy ? proxy : player.Walk.Position(ProjectileWorldTime(player));
            int radius = SkillRadius(player, DesecrateBaseRadius, gem.Stats, spell: true, gem.Effect);
            areas.AddRange(SpellCascadeAreas(player, gem.Effect, gem.Stats, origin, aim, radius));
            if (!triggered && CastingBeidatSpell(player, source) is { ExtraAreas: > 0 } beidat)
                AppendBeidatAreas(player, gem.Effect, gem.Stats, origin, aim, beidat.ExtraAreas, areas);
            var session = ProjectilesFor(player);
            double more = triggered ? 1 : GhorrDotMore(player, source);
            var caster = totem ? TotemCasterStats(CharacterPlayerStats(player)) : CharacterPlayerStats(player);
            foreach (var centre in areas)
                session.PlaceDesecratedGround(centre, gem, more, caster, totem);
        }
        int count = Math.Max(1, GolemStat(gem.Stats, Stat.DesecrateNumberOfCorpsesToCreate));
        int maximum = Math.Max(count, ActorScale.Saturate((long)gem.Stats.GetValueOrDefault(Stat.DesecrateMaximumNumberOfCorpses)
            + CharacterPlayerStats(player).GetValueOrDefault(Stat.DesecrateMaximumNumberOfCorpses)));
        byte level = (byte)Math.Clamp(Math.Min(GolemStat(gem.Stats, Stat.DesecrateCorpseLevel), Packs.For(player.Layout.Id)?.AreaLevel ?? 1), 1, 100);
        int corpseLifePlusPct = ActorScale.Saturate((long)gem.Stats.GetValueOrDefault(Stat.MaximumLifePlusPctForCorpsesYouCreate)
            + CharacterPlayerStats(player).GetValueOrDefault(Stat.MaximumLifePlusPctForCorpsesYouCreate));
        return await SpawnDesecratedCorpses(player, areas, player.Summons.Corpses, count, maximum, level, corpseLifePlusPct, Current);
    }

    public static async Task<bool> SpawnDesecratedCorpses(Player player, IReadOnlyList<(int X, int Y)> areas,
        Queue<uint> corpses, int count, int maximum, byte level, int lifePlusPct, Func<bool> current, uint? summoner = null)
    {
        EnsureSpectreBankLoaded(player);
        var area = player.Area.Monsters.Values.Where(m => m.Variety is { Supported: true } && m.Variety.LifeData.IsUsableAsCorpse(0)
            && m.Rarity != MonsterRarity.Unique && m.Hostile)
            .Select(m => m.Variety!)
            .Where(v => !ItemisedCorpses.Bodies.Contains(v.Row))
            .DistinctBy(v => v.Row)
            .ToArray();
        var areaRows = area.Select(v => v.Row).ToHashSet();
        bool hasRaiseSpectre = player.Summons.Fighters.Values.Any(g => g.Definition.Kind == "Spectre")
            || GemSkillEffects(player).Any(g => SkillsFor(player).EffectId(g.Effect) is "RaiseSpectre" or "RaiseSpectreAltX" or "RaiseSpectreAltY");
        var bank = hasRaiseSpectre
            ? player.Summons.Fighters.Values.Where(g => g.Definition.Kind == "Spectre" && g.Monster.Variety is { Supported: true } v
                    && v.LifeData.IsUsableAsCorpse(0))
                .Select(g => g.Monster.Variety!)
                .Concat(player.Summons.SpectreBank.Select(id => Monsters.Find(id))
                    .OfType<MonsterCatalog.Variety>()
                    .Where(v => v.Supported && v.LifeData.IsUsableAsCorpse(0)))
                .Where(v => !ItemisedCorpses.Bodies.Contains(v.Row))
                .DistinctBy(v => v.Row)
                .ToArray()
            : [];
        var bankOnlyRows = bank.Where(v => !areaRows.Contains(v.Row)).Select(v => v.Row).ToHashSet();
        MonsterCatalog.Variety[] pool = [.. area.Concat(bank).DistinctBy(v => v.Row)];
        if (pool.Length == 0 && Monsters.Find("Metadata/Monsters/Zombies/Zombie") is { Supported: true } fallback) pool = [fallback];
        if (pool.Length == 0) return false;
        int total = count * areas.Count;
        for (int i = 0; i < total && current(); i++)
        {
            var centre = areas[i / count];
            double angle = Math.Tau * (i % count) / count;
            var at = (centre.X + (int)(Math.Cos(angle) * 6), centre.Y + (int)(Math.Sin(angle) * 6));
            if (!player.Layout.WalkableFor(at.Item1, at.Item2, 0)) at = centre;
            var chosen = pool[AreaRng(player).Next(pool.Length)];
            await SpawnSkillCorpse(player, chosen, level, at, corpses,
                maximum, current, spectral: bankOnlyRows.Contains(chosen.Row), lifePlusPct: lifePlusPct, summoner: summoner);
        }
        return true;
    }

    public sealed partial class ProjectileSession
    {
        internal void PlaceDesecratedGround((int X, int Y) aim, SupportedGem gem, double ghorrMore,
            IReadOnlyDictionary<uint, int>? casterOverride = null, bool totem = false)
        {
            var caster = casterOverride ?? CharacterPlayerStats(Player);
            int Own(uint stat) => gem.Stats.GetValueOrDefault(stat);
            int Caster(uint stat) => caster.GetValueOrDefault(stat);
            int Get(uint stat) => ActorScale.Saturate((long)Own(stat) + Caster(stat));
            if (DamageStats.ProhibitedOverTime(DamageType.Chaos, Get)) return;
            var placed = PlacedKind(gem);
            double increased = DamageStats.GlobalDamageIncrease(Get) + Get(Stat.ChaosDamagePlusPct) + Get(Stat.AreaDamagePlusPct)
                + Get(Stat.DamageOverTimePlusPct) + Get(Stat.ChaosDamageOverTimePlusPct)
                + Get(Stat.DamageOverTimePlusPctWithSpells) + Get(Stat.DesecrateDamagePlusPct);
            if (placed.Trap || placed.Mine)
                increased += (double)Get(placed.Mine ? Stat.MineDamagePlusPct : Stat.TrapDamagePlusPct) + Get(Stat.TrapOrMineDamagePlusPct);
            if (totem) increased += Get(Stat.TotemDamagePlusPct);
            double more = ghorrMore * Math.Max(0, 1 + Own(Stat.SupportAreaConcentrateAreaDamagePlusPctFinal) / 100d)
                * Math.Max(0, 1 + Own(Stat.SupportBrandDamagePlusPctFinal) / 100d)
                * Math.Max(0, 1 + Own(Stat.SupportSpellCascadeDamagePlusPctFinal) / 100d)
                * Math.Max(0, 1 + Own(Stat.SupportVoidManipulationChaosDamagePlusPctFinal) / 100d)
                * Math.Max(0, 1 + Own(Stat.SupportRapidDecayDamageOverTimePlusPctFinal) / 100d)
                * Math.Max(0, 1 + Own(Stat.SupportEfficacyDamageOverTimePlusPctFinal) / 100d)
                * Math.Max(0, 1 + Own(Stat.CrueltyDamageOverTimePlusPctFinal) / 100d);
            if (totem) more *= TotemDotSupportMore(gem.Stats);
            if (placed.Trap || placed.Mine)
                more *= Math.Max(0, 1 + Own(Stat.SupportTrapAndMineDamagePlusPctFinal) / 100d)
                    * Math.Max(0, 1 + Own(placed.Mine ? Stat.SupportRemoteMine2DamagePlusPctFinal : Stat.SupportTrapDamagePlusPctFinal) / 100d);
            double multiplier = Math.Max(0, 1 + ((double)Get(Stat.DotMultiplierPlus) + Get(Stat.ChaosDotMultiplierPlus)
                + Get(Stat.DamageOverTimeMultiplierPlusWithSpells)) / 100d);
            double dps = Own(Stat.BaseChaosDamageToDealPerMinute) / 60d * Math.Max(0, 1 + increased / 100d) * more * multiplier
                * Game.SupportedDotMore(DamageType.Chaos, Get);
            double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Caster, Own);
            var damage = new SkillDamageContext(SkillHitKind.Spell, caster).OverTime(new(DamageType.Chaos, dps, seconds));
            int radius = SkillRadius(Player, DesecrateBaseRadius, gem.Stats, spell: true, gem.Effect, caster);
            if (damage.DamagePerSecond > 0 && seconds > 0 && radius > 0)
            {
                Visual? visual = null;
                if (GroundKindOf("Desecration") is { Art.Length: > 0 } kind)
                {
                    uint id = Player.TakeObjectId();
                    visual = new Visual(id, default);
                    Player.TrackProjectileObject(id);
                    float scale = kind.ArtCells > 0 ? (float)(radius / kind.ArtCells) : 1;
                    var ground = new GroundEffectObject(aim.X, aim.Y, kind.ArtRow, kind.Art, (float)seconds)
                        { Scale = scale, Team = 0 };
                    Create(id, () =>
                    {
                        if (visual.Ended) return null;
                        visual.Created = true;
                        return InstanceEntities.CreateObject(id,
                            InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath), ground.Blob());
                    }, wake: true);
                }
                AddDamageGround(Vector(aim), radius, seconds, DamageType.Chaos, damage.DamagePerSecond,
                    Runtime.Now, visual, desecrated: true, loot: KillLootSupport.Read(gem.Stats));
            }
        }
    }

    static Task<uint> SpawnSkillCorpse(Player player, MonsterCatalog.Variety variety, byte level, (int X, int Y) at,
        Queue<uint> corpses, int maximum, Func<bool> current, MonsterPlacement placement = MonsterPlacement.Proposed,
        bool spectral = false, int lifePlusPct = 0, uint? summoner = null, bool playerCreated = true)
    {
        var corpseMods = spectral ? SpectralCorpseStats : MonsterModSet.None;
        if (lifePlusPct != 0)
            corpseMods = corpseMods with { Effects = corpseMods.Effects.Plus(Stat.MaximumLifePlusPct, lifePlusPct) };
        return SpawnMonster(player, variety, level, MonsterRarity.Normal, at.X, at.Y,
            damagedLife: 0, mods: corpseMods, unrisen: false,
            extraStats: spectral ? [(Stat.IsSpectreCorpse, 1)] : null, ownedInitialDeath: true, placement: placement,
            ownedCurrent: current, owned: (id, corpse) =>
            {
                corpse.SummonerId = summoner;
                corpse.CreatedAsCorpse = corpse.Dead = true;
                corpse.NoRewards = true;
                if (playerCreated)
                {
                    double now = AreaTime(player);
                    NotePlayerSpawnedCorpseLocked(player, id, corpse.Walk.Position(now), now);
                }
                corpses.Enqueue(id);
                if (corpses.Count > maximum)
                {
                    int queued = corpses.Count;
                    for (int i = 0; i < queued; i++)
                    {
                        uint candidate = corpses.Dequeue();
                        if (player.Area.Monsters.GetValueOrDefault(candidate) is { CorpseConsumed: false })
                            corpses.Enqueue(candidate);
                    }
                }
                while (corpses.Count > maximum)
                {
                    uint expired = corpses.Dequeue();
                    if (player.Area.Monsters.GetValueOrDefault(expired) is { CorpseConsumed: false } && player.Area.Monsters.Remove(expired))
                        player.Minions.OutputQueue.Add(new(InstanceProtocol.RemoveObject(expired),
                            "old skill corpse removed", WorldId: expired, RemovesObject: true));
                    player.Instance.World.MonsterOrigins.TryRemove(expired, out _);
                }
            });
    }
}
