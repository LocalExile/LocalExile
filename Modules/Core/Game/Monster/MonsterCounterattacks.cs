using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const int LightningReprisal = 2370;
    internal const int IceElementalColdThorns = 4675, GrennTempestShield = 1574, MercenaryTempestShield = 1572;
    internal const int PerandusTempestShield = 1575, MonsterTempestShield = 1576;
    // Every monster-side Tempest Shield lashes back on a block; only one can stand on a monster.
    static readonly int[] MonsterTempestShields = [MercenaryTempestShield, GrennTempestShield,
        MonsterTempestShield, PerandusTempestShield];
    internal const ushort ColdThornsBuffRow = 379;

    static bool MonsterBlocksPlayerHit(Player player, SpawnedMonster monster, Random random, bool spell, double now,
        IReadOnlyDictionary<uint, int>? skill, IReadOnlyDictionary<uint, int>? attacker, bool ownHit = true, bool projectile = false,
        SkillCatalog.Unarmed? weapon = null)
    {
        if (!MonsterBlocks(monster, random, spell, now, skill, attacker, projectile, player.Id, weapon)) return false;
        if (ownHit) QueueMonsterTempestShieldLocked(player, monster, AreaTime(player));
        return true;
    }

    static void QueueMonsterTempestShieldLocked(Player player, SpawnedMonster monster, double now)
    {
        int effect = 0;
        IReadOnlyDictionary<uint, int>? buff = null;
        foreach (int candidate in MonsterTempestShields)
            if ((buff = MonsterSkills.ActiveSkillBuff(monster, effect = candidate, now)) is not null) break;
        if (buff is null) return;
        int maximum = buff.GetValueOrDefault(Stat.SpellMaximumBaseLightningDamage);
        if (maximum <= 0) return;
        int minimum = Math.Clamp(buff.GetValueOrDefault(Stat.SpellMinimumBaseLightningDamage), 0, maximum);
        // Permanent monster hit modifiers scale the retaliation once; temporary auras still apply at contact.
        var damage = monster.Mods.Effects.Hit(DamagePacket.Of(DamageType.Lightning, minimum, maximum), monster.Level);
        var payload = new MonsterAttack(0, 0, 0, damage)
        {
            Effect = effect,
            Ranged = true,
            Spell = true,
        };
        int Get(uint key) => monster.Effects[key] is var value && value != 0 ? value : buff.GetValueOrDefault(key);
        int chains = Math.Clamp(FinalChainCount(
            Get(Stat.NumberOfChains) + (long)Get(Stat.TempestShieldNumOfAdditionalProjectilesInChain),
            Get(Stat.SupportChainCountPlusPctFinal)), 0, 24);
        int radius = Math.Max(1, (int)Math.Round(60 * (100.0 + Get(Stat.ChainingRangePlusPct)) / 100));
        EnqueueMonsterTempestShield(player, monster, payload, chains, radius);
    }

    static void EnqueueMonsterTempestShield(Player player, SpawnedMonster monster, MonsterAttack payload,
        int chains, int radius)
    {
        if (player.Instance is not { } instance) return;
        var area = player.Area;
        uint source = monster.ObjectId;
        uint firstTarget = player.Id;
        ushort sequence = monster.NextSequence();
        // Area-owned like the companion's Tempest Shield retaliation: survives the blocking player leaving the area.
        MonsterAreaAfter(player, area, 0, async () =>
        {
            if (!MonsterAreaAlive(area, source, monster) || !monster.Hostile) return;
            var used = new HashSet<uint>();
            uint targetId = firstTarget;
            (int X, int Y) from = default;
            bool firstHop = true;
            for (int hop = 0; hop <= chains; hop++)
            {
                if (!MonsterAreaAlive(area, source, monster) || !monster.Hostile) return;
                var view = AreaViewer(player, instance, area);
                if (view is null) return;
                double now = AreaTime(view);
                var found = FindTempestShieldTarget(instance, area, monster, targetId, now);
                if (found is null && firstHop)
                {
                    // The blocking attacker is gone; start from the nearest valid target in chain range.
                    found = NearestTempestShieldTarget(instance, area, monster, monster.Walk.Position(now), radius,
                        used, view, now);
                }
                if (found is null) break;
                var owner = found.Value.Owner;
                var actualTarget = found.Value.Target.Id;
                var pos = found.Value.Target.Position;
                if (firstHop) from = monster.Walk.Position(now);
                used.Add(actualTarget);
                bool admitted = await TempestShieldLash(player, instance, area, owner, source, monster, payload,
                    actualTarget, pos, from, sequence);
                if (firstHop && !admitted) return;
                firstHop = false;
                from = pos;
                if (hop == chains) break;
                var nextView = AreaViewer(player, instance, area);
                if (nextView is null) return;
                double nextNow = AreaTime(nextView);
                var next = NearestTempestShieldTarget(instance, area, monster, pos, radius, used, nextView, nextNow);
                if (next is not { } chosen) break;
                targetId = chosen.Target.Id;
            }
        });
    }

    static ((uint Id, (int X, int Y) Position) Target, Player Owner)? FindTempestShieldTarget(
        InstanceState instance, GameArea area, SpawnedMonster monster, uint targetId, double now)
    {
        if (targetId == 0) return null;
        foreach (var peer in AreaPlayersIn(instance, area))
        {
            if (!monster.CanFight(peer) || peer.PlayerLife == 0 || InGracePeriod(peer) || peer.RageRetired) continue;
            foreach (var target in MercenaryCombatTargets([peer], area, monster, now))
                if (target.Id == targetId) return (target, peer);
        }
        return null;
    }

    static ((uint Id, (int X, int Y) Position) Target, Player Owner)? NearestTempestShieldTarget(
        InstanceState instance, GameArea area, SpawnedMonster monster, (int X, int Y) from, int radius,
        HashSet<uint> used, Player sight, double now)
    {
        (uint Id, (int X, int Y) Position) best = default;
        Player? bestOwner = null;
        double bestDistance = double.MaxValue;
        foreach (var peer in AreaPlayersIn(instance, area))
        {
            if (!monster.CanFight(peer) || peer.PlayerLife == 0 || InGracePeriod(peer) || peer.RageRetired) continue;
            foreach (var target in MercenaryCombatTargets([peer], area, monster, now))
            {
                if (used.Contains(target.Id)) continue;
                double distance = Dist(from, target.Position);
                if (distance > radius || !MeleeArcSight(sight, from, target.Position)) continue;
                if (distance > bestDistance || distance == bestDistance && target.Id >= best.Id) continue;
                best = target;
                bestOwner = peer;
                bestDistance = distance;
            }
        }
        return bestOwner is null ? null : (best, bestOwner);
    }

    static async Task<bool> TempestShieldLash(Player preferred, InstanceState instance, GameArea area, Player owner,
        uint source, SpawnedMonster monster, MonsterAttack payload, uint targetId, (int X, int Y) at,
        (int X, int Y) from, ushort sequence)
    {
        bool Current(Player target) => MonsterAreaAlive(area, source, monster)
            && target.PlayerLife > 0 && !target.Closed && !target.LeavingArea && !target.RageRetired
            && ReferenceEquals(target.Instance, instance) && ReferenceEquals(target.Area, area)
            && monster.CanFight(target);
        if (targetId != owner.Id)
        {
            var targetNow = FindTempestShieldTarget(instance, area, monster, targetId,
                AreaViewer(preferred, instance, area) is { } viewer ? AreaTime(viewer) : area.Time);
            if (targetNow is null || !Current(owner)) return false;
            var only = new HashSet<uint> { targetId };
            await MonsterPeerAreaHit(owner, area, source, monster, payload, targetNow.Value.Target.Position, 1.0,
                sequence, targets: only, current: () => Current(owner));
            return true;
        }
        MonsterHitOutcome? outcome = null;
        bool admitted = false;
        await SendWorldRecord(owner, source, [], "monster Tempest Shield counterattack", atGate: () =>
        {
            using (ProjectileMutation(owner, phase: "send"))
            {
                if (!Current(owner) || owner.Paused || owner.PlayerLife == 0 || InGracePeriod(owner))
                    return null;
                double atTime = AreaTime(owner);
                admitted = true;
                return (outcome = CommitMonsterHitLocked(owner, source, monster, payload, atTime,
                    owner.Walk.Position(atTime), from, checkRange: false, sequence: sequence))?.HitPacket;
            }
        }, still: () => Current(owner));
        if (outcome is not null) await PresentMonsterHit(owner, source, outcome);
        return admitted;
    }

    static void QueueMonsterThornsLocked(Player player, SpawnedMonster monster, double now)
    {
        if (StagedAttack.HeldGeneral(monster)) return;
        var cold = MonsterSkills.ActiveSkillBuff(monster, 2443, now)
            ?? MonsterSkills.ActiveSkillBuff(monster, IceElementalColdThorns, now);
        if (cold?.GetValueOrDefault(Stat.MaximumColdDamageToReturnWhenHit) is > 0 and var maximum)
        {
            int minimum = Math.Clamp(cold.GetValueOrDefault(Stat.MinimumColdDamageToReturnWhenHit), 0, maximum);
            EnqueueMonsterThorns(player, monster, DamageType.Cold, minimum, maximum, "Cold Thorns");
        }
        // Fire Enrage burns whoever hits the monster while it stands.
        if (monster.Effects.MaxFireThorns is > 0 and var most)
            EnqueueMonsterThorns(player, monster, DamageType.Fire,
                Math.Clamp(monster.Effects.MinFireThorns, 0, most), most, "Fire Enrage");
        if (MonsterSkills.ActiveSkillBuff(monster, 2442, now) is not null)
            QueueLightningReprisalLocked(player, monster, now);
    }

    static void QueueLightningReprisalLocked(Player player, SpawnedMonster monster, double now)
    {
        if (monster.KitReadyAt.GetValueOrDefault(LightningReprisal) > now) return;
        var catalog = SkillsFor(player);
        if (catalog.Projectile("Metadata/Projectiles/SnakeLightningSpray") is not { } art) return;
        var stats = GolemData.Skill(catalog, LightningReprisal, monster.Level).Stats;
        int maximum = stats.GetValueOrDefault(Stat.SpellMaximumBaseLightningDamage);
        if (maximum <= 0) return;
        int minimum = Math.Clamp(stats.GetValueOrDefault(Stat.SpellMinimumBaseLightningDamage), 0, maximum);
        var damage = monster.Mods.Effects.Hit(DamagePacket.Of(DamageType.Lightning, minimum, maximum), monster.Level);
        var shot = new SkillCatalog.MonsterProjectileInfo(art.Id, art.Speed, false, catalog.ProjectileContactCells(art.Id) ?? 2)
        {
            Count = Math.Clamp(1 + stats.GetValueOrDefault(Stat.NumberOfAdditionalProjectiles), 1, 32),
        };
        var attack = new MonsterAttack(0, 0, 0, damage)
        {
            Effect = LightningReprisal, Spell = true, Ranged = true, Projectile = shot,
        };
        var origin = ProjectileSession.Vector(monster.Walk.Position(now));
        var aim = ProjectileSession.Vector(player.Walk.Position(now));
        var profile = MonsterProjectileProfile(shot,
            Math.Max(.1, ProjectileSpeed.CellsPerSecond(art.Speed, key => monster.Effects[key], stats.GetValueOrDefault)),
            0, 45) with
        {
            NativeVolley = new() { Nova = true },
            Pierce = -1, StopOnEnemy = false,
        };
        var session = ProjectilesFor(player);
        uint id = monster.ObjectId;
        if (!session.Active || !MonsterPresent(player, id, monster)) return;
        monster.KitReadyAt[LightningReprisal] = now + MonsterKits.NativeCooldown(player, LightningReprisal, monster.Level)
            / Math.Max(.01, 1 + monster.Effects[Stat.BaseCooldownSpeedPlusPct] / 100d);
        var owner = session.ActorKey(id, monster);
        ushort sequence = monster.NextSequence();
        session.Schedule(session.Runtime.Now, () => session.Active && MonsterPresent(player, id, monster) && !StagedAttack.HeldGeneral(monster),
            () => new ProjectileUse(profile, owner, owner, 2, origin, aim)
            {
                Sequence = sequence,
                Payload = new HostileProjectileOffense(id, monster, attack, monster.ActionGeneration, "Lightning Reprisal")
                    { Sequence = sequence },
            });
    }

    static void EnqueueMonsterThorns(Player player, SpawnedMonster monster, DamageType type, int minimum, int maximum,
        string source)
    {
        int epoch = player.IncomingHitEpoch;
        var session = ProjectilesFor(player);
        session.Enqueue(async () =>
        {
            uint manaBefore;
            using (ProjectileMutation(player, advance: false))
            {
                if (!session.Active || player.IncomingHitEpoch != epoch || !StagedAttack.Eligible(player, player.Instance)) return;
                manaBefore = player.PlayerMana;
                int amount = minimum == maximum ? maximum
                    : (int)player.IncomingHitRandom.NextInt64(minimum, (long)maximum + 1);
                ApplySelfHitLocked(player, DamagePacket.Of(type, amount, amount),
                    AreaTime(player), reflectedElemental: true, source: monster);
            }
            await SendPlayerEnergyShield(player);
            if (player.PlayerMana != manaBefore) await SendPlayerMana(player, $"mana after {source}");
            if (player.PlayerLife == 0)
            {
                await PlayerDied(player, $"death from {source}");
                await CampaignBossHelpers.OnPlayerDiedInBossArea(player);
            }
            else player.Area.Life.Resend(player);
        });
    }
}
