using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    internal const int MercenaryWildStrikeEffect = 5169;
    const string WildStrikeEffect = "WildStrike";
    const string WildStrikeExtremesEffect = "WildStrikeAltX";
    const string WildStrikeColdWave = "Metadata/Projectiles/ElementalStrikeColdProjectile";
    static readonly ProjectileSkillDefinition WildStrikeProjectile = new(WildStrikeColdWave,
        new((get, speed, _) => GatewayProjectileDefaults.Resolve(WildStrikeColdWave, get, speed, attack: true)));
    static readonly RuleTable<Player, Dictionary<int, DamageType>> WildStrikeElements = new();
    static readonly RuleTable<Player, Dictionary<int, DamageType>> MirageWildStrikeElements = new();

    static void ReleaseMercenaryWildStrike(Player player, uint id, SpawnedMonster source, MonsterAttack attack,
        uint primary, (int X, int Y) at, double now, ushort sequence)
    {
        if (attack.WildStrikeElement is not { } element || !MonsterPresent(player, id, source)
            || !source.CanFight(player) || MonsterDamageSuppressed(source, now)) return;
        var area = player.Area;
        var peers = AreaPlayers(player).Where(peer => ReferenceEquals(peer.Area, area) && source.CanFight(peer)).ToArray();
        var stats = GolemData.Skill(SkillsFor(player), MercenaryWildStrikeEffect, source.Level).Stats;
        int Get(uint stat) => stats.GetValueOrDefault(stat);
        var session = ProjectilesFor(player);
        if (element == DamageType.Cold)
        {
            var catalog = SkillsFor(player);
            if (catalog.Projectile(WildStrikeColdWave) is not { } art) return;
            var direction = (ProjectileSession.Vector(at) - ProjectileSession.Vector(source.Walk.Position(now))).Unit;
            if (direction.Length == 0) direction = new(0, -1);
            var projectile = new SkillCatalog.MonsterProjectileInfo(art.Id, art.Speed, false,
                catalog.ProjectileContactCells(art.Id) ?? 1) { Count = Math.Max(1, Get(Stat.BaseNumberOfProjectiles)) };
            ReleaseMercenaryProjectiles(player, peers, id, source, attack, projectile, primary, at, direction, sequence);
            return;
        }

        if (sequence == MonsterActionSequence) sequence = source.Sequence;
        var candidates = MercenaryCombatTargets(peers, area, source, now).Where(target => target.Id != primary).ToArray();
        bool Visible((int X, int Y) from, (int X, int Y) target) =>
            session.TraceTerrain(ProjectileSession.Vector(from), ProjectileSession.Vector(target)) is null;
        HashSet<uint> selected;
        double radius;
        if (element == DamageType.Fire)
        {
            radius = SkillArea.Radius(24, Get, spell: false) * source.Effects.AreaScaleFactor;
            selected = candidates.Where(target => Dist(at, target.Position) <= radius && Visible(at, target.Position))
                .Select(target => target.Id).ToHashSet();
        }
        else
        {
            const double chainRange = 45;
            int chains = Math.Max(0, Get(Stat.AdditionalBeamOnlyChains));
            radius = chainRange * (1 + chains);
            selected = SelectStaticStrikeBeamTargets(at, chainRange, chainRange, 1, chains,
                candidates.Where(target => Visible(at, target.Position)),
                (from, _) => candidates.Where(target => Visible(from, target.Position)))
                .Select(target => target.Id).ToHashSet();
        }
        System.Diagnostics.Debug.Assert(!selected.Contains(primary));
        if (selected.Count == 0) return;
        var followup = attack with { Ranged = true, AreaRadius = radius };
        session.Enqueue(() => Task.WhenAll(peers.Select(peer =>
            MonsterPeerAreaHit(peer, area, id, source, followup, at, radius, sequence,
                current: () => MonsterPresent(peer, id, source), targets: selected))));
    }

    static bool IsWildStrike(string? effect) => effect is WildStrikeEffect or WildStrikeExtremesEffect;
    static bool IsWildStrike(int effect) => IsWildStrike(Skills.EffectId(effect));

    static ProjectileUse? ReleaseWildStrike(Player player, ProjectileSession session, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
        (int X, int Y) from, (int X, int Y) aim, uint targetId, SkillCriticalRoll critical, ushort sequence,
        int repeat, bool cryExerted, RuthlessUse ruthless, int ancestralTargets, int? rallyingDamage, Func<DamageType?> selectElement, TraumaUse? traumaUse = null)
    {
        double now = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
        var source = SupportedSkill(player, skillId);
        var weapon = HandWeapon(player, AttackHandFor(player, skillId, sequence));
        int reach = MeleeSkillReach(player, weapon, gem.Effect, source.Stats);
        uint primary = LightningStrikeTarget(player, from, aim, targetId, now, contactReach: reach);
        player.Area.Monsters.TryGetValue(primary, out var monster);
        var playerStats = CharacterPlayerStats(player);
        var element = selectElement();
        if (element is null) return null;

        var at = monster?.Walk.Position(now) ?? aim;
        var contacts = new List<(ProjectileActorKey Actor, (int X, int Y) At)>();
        double more = MeleeRepeatDamageMore(player, skillId, repeat);
        var contact = AreaSkillHitForUse(ruthless, player, skillId, gem, from, at,
            immediate: true, sequence: sequence, criticalRoll: critical, targetId: primary,
            radiusOverride: reach + (monster?.StopRange ?? 0), damageMore: more,
            onHit: NoteContact, scheduledSession: session, cryExerted: cryExerted, repeat: repeat,
            targetFilter: (id, _) => id == primary, ancestralTargets: ancestralTargets, rallyingDamage: rallyingDamage,
            traumaUse: traumaUse);
        if (!contact.IsCompleted) throw new InvalidOperationException("Scheduled Wild Strike contact must not yield.");
        contact.GetAwaiter().GetResult();
        if (contacts.Count == 0) return null;

        source = WildStrikeDamageSource(source, element.Value, followup: true);
        var use = CaptureGemProjectile(player, session, skillId, gem, aim, critical, weaponHand: null, sequence: sequence,
            cryExerted: cryExerted, from: at, capturedSkill: source, otherWarcryExertions: ancestralTargets > 0 ? 1 : 0,
            rallyingDamage: rallyingDamage, ancestralExerted: ancestralTargets > 0);
        var shot = ((ProjectileOffense)use.Payload!).ScaleDamage(more) with { ClientPredicted = true, AreaVisual = null };
        foreach (var strike in contacts)
            ReleaseWildStrikeFollowup(player, session, use, shot, source, playerStats, from, strike.Actor, strike.At, element.Value);
        return null;

        void NoteContact(uint id)
        {
            if (player.Area.Monsters.TryGetValue(id, out var target))
                contacts.Add((session.ActorKey(id, target), target.Walk.Position(now)));
        }
    }

    static void ReleaseWildStrikeFollowup(Player player, ProjectileSession session, ProjectileUse use,
        ProjectileOffense shot, SupportedGem source, IReadOnlyDictionary<uint, int> playerStats,
        (int X, int Y) from, ProjectileActorKey primary, (int X, int Y) at, DamageType element)
    {
        var origin = ProjectileSession.Vector(at);
        var direction = (origin - ProjectileSession.Vector(from)).Unit;
        var followup = use with { Origin = origin, Aim = origin + direction * use.Profile.Range,
            Payload = shot with { ExcludedTarget = primary } };
        if (element == DamageType.Cold) session.ReleaseNow(followup);
        else if (element == DamageType.Fire)
        {
            // The fire radius uses the common strike area until the client explosion extent is measured.
            int extraArea = source.Stats.GetValueOrDefault(Stat.WildStrikeRadiusPlusPct)
                + playerStats.GetValueOrDefault(Stat.WildStrikeRadiusPlusPct);
            var fireStats = extraArea == 0 ? source.Stats : new Dictionary<uint, int>(source.Stats)
            {
                [Stat.BaseSkillAreaOfEffectPlusPct] = ActorScale.Saturate(
                    (long)source.Stats.GetValueOrDefault(Stat.BaseSkillAreaOfEffectPlusPct) + extraArea)
            };
            int radius = SkillRadius(player, 24, fireStats, spell: false, source.Effect, playerStats);
            session.Runtime.Impact(followup, origin, new("WildStrikeFire", radius));
        }
        else
        {
            int chainRangeIncrease = ActorScale.Add(Stat.ChainingRangePlusPct,
                playerStats.GetValueOrDefault(Stat.ChainingRangePlusPct), source.Stats.GetValueOrDefault(Stat.ChainingRangePlusPct));
            ReleaseWildStrikeArc(session, followup, primary, 0,
                45 * Math.Max(0, 1 + chainRangeIncrease / 100d));
        }
    }

    static SupportedGem WildStrikeDamageSource(SupportedGem source, DamageType element, bool followup)
    {
        uint conversion = element switch
        {
            DamageType.Fire => Stat.SkillPhysicalDamagePctToConvertToFire,
            DamageType.Cold => Stat.SkillPhysicalDamagePctToConvertToCold,
            _ => Stat.SkillPhysicalDamagePctToConvertToLightning
        };
        var stats = new Dictionary<uint, int>(source.Stats);
        stats[conversion] = ActorScale.Saturate((long)stats.GetValueOrDefault(conversion)
            + stats.GetValueOrDefault(Stat.ElementalStrikePhysicalDamagePctToConvert));
        if (followup) stats[Stat.BaseIsProjectile] = element == DamageType.Cold ? 1 : 0;
        return source with { Stats = stats, WildStrikeFollowupElement = followup ? element : null };
    }

    static DamageType? SelectWildStrikeElement(Player player, int effect, IReadOnlyDictionary<uint, int> playerStats,
        bool mirage = false)
    {
        var available = new List<DamageType>(3);
        if (playerStats.GetValueOrDefault(Stat.ElementalHitCannotRollFireDamage) == 0) available.Add(DamageType.Fire);
        if (playerStats.GetValueOrDefault(Stat.ElementalHitCannotRollColdDamage) == 0) available.Add(DamageType.Cold);
        if (playerStats.GetValueOrDefault(Stat.ElementalHitCannotRollLightningDamage) == 0) available.Add(DamageType.Lightning);
        if (available.Count == 0) return null;
        var previous = (mirage ? MirageWildStrikeElements : WildStrikeElements).GetOrCreateValue(player);
        if (available.Count > 1 && previous.TryGetValue(effect, out var last)) available.Remove(last);
        var element = available[AreaRng(player).Next(available.Count)];
        previous[effect] = element;
        return element;
    }

    static void ReleaseWildStrikeArc(ProjectileSession session, ProjectileUse use, ProjectileActorKey primary, int beamChains,
        double chainRange)
    {
        var seen = new HashSet<ProjectileActorKey> { primary };
        var centre = use.Origin;
        long now = session.Runtime.Now;
        int chains = Math.Clamp(use.Profile.Chain + beamChains, 0, 256);
        for (int i = 0; i <= chains; i++)
        {
            var target = session.ActorsNear(centre, chainRange, now)
                .Where(actor => actor.Team != use.Team && actor.Key != use.Owner && !seen.Contains(actor.Key))
                .Select(actor => (Actor: actor, At: actor.Position(now)))
                .Where(candidate => (candidate.At - centre).Length <= chainRange
                    && session.TraceTerrain(centre, candidate.At) is null)
                .OrderBy(candidate => (candidate.At - centre).Length).ThenBy(candidate => candidate.Actor.Key.Id)
                .FirstOrDefault();
            if (target.Actor is null) break;
            session.Runtime.ImpactTarget(use with { Origin = centre }, target.Actor, "WildStrikeLightning");
            seen.Add(target.Actor.Key);
            centre = target.At;
        }
    }
}
