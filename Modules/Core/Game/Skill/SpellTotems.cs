using System.Runtime.CompilerServices;
using GameServer.Core.World;
using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.Projectiles;

public static partial class Game
{
    internal static bool NativeProjectileTotem(Player player, int effect) =>
        GatewayProjectileSkillProfiles.IsHolyFlameTotem(SkillsFor(player).EffectId(effect));
    internal const string HolyFlameTotemProjectile = "Metadata/Projectiles/TotemHolyFireSpray";
    internal const int MercenaryHolyFlameTotem = 2348;

    static int HolyFlameTotemGroundRadius(Func<uint, int> get) =>
        SkillArea.Radius(16, key => get(key)
            + (key == SkillArea.Increase ? get(Stat.HolyFlameTotemConsecratedGroundAreaPlusPct) : 0), spell: true);

    sealed class TotemChannel
    {
        public bool Active;
        public ushort Sequence;
        public double HitFactor = 1;

        public void UpdateHitFactor(SupportedGem skill) => HitFactor = !skill.RequirementsMet ? 1
            : Math.Max(0, 1 + skill.Stats.GetValueOrDefault(Stat.SupportStormBarrierDamageTakenWhenHitPlusPctFinalWhileChannelling) / 100d);

        public double StartedAt;
        public int Pulses;
        public int IncineratePulses;
        public SpawnedMonster? IncinerateTarget;
        public int StartingStages;
        public (int X, int Y) Aim;
        public uint StageStat;
        public ushort StageBuff;
        public bool ReaimNext;
        public bool PendingRelease;
    }
    static readonly RuleTable<TotemState.Totem, TotemChannel> TotemChannels = new();
    sealed class CrabWalkTrack { public bool Following; public (int X, int Y) LastGoal; public double NextMove; }
    static readonly RuleTable<TotemState.Totem, CrabWalkTrack> CrabWalkTracks = new();
    const double CrabFollowDistance = 12, CrabLeashRange = 150, CrabFollowRepathSeconds = 0.4, CrabFollowRepathDrift = 8;
    sealed record TotemSkillSource(SupportedGem Skill, GemSourceLifetimes.SourceLifetime? Lifetime);
    static readonly RuleTable<TotemState.Totem, TotemSkillSource> TotemSources = new();
    sealed record FormationTarget((int X, int Y) At);
    static readonly RuleTable<TotemState.Totem, FormationTarget> FormationTargets = new();
    // A totem's shaped Vaal volley (ShapesVaalProxyVolley) was paid for at placement and is released once. That is kept
    // here and not in NextCast, so the totem goes on ticking and following its owner. The released mark is on the
    // totem. Due, when the latest cast releases, is this load's only: a reload drops that cast.
    sealed class TotemVaalVolley { public long Due; }
    static readonly RuleTable<TotemState.Totem, TotemVaalVolley> TotemVaalVolleys = new();
    public static bool SpellTotemEffect(Player player, int effect) => SpellTotemExecutorEffect(player, effect);

    const string BladeBlastDaggerDetonation = "BladeBlastAltY";

    static bool SpellTotemNova(Player player, int effect) =>
        SkillsFor(player).EffectId(effect) is "IceNova" or "IceNovaAltX" or "IceNovaAltY" or BladeBlastDaggerDetonation or TrarthanBargain;

    static SummonCatalog.Definition? TotemSummon(Player player, int effect) =>
        SummonData.Find(SkillsFor(player).EffectId(effect)) is { Family: not "Clone", Id: not "AnimateWeaponAltX" } summon ? summon : null;
    static bool SameLinkedSkillSource(SupportedGem a, SupportedGem b) => a.Host == b.Host && a.Group == b.Group
        && a.Effect == b.Effect && a.Quality == b.Quality
        && (a.WornGrant is { } worn ? b.WornGrant == worn && b.RequirementsMet
            : a.SourceGem is not null && b.SourceGem is not null
                && ReferenceEquals(PlayerInventories.GemIdentity(a.SourceGem), PlayerInventories.GemIdentity(b.SourceGem)))
        && a.Supports.Select(s => (s.Gem.Effect, s.Gem.Socket, s.Gem.Quality))
            .SequenceEqual(b.Supports.Select(s => (s.Gem.Effect, s.Gem.Socket, s.Gem.Quality)));
    public static void BindTotemSource(Player player, TotemState.Totem totem)
    {
        TotemSources.Remove(totem);
        var skill = SupportedSkill(player, totem.SkillId);
        TotemSources.Add(totem, new(skill, CaptureGemSourceLifetimeLocked(player, totem.SkillId, skill.Effect)));
    }

    public static Dictionary<uint, int> TotemCasterStats(IReadOnlyDictionary<uint, int> owner)
    {
        var caster = new Dictionary<uint, int>(owner);
        if (caster.GetValueOrDefault(Stat.KeystoneAncestralBond) != 0)
            caster[Stat.NumberOfAdditionalTotemsAllowed] = caster.GetValueOrDefault(Stat.NumberOfAdditionalTotemsAllowed) + 1;
        // Only owner-only prohibitions are bypassed. Gruthkul's spell prohibition still belongs to the spell.
        foreach (uint name in new[]
        {
            Stat.KeystoneAncestralBond, Stat.DealNoDamageYourself,
            Stat.RecoverPctMaximumLifeWhenCursingNonCursedEnemy, Stat.RecoverPctMaximumManaWhenCursingNonCursedEnemy,
        })
            caster.Remove(name);
        // "Gain Arcane Surge when you deal a Critical Strike": the owner's critical strikes, not his totems'.
        caster.Remove(Stat.GainArcaneSurgeOnCritPctChance);
        // "Curse Enemies with <Hex> on Hit" is the owner's hits too.
        foreach (var (stat, _) in ItemCurseOnHitStats) caster.Remove(stat);
        // Covered in Spiders is on the player, not on his totems.
        foreach (uint name in CoveredInSpidersStats) caster.Remove(name);
        return caster;
    }

    static readonly uint[] CoveredInSpidersStats =
        [Stat.CoveredInSpidersDamagePlusPctFinal, Stat.CoveredInSpidersAttackAndCastSpeedPlusPctFinal];

    /// <summary><see cref="TotemCasterStats"/> for a trap or mine, which keeps Covered in Spiders.</summary>
    public static Dictionary<uint, int> PlacedCasterStats(IReadOnlyDictionary<uint, int> owner)
    {
        var caster = TotemCasterStats(owner);
        foreach (uint name in CoveredInSpidersStats)
            if (owner.TryGetValue(name, out int covered)) caster[name] = covered;
        return caster;
    }

    static double TotemDotSupportMore(IReadOnlyDictionary<uint, int> stats) =>
        Math.Max(0, 1 + stats.GetValueOrDefault(Stat.SupportTotemDamagePlusPctFinal) / 100d)
        * Math.Max(0, 1 + stats.GetValueOrDefault(Stat.SupportAdditionalTotemDamagePlusPctFinal) / 100d)
        * Math.Max(0, 1 + stats.GetValueOrDefault(Stat.SupportCrabTotemDamagePlusPctFinal) / 100d);

    public static double? TotemCastSeconds(Player player, ushort skill) => TotemCastSeconds(player, skill, 0);

    static double? TotemCastSeconds(Player player, TotemState.Totem totem, double now) =>
        TotemCastSeconds(player, totem.SkillId,
            AllyArcaneSurges.TryGetValue(totem, out var surge) && surge.Area == player.Area
                ? StrongestArcaneSurge(surge.Instances, now).CastSpeed : 0, totem.Ailments.ActionFactor(now));

    static int TotemAdditiveCastSpeedPct(Player player, TotemState.Totem totem, double now,
        IReadOnlyDictionary<uint, int> own)
    {
        var owner = CharacterPlayerStats(player);
        int arcaneSurge = AllyArcaneSurges.TryGetValue(totem, out var surge) && surge.Area == player.Area
            ? StrongestArcaneSurge(surge.Instances, now).CastSpeed : 0;
        return CastSpeedPct(owner) - GolemStat(owner, Stat.ArcaneSurgeCastSpeedPlusPct)
            + GolemStat(own, Stat.BaseCastSpeedPlusPct)
            + owner.GetValueOrDefault(Stat.TotemSkillCastSpeedPlusPct) + own.GetValueOrDefault(Stat.TotemSkillCastSpeedPlusPct)
            + arcaneSurge
            + TaggedCastSpeedBonusPct(player, totem.EffectRow, owner.GetValueOrDefault, own.GetValueOrDefault);
    }

    static double? TotemCastSeconds(Player player, ushort skill, int arcaneSurgeCastSpeed, double actionRate = 1)
    {
        var gem = SupportedSkill(player, skill);
        if (SkillsFor(player).IsAttack(gem.Effect)) return TotemAttackSeconds(player, skill);
        if (SkillsFor(player).EffectId(gem.Effect) == WitheringStepEffect) return TickSeconds;
        var owner = TotemCasterStats(CharacterPlayerStats(player));
        var stats = MergeSkillStats(owner, gem.Stats);
        int Get(uint key) => stats.GetValueOrDefault(key);
        // is_totem describes the placement skill. The proxy casts the underlying spell with its support penalty.
        int Read(uint name) => name == Stat.IsTotem ? 0 : Get(name);
        int speed = FinalCastSpeedPct(Read, player,
            CastSpeedPct(owner) - GolemStat(owner, Stat.ArcaneSurgeCastSpeedPlusPct)
            + GolemStat(gem.Stats, Stat.BaseCastSpeedPlusPct) + Get(Stat.TotemSkillCastSpeedPlusPct) + arcaneSurgeCastSpeed
            + TaggedCastSpeedBonusPct(player, gem.Effect, owner.GetValueOrDefault, gem.Stats.GetValueOrDefault));
        return SpellCastTiming.ForSkill(SkillsFor(player), gem.Effect, speed)?.DurationMilliseconds is int ms
            ? Math.Max(TickSeconds, ms / 1000d / TotemActionSpeedFactor(actionRate, owner)) : null;
    }

    // The creation record precedes activation. Once a totem exists its proxy follows its own buff changes.
    static int? TotemProxySpeed(Player player, int effect, ushort skill, TotemState.Totem? totem, double now)
    {
        if (SkillsFor(player).IsAttack(effect)) return null;
        var duration = totem is null ? TotemCastSeconds(player, skill) : TotemCastSeconds(player, totem, now);
        return duration is double seconds
            ? (int)Math.Round(100 * (SkillsFor(player).CastTimeMs(effect) / (seconds * 1000) - 1)) : null;
    }

    static void RefreshTotemProxySpeed(Player player, TotemState.Totem totem, double now)
    {
        if (totem.GrantedId == 0 || !totem.Alive(now) || player.Closed || player.LeavingArea
            || SupportedSkill(player, totem.SkillId).Effect != totem.EffectRow) return;
        if (TotemProxySpeed(player, totem.EffectRow, totem.SkillId, totem, now) is int speed)
            player.Area.Delta.Add(totem.Id, InstanceEntities.SkillStatsUpdate(totem.Id, totem.GrantedId, 0,
                [(Stat.CastSpeedPlusPct, speed)]));
    }

    public static GrantedSkill? TotemProxy(Player player, ushort skill)
    {
        var gem = SupportedSkill(player, skill);
        var payload = new Dictionary<uint, int>(gem.Stats);
        foreach (uint name in new[] { Stat.IsTotem, Stat.BaseSkillIsTotemified, Stat.SkillIsTotemified })
            payload[name] = 0;
        foreach (var (name, value) in new[] { (Stat.UsesNoMana, 1), (Stat.ManaCost, 0),
            (Stat.BaseSpellCastTimeMs, SkillsFor(player).CastTimeMs(gem.Effect)),
            (Stat.VirtualBaseSpellCastTimeMs, SkillsFor(player).CastTimeMs(gem.Effect)) })
            if (name is var key) payload[key] = value;
        // A totem casts from where it stands. A crab's approach is a separate Move action; the client
        // must not start a second walk when it receives the actual cast.
        payload[Stat.SkillIsNonPathing] = 1;
        if (IsRighteousFireTotem(SkillsFor(player).EffectId(gem.Effect)))
            payload[Stat.ActiveSkillAreaOfEffectRadius] = RighteousFireTotemRadius(player, gem);
        else if (IsDarkBargain(player, gem.Effect))
            payload[Stat.ActiveSkillAreaOfEffectRadius] = SkillRadius(player, gem.Stats, spell: true, gem.Effect);
        else if (SpellTotemNova(player, gem.Effect) || IsVortex(SkillsFor(player).EffectId(gem.Effect))
            || IsGroundBladeBlast(SkillsFor(player).EffectId(gem.Effect))
            || IsBladeBlastOfUnloading(SkillsFor(player).EffectId(gem.Effect)) || GlacialCascadeEffect(SkillsFor(player).EffectId(gem.Effect))
            || IsVoltaxicBurst(SkillsFor(player).EffectId(gem.Effect)))
            payload[Stat.ActiveSkillAreaOfEffectRadius] = SkillRadius(player, gem.Stats, spell: true, gem.Effect);
        else if (ShockNovaEffect(SkillsFor(player).EffectId(gem.Effect)))
            payload[Stat.ActiveSkillAreaOfEffectRadius] = SkillRadius(player, 26, gem.Stats, spell: true, gem.Effect);
        else if (CurseCatalog.Hex(SkillsFor(player).EffectId(gem.Effect)))
            payload[Stat.ActiveSkillAreaOfEffectRadius] = CurseRadius(player, skill, aura: false, gem);
        else if (IsWaveOfConviction(SkillsFor(player).EffectId(gem.Effect)))
        {
            var caster = TotemCasterStats(CharacterPlayerStats(player));
            var area = SkillAreaStats(player, gem.Stats, gem.Effect, caster);
            double duration = SkillDurationModifiers.Seconds(gem.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                caster.GetValueOrDefault, gem.Stats.GetValueOrDefault, DurationKinds(player, gem.Effect));
            payload[Stat.SkillBehaviourVariation] = SkillsFor(player).BehaviourVariation(gem.Effect);
            payload[Stat.SkillEffectDuration] = (int)Math.Round(1000 * duration);
            payload[Stat.TotalSkillAreaOfEffectRadiusPlusPctIncludingFinal] = SkillArea.RadiusPercent(area.GetValueOrDefault, spell: true);
        }
        if (SkillsFor(player).IsNova(gem.Effect) && CharacterPlayerStats(player).GetValueOrDefault(Stat.NovaSpellsCastAtTargetLocation) != 0)
            payload[Stat.VirtualSelfTargetedSkillsTargetLocationInstead] = 1;
        if (TotemProxySpeed(player, gem.Effect, skill, null, 0) is int speed)
            payload[Stat.CastSpeedPlusPct] = speed;
        if (SkillsFor(player).IsAttack(gem.Effect))
            AddProxyAttackStats(player, payload, TotemCasterStats(CharacterPlayerStats(player)),
                TotemAttackSeconds(player, skill));
        var proxy = SkillsFor(player).FindByRow(0x4000, gem.Effect, gem.Level, [.. payload.Select(p => (p.Key, p.Value))]);
        return proxy is null ? null : proxy with { Parent = (player.Id, skill) };
    }

    /// <summary>The owner's weapon on an attack another actor plays for him (a ballista totem, a Mirage Archer): its
    /// weapon stats, type and attack rate, so the client finds the weapon's attack animation at that speed.</summary>
    static void AddProxyAttackStats(Player player, Dictionary<uint, int> payload, IReadOnlyDictionary<uint, int> caster,
        double attackSeconds)
    {
        foreach (var (key, value) in WeaponStats(player, WeaponFor(player), caster)) payload[key] = value;
        payload[Stat.MainHandAttackSpeedPlusPct] = (int)Math.Round(100 * (WeaponFor(player).AttackMs / (attackSeconds * 1000) - 1));
        payload[Stat.HundredTimesAttacksPerSecond] = (int)Math.Round(100 / attackSeconds);
        if (Stat.MainHandWeaponType is var weaponType)
            payload[weaponType] = WeaponTypeStats.Of(ActiveMainHand(player)?.Type?.Class);
    }

    public static bool SpellTotemCurrent(Player player, TotemState.Totem totem) =>
        SpellTotemSourceCurrent(player, totem, requireLivingTotem: true);

    static bool SpellTotemSourceCurrent(Player player, TotemState.Totem totem, bool requireLivingTotem)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0
            || requireLivingTotem && !totem.Alive(AreaTime(player))) return false;
        var source = GemSkillEffects(player).FirstOrDefault(g => g.Id == totem.SkillId);
        return source.Name is not null && source.Effect == totem.Effect && source.Gem == totem.SourceGem
            && SupportedSkill(player, totem.SkillId) is var supported && supported.Host == totem.SourceHost
            && (TotemSources.TryGetValue(totem, out var captured)
                ? SameLinkedSkillSource(captured.Skill, supported)
                    && (captured.Lifetime is null || player.GemSourceLifetimes.IsCurrent(captured.Lifetime))
                : supported.SourceGem is not null && totem.SourceItem is not null
                    && ReferenceEquals(PlayerInventories.GemIdentity(supported.SourceGem), PlayerInventories.GemIdentity(totem.SourceItem)))
            && GemSkillInstanceDisabled(player, totem.Effect, totem.SkillId) is null
            && TotemPathAvailable(player, totem.SkillId, totem.Effect)
            && IsTotemSkill(player, totem.SkillId);
    }

    public static void TickSpellTotemsLocked(Player player, List<byte> bytes)
    {
        var records = new WorldRecordBuilder(player, null);
        TickSpellTotemsLocked(player, records);
        bytes.AddRange(records.Bytes());
    }

    static bool SpellTotemTargetable(Player player, uint id, SpawnedMonster monster) =>
        TotemTargetable(monster) && !MonsterAsleep(player, id) && !monster.WorldHidden && !ArenaHazards.Untargetable(player, monster);

    static (int X, int Y) NonZeroTotemAim((int X, int Y) origin, (int X, int Y) aim) =>
        aim == origin ? (origin.X + 1, origin.Y) : aim;

    static void StopTotemChannel(Player player, TotemState.Totem totem, WorldRecordBuilder bytes)
    {
        if (TotemChannels.TryGetValue(totem, out var channel) && channel.Active)
        {
            EndStormBurstTotem(player, totem, totem.DiedAt ?? AreaTime(player));
            channel.Active = false;
            channel.ReaimNext = false;
            channel.PendingRelease = false;
            channel.IncinerateTarget = null;
            channel.IncineratePulses = 0;
            if (ScorchingRayAreas.TryGetValue(player.Area, out var rays)) rays.TotemBeams.Remove(totem);
            bytes.World(totem.Id, InstanceProtocol.ChannelFinished(totem.Id, channel.Sequence));
            if (channel.StageStat != 0)
                bytes.World(totem.Id, InstanceEntities.StatsUpdate(totem.Id, [(channel.StageStat, 0)]));
            if (channel.StageBuff != 0)
                player.Area.Buffs.Clear(totem.Id, channel.StageBuff, totem.Id);
        }
    }

    static bool AdvanceAimedTotemChannel(Player player, TotemState.Totem totem, WorldRecordBuilder bytes,
        double now, double interval, (int X, int Y) aim, out TotemChannel channel)
    {
        channel = TotemChannels.GetValue(totem, static _ => new());
        channel.UpdateHitFactor(SupportedSkill(player, totem.SkillId));
        totem.NextCast = now + interval;
        if (!channel.Active)
        {
            channel.Active = true;
            channel.Sequence = ++totem.Sequence;
            channel.StartedAt = now;
            channel.IncineratePulses = 0;
            channel.IncinerateTarget = null;
            channel.Pulses = 0;
            channel.StartingStages = 0;
            channel.Aim = aim;
            channel.StageStat = 0;
            channel.StageBuff = 0;
            channel.ReaimNext = false;
            channel.PendingRelease = false;
            bytes.World(totem.Id, InstanceProtocol.ActionStarted(totem.Id, totem.At.X, totem.At.Y, aim.X, aim.Y,
                0x4000, channel.Sequence, player.MonsterOrderFlags));
            return false;
        }
        if (channel.Aim != aim)
        {
            channel.Aim = aim;
            bytes.World(totem.Id, InstanceProtocol.ActionTarget(totem.Id, channel.Sequence, aim.X, aim.Y));
        }
        return true;
    }

    static (uint Id, SpawnedMonster? Monster, (int X, int Y) Pos) PickSpellTotemTarget(
        Player player, TotemState.Totem totem, double range, double now, bool preferSight, bool melee = false)
    {
        bool Targetable(uint id, SpawnedMonster m) =>
            (!melee || MonsterFlight.IsMeleeReachable(m)) && SpellTotemTargetable(player, id, m);

        var at = totem.At;
        double rangeSq = range * range;
        uint bestId = 0;
        SpawnedMonster? bestMonster = null;
        (int X, int Y) bestPos = default;
        long bestDistSq = long.MaxValue;
        int count = 0;
        foreach (var p in player.Area.MonstersNear(at, range))
        {
            if (!Targetable(p.Key, p.Value)) continue;
            var pos = p.Value.Walk.Position(now);
            long dx = pos.X - at.X, dy = pos.Y - at.Y;
            long distSq = dx * dx + dy * dy;
            if (distSq > rangeSq) continue;
            count++;
            if (distSq < bestDistSq)
            {
                bestId = p.Key;
                bestMonster = p.Value;
                bestPos = pos;
                bestDistSq = distSq;
            }
        }
        if (bestMonster is null) return default;
        if (!preferSight || count <= 1) return (bestId, bestMonster, bestPos);
        var session = ProjectilesFor(player);
        var origin = ProjectileSession.Vector(at);
        if (session.TraceTerrain(origin, ProjectileSession.Vector(bestPos)) is null)
            return (bestId, bestMonster, bestPos);
        var others = new List<(uint Id, SpawnedMonster Monster, (int X, int Y) Pos, long DistSq)>(count - 1);
        foreach (var p in player.Area.MonstersNear(at, range))
        {
            if (p.Key == bestId || !Targetable(p.Key, p.Value)) continue;
            var pos = p.Value.Walk.Position(now);
            long dx = pos.X - at.X, dy = pos.Y - at.Y;
            long distSq = dx * dx + dy * dy;
            if (distSq <= rangeSq) others.Add((p.Key, p.Value, pos, distSq));
        }
        others.Sort((a, b) => a.DistSq.CompareTo(b.DistSq));
        for (int i = 0; i < others.Count; i++)
        {
            var candidate = others[i];
            if (session.TraceTerrain(origin, ProjectileSession.Vector(candidate.Pos)) is null)
                return (candidate.Id, candidate.Monster, candidate.Pos);
        }
        return (bestId, bestMonster, bestPos);
    }

    static void ScheduleOfferingTotem(Player player, TotemState.Totem totem, string effectId, double range, double now,
        WorldRecordBuilder bytes)
    {
        var skill = SupportedSkill(player, totem.SkillId);
        var stats = CharacterPlayerStats(player);
        var corpse = FindOfferingCorpse(player, totem.At, now, range,
            GolemStat(stats, Stat.RaisedZombiesAreUsableAsCorpsesWhenAlive) > 0, minionSkill: true,
            cannotUseSpectreCorpses: GolemStat(skill.Stats, Stat.CannotUseSpectreCorpses) != 0);
        if (corpse is null && GolemStat(stats, Stat.OfferingSkillsDoNotRequireCorpses) == 0)
        {
            if (totem.Movement is not { } movement
                || !TryFollowOwnerCrabLocked(player, totem, movement, player.Walk.Position(now), now, bytes))
                totem.NextCast = now + .25;
            return;
        }
        if (TotemCastSeconds(player, totem, now) is not double seconds) return;

        var aim = corpse?.Walk.Position(now) ?? totem.At;
        uint target = corpse?.ObjectId ?? 0;
        ushort sequence = ++totem.Sequence;
        totem.NextCast = now + seconds;
        bytes.World(totem.Id, InstanceProtocol.ActionStarted(totem.Id, totem.At.X, totem.At.Y, aim.X, aim.Y,
            0x4000, sequence, player.MonsterOrderFlags, targetObjectId: target == 0 ? null : target));
        var session = ProjectilesFor(player);
        var lifetime = CombatLifetime;
        int castInterruption = totem.CastInterruption;
        bool Pending() => castInterruption == totem.CastInterruption && session.Active
            && ReferenceEquals(lifetime, CombatLifetime) && SpellTotemCurrent(player, totem);
        session.ScheduleContact(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast)), Pending, () =>
        {
            double release = ProjectileWorldTime(player);
            uint currentTarget = player.Area.Monsters.GetValueOrDefault(target) == corpse ? target : 0;
            StartOfferingLocked(player, totem.SkillId, skill, effectId, aim, currentTarget, release, totem: totem);
        });
    }

    static (int X, int Y) CrabFollowCellLocked(Player player, TotemState.Totem totem, (int X, int Y) owner)
    {
        int size = Math.Max(0, totem.BodySize);
        int radius = Math.Max(4, size + LivingCollision.PlayerSize + 2);
        bool Floor(int x, int y) => player.Layout.WalkableFor(x, y, size) && !player.Barrier.Contains((x, y));
        var blockers = player.MonsterPlacementBlockers(totem.Id);
        int w = player.Layout.GridW > 0 ? player.Layout.GridW : int.MaxValue;
        int h = player.Layout.GridH > 0 ? player.Layout.GridH : int.MaxValue;
        ReadOnlySpan<(int Dx, int Dy)> dirs =
            [(1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1)];
        int start = (int)(totem.Id % 8);
        for (int i = 0; i < 8; i++)
        {
            var (dx, dy) = dirs[(start + i) % 8];
            int cx = owner.X + dx * radius, cy = owner.Y + dy * radius;
            if (CollisionEscape.Clear((cx, cy), w, h, Floor, blockers, moverSize: size))
                return (cx, cy);
        }
        return NextToPlayer(player, size, totem.Id);
    }

    static bool TryOrderCrabMoveLocked(Player player, TotemState.Totem totem, TotemState.WalkState movement,
        (int X, int Y) to, double now, WorldRecordBuilder bytes, bool following, (int X, int Y)? fallbackToOwner = null)
    {
        int size = Math.Max(0, totem.BodySize);
        bool CanStand((int X, int Y) cell) => !player.Barrier.Contains(cell)
            && player.Layout.WalkableFor(cell.X, cell.Y, size);
        if (!CanStand(to))
        {
            var nearTo = player.Layout.Near(to);
            if (CanStand(nearTo)) to = nearTo;
            else if (fallbackToOwner is { } fb && CanStand(fb)) to = fb;
            else return false;
        }
        var walk = movement.Path;
        var from = walk.Position(now);
        if (to == from) return false;
        bool lockstep = player.Connection.LockstepClient;
        if (lockstep && !LockstepTakesMove(from, to)) return false;
        var saved = walk.Save();
        var start = walk.Order(to.X, to.Y, now);
        if (walk.Destination == start && fallbackToOwner is { } owner && owner != to && owner != from
            && CanStand(owner) && (!lockstep || LockstepTakesMove(from, owner)))
        {
            walk.Restore(saved);
            start = walk.Order(owner.X, owner.Y, now);
            to = owner;
        }
        if (walk.Destination == start || (lockstep && !LockstepTakesMove(start, to)))
        {
            walk.Restore(saved);
            return false;
        }
        var track = CrabWalkTracks.GetValue(totem, static _ => new());
        track.Following = following;
        track.LastGoal = to;
        track.NextMove = now + CrabFollowRepathSeconds;
        bytes.World(totem.Id, InstanceProtocol.ActionStarted(totem.Id, start.X, start.Y, to.X, to.Y,
            0x2909, ++totem.Sequence, player.MonsterOrderFlags));
        return true;
    }

    static bool TryFollowOwnerCrabLocked(Player player, TotemState.Totem totem, TotemState.WalkState movement,
        (int X, int Y) ownerAt, double now, WorldRecordBuilder bytes, bool repathWhileMoving = false)
    {
        if (Dist(totem.At, ownerAt) <= CrabFollowDistance) return false;
        var track = CrabWalkTracks.GetValue(totem, static _ => new());
        if (now < track.NextMove) return false;
        var goal = CrabFollowCellLocked(player, totem, ownerAt);
        if (repathWhileMoving && Dist(track.LastGoal, goal) < CrabFollowRepathDrift)
        {
            // Goal unchanged: wait a full repath interval before rebuilding the blocker frame again.
            track.NextMove = now + CrabFollowRepathSeconds;
            return false;
        }
        if (TryOrderCrabMoveLocked(player, totem, movement, goal, now, bytes, following: true, fallbackToOwner: ownerAt))
            return true;
        track.NextMove = now + 0.5;
        return false;
    }

    static void TickSpellTotemsLocked(Player player, WorldRecordBuilder bytes)
    {
        double now = AreaTime(player);
        foreach (var totem in player.Totems.Living(now).Where(t => t.Effect >= 0).ToArray())
        {
            if (!SpellTotemCurrent(player, totem))
            {
                totem.DiedAt = now;
                player.RemoveBlocker(totem.Id);
                StopTotemChannel(player, totem, bytes);
                TotemChannels.Remove(totem);
                CrabWalkTracks.Remove(totem);
                RetireWinterOrbTotem(player, totem);
                player.ProjectileRuntime?.RetireTotemStormCall(totem);
                MarkPlayerStats(player, PlayerStatStep.TotemAura);
                PresentNearby(player);
                continue;
            }
            var movement = totem.Movement;
            if (player.Paused || now < totem.NextCast || now < totem.StunnedUntil) continue;
            // A lockstep client's totem exists from the end of the frame its create is written in: no order before that.
            if (player.Connection.LockstepClient && !player.Connection.WorldOutput.PublishedObject(totem.Id).IsReady) continue;
            if (movement is not null)
            {
                var ownerAt = player.Walk.Position(now);
                if (Dist(totem.At, ownerAt) > CrabLeashRange)
                {
                    var at = NextToPlayer(player, totem.BodySize, totem.Id);
                    StopTotemChannel(player, totem, bytes);
                    totem.Relocate(at);
                    if (CrabWalkTracks.TryGetValue(totem, out var leashTrack)) { leashTrack.Following = false; leashTrack.NextMove = now; }
                    bytes.World(totem.Id, InstanceProtocol.Teleport(totem.Id, at.X, at.Y, worldZ: InstanceProtocol.FollowTerrainZ));
                    continue;
                }
                if (movement.Path.Moving(now))
                {
                    if (CrabWalkTracks.TryGetValue(totem, out var moveTrack) && moveTrack.Following && now >= moveTrack.NextMove)
                        TryFollowOwnerCrabLocked(player, totem, movement, ownerAt, now, bytes, repathWhileMoving: true);
                    continue;
                }
                if (CrabWalkTracks.TryGetValue(totem, out var idleTrack)) idleTrack.Following = false;
            }
            // The paid volley is released, or its cast has not released yet: nothing more to cast.
            if (totem.VolleyReleased
                || TotemVaalVolleys.TryGetValue(totem, out var paid) && ProjectilesFor(player).Runtime.Now < paid.Due)
            {
                if (movement is not null) TryFollowOwnerCrabLocked(player, totem, movement, player.Walk.Position(now), now, bytes);
                continue;
            }
            // Focused Ballista: due, but no owner attack to spend, no attack. It spends one when due, found a target or not.
            if (!FocusedBallistaMayAttack(player, totem)) continue;
            using var distillerScope = TotemDistillers.TryGetValue(totem, out var distiller) ? new MasterDistillerScope(distiller) : null;
            double range = TotemTargetRange(player, totem.SkillId);
            var gem = GemSkillEffects(player).First(g => g.Id == totem.SkillId);
            string effect = SkillsFor(player).EffectId(gem.Effect) ?? "";
            if (IsWinterOrb(effect))
            {
                TickWinterOrbTotem(player, totem, range, now, bytes, gem.Gem);
                continue;
            }
            if (effect is CorpseBodyswapEffect or BodyswapTriggeredEffect)
            {
                CastCorpseBodyswapTotem(player, totem, now, bytes);
                if (movement is not null && now >= totem.NextCast)
                    TryFollowOwnerCrabLocked(player, totem, movement, player.Walk.Position(now), now, bytes);
                continue;
            }
            if (VoidSphereEffect(effect) && player.ProjectileRuntime is { Active: true } sphereRuntime
                && sphereRuntime.HasVoidSphere(totem.Id))
            {
                if (movement is not null) TryFollowOwnerCrabLocked(player, totem, movement, player.Walk.Position(now), now, bytes);
                continue;
            }
            if (effect == "OrbOfStorms" && player.ProjectileRuntime is { Active: true } stormRuntime
                && stormRuntime.HasStormOrb(totem.Id))
            {
                if (movement is not null) TryFollowOwnerCrabLocked(player, totem, movement, player.Walk.Position(now), now, bytes);
                continue;
            }
            if (IsOfferingEffect(effect))
            {
                ScheduleOfferingTotem(player, totem, effect, range, now, bytes);
                continue;
            }
            if (effect == BodyswapSacrificeEffect)
            {
                ScheduleBodyswapTotem(player, totem, now, bytes);
                if (movement is not null && now >= totem.NextCast)
                    TryFollowOwnerCrabLocked(player, totem, movement, player.Walk.Position(now), now, bytes);
                continue;
            }
            Action<Player, TotemState.Totem, double, double, WorldRecordBuilder>? tickAimedChannel =
                IsFlameblastGem(effect) ? TickFlameblastTotem
                : IsDivineIre(player, gem.Effect) ? TickDivineIreTotem
                : IsIncinerate(effect) ? TickIncinerateTotem
                : IsLightningTendrils(effect) ? TickLightningTendrilsTotem
                : null;
            if (tickAimedChannel is not null && (movement is null
                || TotemChannels.TryGetValue(totem, out var aimedState) && aimedState.Active))
            {
                tickAimedChannel(player, totem, range, now, bytes);
                continue;
            }
            bool daggerDetonation = effect == BladeBlastDaggerDetonation;
            bool warchief = effect == VaalAncestralWarchiefEffect;
            var supported = SupportedSkill(player, totem.SkillId);
            bool earthbreaker = GolemStat(supported.Stats, Stat.SupportTotemTypeOverrideToSupportSlamAncestor) != 0;
            if (warchief && !VaalWarchiefInRange(player, totem, now)) continue;
            if (earthbreaker && !EarthbreakerInRange(player, totem, now)) continue;
            // Earthbreaker's totem targets ignore the slam skill's action distance (totem_targets_ignoring_action_distance).
            if (earthbreaker && GolemStat(supported.Stats, Stat.TotemTargetsIgnoringActionDistance) == 0
                && ClassAttackReach(player, supported.Effect, supported.Stats, AttackHand.Main, targeted: true) is int slamReach and > 0)
                range = Math.Min(range, slamReach);
            var summon = TotemSummon(player, gem.Effect);
            var golem = GolemData.Find(effect);
            bool nova = SpellTotemNova(player, gem.Effect);
            bool zone = effect is FrostShieldEffect or SigilOfPowerEffect;
            bool darkBargain = IsDarkBargain(player, gem.Effect);
            bool desecrate = IsDesecrateEffect(effect);
            bool detonateDead = DetonateDeadEffect(effect);
            bool affliction = IsAfflictionEffect(effect);
            bool cremation = CremationEffect(effect);
            bool fallingStorm = IsFallingStorm(player, gem.Effect);
            bool nativeChannel = effect == WitherEffect || NativeProjectileTotem(player, gem.Effect) || IsStormBurst(effect) || IsScorchingRay(effect);
            if (effect == WitheringStepEffect)
                range = Math.Min(range, SkillRadius(player, WitheringStepBaseRadius, SupportedSkill(player, totem.SkillId).Stats, spell: true, gem.Effect));
            bool righteousFire = IsRighteousFireTotem(effect);
            int burnRadius = 0;
            if (righteousFire)
            {
                RighteousFireTotems.TryGetValue(totem, out var burning);
                if (movement is null && (burning is not null || totem.Life <= 1)) continue;
                burnRadius = burning?.Radius ?? RighteousFireTotemRadius(player, supported);
                range = Math.Min(range, burnRadius);
            }
            else if (effect == TrarthanBargain)
                range = Math.Min(range, SkillRadius(player, SupportedSkill(player, totem.SkillId).Stats, spell: true, gem.Effect));
            else if (IsBloodTendrils(effect))
                range = Math.Min(range, BloodTendrilReach);
            else if (IsFlameSurgeTotemSpell(effect))
            {
                var own = SupportedSkill(player, totem.SkillId).Stats;
                range = Math.Min(range, SkillRadius(player, 30 + own.GetValueOrDefault(Stat.ActiveSkillBaseAreaLengthPlus),
                    own, spell: true, gem.Effect));
            }
            else if (effect is "ShockNova" or "ShockNovaRoyale")
                range = Math.Min(range, SkillRadius(player, 26, SupportedSkill(player, totem.SkillId).Stats, spell: true, gem.Effect));
            else if (effect == VaalPowerSiphonEffect)
            {
                // Its volley shoots only at enemies its projectiles reach: a farther target would be cast at for nothing.
                var playerStats = CharacterPlayerStats(player);
                range = Math.Min(range, ClientDrawnRange(key =>
                    playerStats.GetValueOrDefault(key) + supported.Stats.GetValueOrDefault(key)));
            }
            bool brandsurge = IsBrandsurge(player, gem.Effect);
            var surgeAim = brandsurge ? BrandsurgeTotemAim(player, totem.At, range, now) : null;
            if (brandsurge && surgeAim is null)
            {
                if (movement is not null) TryFollowOwnerCrabLocked(player, totem, movement, player.Walk.Position(now), now, bytes);
                continue;
            }
            FormationTargets.TryGetValue(totem, out var formation);
            bool preferSight = !nova && summon is null && golem is null;
            var target = formation is null && !zone && !brandsurge
                ? PickSpellTotemTarget(player, totem, Math.Max(range, movement?.AggroRange ?? 0), now, preferSight, melee: warchief || earthbreaker)
                : default;
            if (movement is not null && target.Monster is not null)
            {
                if (nova && !daggerDetonation)
                    range = Math.Min(range, SkillRadius(player, SupportedSkill(player, totem.SkillId).Stats, spell: true, gem.Effect));
                int reach = Math.Max(1, (int)range);
                int tolerance = preferSight ? 0 : -1;
                if (!ClientPathfinder.InReach(totem.At, target.Pos, 0, reach, tolerance, player.Layout.Sight, 1))
                {
                    var walk = movement.Path;
                    var saved = walk.Save();
                    var (start, end, _) = walk.Approach(target.Pos.X, target.Pos.Y, Math.Max(1, reach - 1), now, tolerance);
                    if (player.Connection.LockstepClient && start != end && !LockstepTakesMove(start, end) && reach > 4)
                    {
                        walk.Restore(saved);
                        (start, end, _) = walk.Approach(target.Pos.X, target.Pos.Y, Math.Max(1, reach - 4), now, tolerance);
                    }
                    walk.Restore(saved);
                    if (start != end && TryOrderCrabMoveLocked(player, totem, movement, end, now, bytes, following: false))
                        continue;
                    // Try again if something moved and opened a route.
                    totem.NextCast = now + .25;
                    continue;
                }
            }
            if (righteousFire)
            {
                if (target.Monster is not null)
                    TryStartRighteousFireTotem(player, totem, supported, burnRadius, bytes);
                else if (movement is not null)
                    TryFollowOwnerCrabLocked(player, totem, movement, player.Walk.Position(now), now, bytes);
                continue;
            }
            if (tickAimedChannel is not null)
            {
                tickAimedChannel(player, totem, range, now, bytes);
                if (target.Monster is null && movement is not null)
                    TryFollowOwnerCrabLocked(player, totem, movement, player.Walk.Position(now), now, bytes);
                continue;
            }
            bool cloneArrow = effect.StartsWith("BlinkArrow", StringComparison.Ordinal)
                || effect.StartsWith("MirrorArrow", StringComparison.Ordinal);
            // Affliction targets the totem's own nearby minions, not the hostile it picked as a cast target.
            var aim = surgeAim ?? formation?.At ?? (nova || target.Monster is null || affliction ? totem.At : target.Pos);
            if (daggerDetonation && target.Monster is not null)
                aim = SpellCentre(player, gem.Effect, totem.At, target.Pos);
            if (!nova && summon is null && golem is null) aim = NonZeroTotemAim(totem.At, aim);
            // Targetless casts need a real state: Desecrate creates corpses anywhere; Detonate Dead and corpse
            // Cremation need a usable corpse; Affliction needs an eligible allied minion in the cast area.
            // Cremation of the Volcano, Dark Bargain and Firestorm fall back to the ordinary enemy-target guard
            // so a totem never drains itself or casts into empty air out of combat.
            bool volcano = effect == "CremationAltY";
            bool afflictionState = affliction
                && AfflictionTargetsMinionLocked(player, supported, aim, now);
            bool corpseState = detonateDead && TotemDetonateDeadCorpseNearLocked(player, totem.At, effect, range, now)
                || cremation && !volcano && PlacedCremationCorpseNearLocked(player, totem.At, now);
            bool stateReady = (!affliction || afflictionState) && (!(detonateDead || cremation) || volcano || corpseState);
            bool targetless = desecrate || affliction && afflictionState
                || (detonateDead || cremation) && corpseState;
            if (!stateReady
                || cloneArrow && target.Monster is null
                || (surgeAim is null && formation is null && target.Monster is null && summon is null && golem is null && !zone && !targetless)
                || TotemCastSeconds(player, totem, now) is not double seconds)
            {
                if (nativeChannel) StopTotemChannel(player, totem, bytes);
                if (movement is not null) TryFollowOwnerCrabLocked(player, totem, movement, player.Walk.Position(now), now, bytes);
                continue;
            }
            uint summonTarget = 0;
            if (summon is { Corpse: true } && SummonNeedsCorpse(summon, PlayerStatValues(player)))
            {
                var spell = SupportedSkill(player, totem.SkillId);
                if (SummonCorpse(player, totem.At, 0, range,
                    GolemStat(spell.Stats, Stat.CannotUseSpectreCorpses) != 0, family: summon.Family) is not { } corpse)
                {
                    if (movement is not null) TryFollowOwnerCrabLocked(player, totem, movement, player.Walk.Position(now), now, bytes);
                    continue;
                }
                summonTarget = player.Area.Monsters.First(p => ReferenceEquals(p.Value, corpse)).Key;
                aim = corpse.Walk.Position(now);
            }
            else if (summon?.Family is "AnimatedWeapon" or "AnimatedGuardian")
            {
                if (AnimatedItems(player, summon, SupportedSkill(player, totem.SkillId), totem.At, 0, null, range) is not { } source
                    || summon.Family == "AnimatedGuardian" && source.Ground is null
                        && player.Summons.Fighters.Values.Any(g => g.Definition.Kind == summon.Family && !g.Monster.Dead))
                {
                    if (movement is not null) TryFollowOwnerCrabLocked(player, totem, movement, player.Walk.Position(now), now, bytes);
                    continue;
                }
                summonTarget = source.Id;
                aim = source.Ground is { } item ? (item.GridX, item.GridY) : source.BladeAt ?? totem.At;
            }
            else if (effect == "VaalAnimateWeapon")
            {
                var spell = SupportedSkill(player, totem.SkillId);
                if (VaalWeaponSources(player, spell, totem.At, range)
                    .MinBy(source => Dist(totem.At, source.At)) is not { } candidate) continue;
                aim = candidate.At;
            }
            if (CooldownForSkill(player, totem.SkillId) is { } cooldown)
            {
                totem.Cooldown ??= new(now, cooldown.RecoveryRate);
                if (!totem.Cooldown.TryUse(now, cooldown))
                {
                    if (nativeChannel) StopTotemChannel(player, totem, bytes);
                    if (movement is not null) TryFollowOwnerCrabLocked(player, totem, movement, player.Walk.Position(now), now, bytes);
                    continue;
                }
            }
            var session = ProjectilesFor(player);
            ushort sequence = ++totem.Sequence;
            int scourgeStages = totem.Ballista && IsChannelledScourgeArrow(gem.Effect)
                ? ScourgeMaxStages(SupportedSkill(player, totem.SkillId)) : 0;
            totem.NextCast = now + seconds * Math.Max(1, scourgeStages);
            bool arc = ArcProxyEffect(effect);
            bool hexblast = IsHexblastEffect(effect);
            bool shockNova = ShockNovaEffect(effect);
            bool cascade = GlacialCascadeEffect(effect);
            var curse = CurseCatalog.All.GetValueOrDefault(effect);
            bytes.World(totem.Id, InstanceProtocol.ActionStarted(totem.Id, totem.At.X, totem.At.Y, aim.X, aim.Y,
                0x4000, sequence, player.MonsterOrderFlags, targetObjectId: arc || hexblast || curse?.Mark == true ? target.Id : null));
            if (nativeChannel || scourgeStages > 0)
            {
                var channel = TotemChannels.GetValue(totem, static _ => new());
                channel.Active = true;
                channel.Sequence = sequence;
                channel.UpdateHitFactor(SupportedSkill(player, totem.SkillId));
            }
            var lifetime = CombatLifetime;
            int castInterruption = totem.CastInterruption;
            bool Current() => session.Active && ReferenceEquals(lifetime, CombatLifetime) && SpellTotemCurrent(player, totem);
            bool Pending() => castInterruption == totem.CastInterruption && Current();
            if (zone)
            {
                session.ScheduleContact(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast)), Pending,
                    () => CreateZoneSpell(player, effect, totem.SkillId, totem.At, Current, fromProxy: true));
                continue;
            }
            if (darkBargain)
            {
                var aimAt = target.Monster is not null ? target.Pos : totem.At;
                ScheduleDarkBargainTotem(player, session, totem, aimAt, sequence, Current,
                    pending: () => castInterruption == totem.CastInterruption);
                continue;
            }
            if (desecrate)
            {
                var aimAt = aim;
                session.ScheduleContact(ProjectileRuntime.Time(totem.NextCast), Pending, () =>
                    session.Enqueue(async () =>
                    {
                        if (Pending())
                            await Desecrate(player, totem.SkillId, aimAt, Current, triggered: true, totem: true,
                                casterAt: totem.At);
                    }));
                continue;
            }
            if (cremation)
            {
                session.ScheduleTotemCremation(totem, sequence, aim, totem.NextCast, Current,
                    pending: () => castInterruption == totem.CastInterruption);
                continue;
            }
            if (affliction)
            {
                var castAim = aim;
                session.ScheduleContact(ProjectileRuntime.Time(totem.NextCast), Pending, () =>
                    session.Enqueue(() =>
                    {
                        if (Pending()) ReleaseAffliction(player, SupportedSkill(player, totem.SkillId), castAim, Current);
                        return Task.CompletedTask;
                    }));
                continue;
            }
            if (detonateDead)
            {
                long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast));
                // Vaal Detonate Dead is one-shot: the placement already paid for its stored Vaal use.
                if (effect == "VaalDetonateDead") totem.NextCast = double.PositiveInfinity;
                session.ScheduleContact(due, Pending, () =>
                {
                    if (!Current()) return;
                    var spell = SupportedSkill(player, totem.SkillId);
                    var caster = TotemCasterStats(CharacterPlayerStats(player));
                    double totemMore = Math.Max(0, 1 + spell.Stats.GetValueOrDefault(Stat.SupportTotemDamagePlusPctFinal) / 100d);
                    session.ScheduleDetonateDeadSequence(totem.SkillId, spell, effect, totem.At,
                        ProjectileWorldTime(player), caster, playerConsumes: false, Current,
                        (at, radius, when) => TotemNovaLocked(player, session, totem, at, radius, sequence),
                        (skill, corpse, at, radius, when) =>
                            session.ApplyCorpseExplosion(skill, corpse.MaxLife, at, radius, when, totem: true, more: totemMore));
                });
                continue;
            }
            if (brandsurge)
            {
                var spell = SupportedSkill(player, totem.SkillId);
                session.ScheduleContact(ProjectileRuntime.Time(totem.NextCast), Pending, () => session.Enqueue(
                    async () =>
                    {
                        if (Pending()) await ReleaseBrandsurge(player, totem.SkillId, spell, aim, Current, totem: totem);
                    }));
                continue;
            }
            if (warchief)
            {
                session.Runtime.Schedule(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast)), () =>
                {
                    if (Pending())
                        ReleaseVaalWarchiefSlam(player, session, totem, aim, sequence);
                });
                continue;
            }
            if (earthbreaker)
            {
                session.Runtime.Schedule(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast)), () =>
                {
                    if (Pending())
                        ReleaseEarthbreakerSlam(player, session, totem, aim, sequence);
                });
                continue;
            }
            if (VaalMinionTotem(effect))
            {
                long due = ProjectileRuntime.Time(totem.NextCast);
                totem.NextCast = double.PositiveInfinity;
                session.ScheduleContact(due, Pending, () =>
                    session.Enqueue(async () =>
                    {
                        if (Pending()) await ReleaseVaalMinions(player, totem.SkillId, aim, Current);
                    }));
                continue;
            }
            if (summon is not null || golem is not null)
            {
                session.Runtime.Schedule(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast)), () =>
                {
                    if (!Pending()) return;
                    session.Enqueue(async () =>
                    {
                        if (!Pending()) return;
                        if (summon is not null)
                            await CastSummon(player, totem.SkillId, summon, aim,
                                summonTarget, player.ActionInterruptionGeneration, Current, triggered: true, playerConsumesCorpse: false);
                        else await CastGolem(player, totem.SkillId, golem!, aim,
                            player.ActionInterruptionGeneration, Current, triggered: true, casterAt: totem.At);
                    });
                });
                continue;
            }
            if (effect == VaalReapEffect)
            {
                long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast));
                totem.NextCast = double.PositiveInfinity;
                session.ScheduleContact(due, Pending, () =>
                {
                    var spell = SupportedSkill(player, totem.SkillId);
                    var caster = TotemCasterStats(CharacterPlayerStats(player));
                    double at = ProjectileWorldTime(player);
                    var centre = target.Monster is { Dead: false, Life: > 0 } enemy
                        && player.Area.Monsters.GetValueOrDefault(target.Id) == enemy ? enemy.Walk.Position(at) : aim;
                    int radius = SkillRadius(player, SkillArea.BaseRadius(effect, spell.Stats.GetValueOrDefault), spell.Stats,
                        spell: true, gem.Effect, caster);
                    double more = BloodChargeDamageMore(player, spell.Stats.GetValueOrDefault);
                    PlaceVaalReapGround(player, session, spell, totem.SkillId, caster, centre, radius, more, at, totem: true);
                    TotemNovaLocked(player, session, totem, centre, radius, sequence, damageMore: more);
                });
                continue;
            }
            if (effect == VaalBladeVortexEffect)
            {
                long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast));
                // This proxy was paid for at placement and has one Vaal cast.
                totem.NextCast = double.PositiveInfinity;
                session.ScheduleContact(due, Pending, () =>
                {
                    var spell = SupportedSkill(player, totem.SkillId);
                    var critical = CaptureSkillCriticalRoll(player, totem.SkillId);
                    session.ReleaseVaalBladeVortex(spell, TotemCasterStats(CharacterPlayerStats(player)), totem.At, Current,
                        (at, radius) => TotemNovaLocked(player, session, totem, at, radius, sequence, sharedCritical: critical));
                });
                continue;
            }
            if (IsBladeVortex(effect))
            {
                session.ScheduleContact(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast)), Pending, () =>
                {
                    var spell = SupportedSkill(player, totem.SkillId);
                    int variation = SentSkillStat(player, totem.SkillId, Stat.SkillArtVariation, totem.Effect)
                        ?? SkillArtBase.Variation(SkillsFor(player), gem.Effect, WornSkillArt(player, gem.Gem),
                            spell.Stats.GetValueOrDefault(Stat.SkillArtVariation));
                    session.ReleaseBladeVortex(totem.Id, totem.SkillId, variation, spell, TotemCasterStats(CharacterPlayerStats(player)), Current,
                        (radius, scale, critIncrease, critMulti) => TotemNovaLocked(player, session, totem, totem.At, radius + BladeVortexSizeReach, sequence,
                            damageMore: scale, extraCriticalIncrease: critIncrease,
                            targetFilter: (id, p) => BladeVortexReaches(player, totem.At, radius, id, p),
                            extraCriticalMultiplier: critMulti));
                });
                continue;
            }
            if (IsFrostblinkEffect(effect) || effect == "FrostblinkAltX")
            {
                long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast));
                var castAim = aim;
                uint? castTarget = target.Monster is not null ? target.Id : null;
                session.ScheduleContact(due, Pending, () =>
                {
                    var critical = CaptureSkillCriticalRoll(player, totem.SkillId);
                    var caster = TotemCasterStats(CharacterPlayerStats(player));
                    var spell = SupportedSkill(player, totem.SkillId);
                    ReleaseProxyFrostblink(player, session, gem, spell, totem.At, castAim, castTarget, Current, caster, 1,
                        (at, radius, more) => TotemNovaLocked(player, session, totem, at, radius, sequence,
                            damageMore: more, sharedCritical: critical),
                        to =>
                        {
                            totem.Relocate(to);
                            if (totem.Movement is null)
                                player.SetBlocker(totem.Id, to.X, to.Y, totem.BodySize);
                            session.World(totem.Id, InstanceProtocol.Teleport(totem.Id, to.X, to.Y,
                                worldZ: InstanceProtocol.FollowTerrainZ), "Frostblink totem landing");
                        });
                });
                continue;
            }
            if (IsFlameDashEffect(effect))
            {
                long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast));
                var castAim = aim;
                session.ScheduleContact(due, Pending, () =>
                {
                    var critical = CaptureSkillCriticalRoll(player, totem.SkillId);
                    var caster = TotemCasterStats(CharacterPlayerStats(player));
                    var spell = SupportedSkill(player, totem.SkillId);
                    ReleaseProxyFlameDash(player, session, gem, spell, totem.At, castAim, Current, caster, 1,
                        (from, to, radius) =>
                        {
                            double outer = Math.Ceiling(Dist(from, to)) + radius;
                            TotemNovaLocked(player, session, totem, to, outer, sequence, sharedCritical: critical,
                                covers: at => FlameDashPointToSegment(at, from, to) <= radius);
                        },
                        to =>
                        {
                            totem.Relocate(to);
                            if (totem.Movement is null)
                                player.SetBlocker(totem.Id, to.X, to.Y, totem.BodySize);
                            session.World(totem.Id, InstanceProtocol.Teleport(totem.Id, to.X, to.Y,
                                worldZ: InstanceProtocol.FollowTerrainZ), "Flame Dash totem landing");
                        }, totem: totem);
                });
                continue;
            }
            if (IsLightningWarpEffect(effect))
            {
                long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast));
                bool vaalWarp = effect == VaalLightningWarpEffect;
                totem.NextCast = double.PositiveInfinity;
                var castAim = aim;
                var secondsWarp = seconds;
                session.ScheduleContact(due, Pending, () =>
                {
                    var caster = TotemCasterStats(CharacterPlayerStats(player));
                    var critical = CaptureSkillCriticalRoll(player, totem.SkillId);
                    var spell = SupportedSkill(player, totem.SkillId);
                    bool released = ReleaseProxyLightningWarp(player, session, gem, spell, totem.At, castAim, Current,
                        caster, out _,
                        (at, radius) => TotemNovaLocked(player, session, totem, at, radius, sequence,
                            sharedCritical: critical),
                        (at, radius, targets) => TotemNovaLocked(player, session, totem, at, radius, sequence,
                            sharedCritical: critical, targetFilter: (id, _) => targets.ContainsKey(id)),
                        to =>
                        {
                            totem.Relocate(to);
                            if (totem.Movement is null)
                                player.SetBlocker(totem.Id, to.X, to.Y, totem.BodySize);
                            session.World(totem.Id, InstanceProtocol.Teleport(totem.Id, to.X, to.Y,
                                worldZ: InstanceProtocol.FollowTerrainZ), "Lightning Warp totem landing");
                        },
                        completed: () => { if (!vaalWarp) totem.NextCast = Math.Min(totem.NextCast, AreaTime(player)); });
                    if (!released && !vaalWarp)
                        totem.NextCast = Math.Min(totem.NextCast, AreaTime(player) + secondsWarp);
                });
                continue;
            }
            if (effect == VaalBlightEffect)
            {
                long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast));
                totem.NextCast = double.PositiveInfinity;
                var spell = SupportedSkill(player, totem.SkillId);
                var castAim = aim;
                var castAt = due / (double)ProjectileRuntime.QuantaPerSecond;
                session.ScheduleVaalBlight(totem.SkillId, spell, castAim, castAt,
                    () => castInterruption == totem.CastInterruption && Current(),
                    () => TotemCasterStats(CharacterPlayerStats(player)), 1,
                    () => SpellCentre(player, spell.Effect, totem.At, castAim), totem: true, waveCurrent: Current);
                continue;
            }
            if (effect == VaalFlameblastEffect)
            {
                long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast));
                totem.NextCast = double.PositiveInfinity;
                var critical = CaptureSkillCriticalRoll(player, totem.SkillId);
                var caster = TotemCasterStats(CharacterPlayerStats(player));
                var spell = SupportedSkill(player, totem.SkillId);
                var castAim = aim;
                var stageSeconds = seconds;
                session.ScheduleContact(due, Pending, () => ReleaseVaalFlameblast(player, session, gem, spell, castAim,
                    stageSeconds, Current, caster, (at, radius, hitMore, ailmentMore) =>
                        TotemNovaLocked(player, session, totem, at, radius, sequence, damageMore: hitMore,
                            ailmentDamageMore: ailmentMore, sharedCritical: critical)));
                continue;
            }
            if (effect == VaalRainOfArrowsEffect)
            {
                long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast));
                totem.NextCast = double.PositiveInfinity;
                var critical = CaptureSkillCriticalRoll(player, totem.SkillId);
                var caster = TotemCasterStats(CharacterPlayerStats(player));
                var spell = SupportedSkill(player, totem.SkillId);
                var castAim = aim;
                session.ScheduleContact(due, Pending, () => session.ReleaseVaalRainOfArrows(gem, castAim, sequence,
                    Current, spell, caster, critical, 1, null, totem: totem));
                continue;
            }
            if (effect == VaalFirestormEffect)
            {
                long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast));
                totem.NextCast = double.PositiveInfinity;
                var critical = CaptureSkillCriticalRoll(player, totem.SkillId);
                var caster = TotemCasterStats(CharacterPlayerStats(player));
                var spell = SupportedSkill(player, totem.SkillId);
                var castAim = aim;
                session.ScheduleContact(due, Pending, () => ReleaseVaalFirestorm(player, session, gem, spell, totem.At,
                    castAim, Current, caster, 1, (point, radius, more) =>
                        TotemNovaLocked(player, session, totem, point, radius, sequence, damageMore: more,
                            sharedCritical: critical), proxy: true, totem: totem));
                continue;
            }
            if (effect == VaalStormCallEffect)
            {
                long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast));
                totem.NextCast = double.PositiveInfinity;
                var critical = CaptureSkillCriticalRoll(player, totem.SkillId);
                var caster = TotemCasterStats(CharacterPlayerStats(player));
                var spell = SupportedSkill(player, totem.SkillId);
                var castAim = aim;
                session.ScheduleContact(due, Pending, () => ReleaseVaalStormCall(player, session, gem, spell, castAim,
                    Current, caster, 1, (at, radius, more) =>
                        TotemNovaLocked(player, session, totem, at, radius, sequence, damageMore: more,
                            sharedCritical: critical)));
                continue;
            }
            if (cloneArrow)
            {
                if (target.Monster is null) continue;
                long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast));
                var castAim = target.Monster.Walk.Position(now);
                session.ScheduleContact(due, Pending, () =>
                {
                    var spell = SupportedSkill(player, totem.SkillId);
                    var caster = TotemCasterStats(CharacterPlayerStats(player));
                    ReleaseProxyCloneArrow(player, session, totem.SkillId, spell, effect, totem.At, castAim, Current, caster,
                        to =>
                        {
                            totem.Relocate(to);
                            if (totem.Movement is null)
                                player.SetBlocker(totem.Id, to.X, to.Y, totem.BodySize);
                            session.World(totem.Id, InstanceProtocol.Teleport(totem.Id, to.X, to.Y,
                                worldZ: InstanceProtocol.FollowTerrainZ), "Blink Arrow totem landing");
                        });
                });
                continue;
            }
            if (effect == VaalIceNovaEffect)
            {
                long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast));
                totem.NextCast = double.PositiveInfinity;
                var critical = CaptureSkillCriticalRoll(player, totem.SkillId);
                var caster = TotemCasterStats(CharacterPlayerStats(player));
                var spell = SupportedSkill(player, totem.SkillId);
                session.ScheduleContact(due, Pending, () => ReleaseVaalIceNovaCore(player, session, gem, spell, totem.At,
                    Current, caster, 1, (victim, at, radius, more, onHit) =>
                        TotemNovaLocked(player, session, totem, at, radius, sequence, damageMore: more,
                            sharedCritical: critical, targetFilter: (id, _) => id == victim, onHit: onHit)));
                continue;
            }
            if (effect == VaalArcEffect)
            {
                long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast));
                totem.NextCast = double.PositiveInfinity;
                var critical = CaptureSkillCriticalRoll(player, totem.SkillId);
                var caster = TotemCasterStats(CharacterPlayerStats(player));
                var spell = SupportedSkill(player, totem.SkillId);
                uint preferred = target.Id;
                var castAim = aim;
                session.ScheduleContact(due, Pending, () => ReleaseVaalArcProxy(player, session, totem.SkillId, spell, totem.At,
                    castAim, preferred, Current, caster, 1, (victim, more, _) =>
                    {
                        if (!player.Area.Monsters.TryGetValue(victim, out var live)) return;
                        var at = live.Walk.Position(ProjectileWorldTime(player));
                        TotemNovaLocked(player, session, totem, at, 1, sequence, damageMore: more,
                            sharedCritical: critical, targetFilter: (id, _) => id == victim);
                    }));
                continue;
            }
            bool rain = totem.Ballista && BallistaRain(player, gem.Effect);
            if (arc || nova || shockNova || cascade || curse is not null)
            {
                session.Runtime.Schedule(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast)), () =>
                {
                    if (!Pending()) return;
                    if (curse is not null)
                    {
                        if (curse.Mark && player.Area.Monsters.GetValueOrDefault(target.Id) != target.Monster) return;
                        double releasedAt = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
                        var linked = SupportedSkill(player, totem.SkillId);
                        var caster = TotemCasterStats(CharacterPlayerStats(player));
                        ApplyCurseTargetsLocked(player, totem.SkillId, linked, curse, aim, target.Id, releasedAt, caster, fromPlacement: true);
                        session.Enqueue(() => EnemyDebuffsTick(player, releasedAt));
                    }
                    else if (effect == TrarthanBargain)
                    {
                        var skill = SupportedSkill(player, totem.SkillId);
                        long chaos = GainTrarthanRuin(player, totem.Id, 0x4000, skill.Stats, totem.Life, totem.MaxLife, out uint paid);
                        if (paid > 0)
                        {
                            totem.Life -= paid;
                            session.World(totem.Id, InstanceProtocol.LifeUpdate(totem.Id, totem.Life));
                        }
                        int radius = SkillRadius(player, skill.Stats, spell: true, skill.Effect);
                        TotemNovaLocked(player, session, totem, totem.At, radius, sequence, baseChaos: chaos);
                    }
                    else if (nova)
                    {
                        var stats = SupportedSkill(player, totem.SkillId).Stats;
                        int radius = SkillRadius(player, stats, spell: true, gem.Effect);
                        if (daggerDetonation)
                            TotemNovaLocked(player, session, totem, aim, radius, sequence);
                        else
                            ReleaseTotemNova(player, session, totem, radius, sequence,
                                SentSkillStat(player, totem.SkillId, Stat.SkillArtVariation, totem.Effect)
                                ?? SkillArtBase.Variation(SkillsFor(player), gem.Effect, WornSkillArt(player, gem.Gem),
                                    stats.GetValueOrDefault(Stat.SkillArtVariation)));
                    }
                    else if (shockNova)
                    {
                        double releasedAt = ProjectileWorldTime(player);
                        var at = target.Monster is { } live && player.Area.Monsters.GetValueOrDefault(target.Id) == live
                            && SpellTotemTargetable(player, target.Id, live) ? live.Walk.Position(releasedAt) : aim;
                        session.ReleaseTotemShockNova(totem, at, sequence, Current);
                    }
                    else if (cascade)
                        session.ReleaseTotemGlacialCascade(effect, totem, aim, sequence, Current);
                    else if (player.Area.Monsters.GetValueOrDefault(target.Id) == target.Monster)
                        ReleaseArcTotem(player, session, totem, target.Id, sequence, Current);
                });
                continue;
            }
            if (IsAbsolutionHitSpell(player, gem.Effect))
            {
                var spell = SupportedSkill(player, totem.SkillId);
                int radius = SkillRadius(player, spell.Stats, spell: true, gem.Effect);
                session.Runtime.Schedule(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast)), () =>
                {
                    if (Pending())
                        TotemNovaLocked(player, session, totem, aim, radius, sequence, hitSummon: true);
                });
                continue;
            }
            uint targetId = target.Id;
            SpawnedMonster? targetMonster = target.Monster;
            var initialAim = aim;
            (int X, int Y) ReleaseAim()
            {
                if (targetMonster is null
                    || !player.Area.Monsters.TryGetValue(targetId, out var live) || !ReferenceEquals(live, targetMonster)
                    || !SpellTotemTargetable(player, targetId, live)) return initialAim;
                double releaseNow = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
                var livePos = live.Walk.Position(releaseNow);
                return Dist(livePos, totem.At) <= range ? NonZeroTotemAim(totem.At, livePos) : initialAim;
            }

            if (hexblast)
            {
                session.ScheduleContact(ProjectileRuntime.Time(totem.NextCast), Pending, () =>
                {
                    if (targetMonster is null || player.Area.Monsters.GetValueOrDefault(targetId) != targetMonster
                        || !SpellTotemTargetable(player, targetId, targetMonster)) return;
                    double releasedAt = session.Runtime.Now / (double)ProjectileRuntime.QuantaPerSecond;
                    var centre = targetMonster.Walk.Position(releasedAt);
                    if (Dist(centre, totem.At) > range) return;
                    var spell = SupportedSkill(player, totem.SkillId);
                    int radius = SkillRadius(player, spell.Stats, spell: true, gem.Effect);
                    TotemNovaLocked(player, session, totem, centre, radius, sequence, hexblastTarget: targetId);
                });
                continue;
            }
            if (effect == WitheringStepEffect)
            {
                StartWitheringStepTotem(player, session, totem, lifetime);
                continue;
            }
            if (effect == WitherEffect)
            {
                session.ScheduleContact(ProjectileRuntime.Time(totem.NextCast), Pending, () =>
                    WitherPulseLocked(player, SupportedSkill(player, totem.SkillId), ReleaseAim(), ProjectileWorldTime(player), totem: true));
                continue;
            }
            if (IsTotemBrandEffect(effect))
            {
                QueueTotemBrandLocked(player, totem, gem.Effect, aim);
                continue;
            }
            if (IsChannelledSpellTotemEffect(player, gem.Effect))
            {
                session.ScheduleContact(ProjectileRuntime.Time(totem.NextCast), Pending, () =>
                    ReleaseChannelledSpellTotemTickLocked(player, session, totem, gem.Effect, effect, ReleaseAim(), sequence,
                        ProjectileWorldTime(player)));
                continue;
            }
            if (VolatileDeadEffect(effect))
            {
                session.ScheduleContact(ProjectileRuntime.Time(totem.NextCast), Pending, () =>
                {
                    var own = SupportedSkill(player, totem.SkillId).Stats;
                    double more = Math.Max(0, 1 + own.GetValueOrDefault(Stat.SupportTotemDamagePlusPctFinal) / 100d);
                    // The corpse explosion uses this multiplier. The orb's spell hit already gets it from TotemNovaLocked.
                    session.ReleaseVolatileDead(totem.SkillId, ReleaseAim(), ProjectileWorldTime(player), Current,
                        (centre, radius, _) => TotemNovaLocked(player, session, totem, centre, radius, sequence),
                        more: more, totem: true);
                });
                continue;
            }
            if (IsStormbind(player, gem.Effect))
            {
                session.ScheduleContact(ProjectileRuntime.Time(totem.NextCast), Pending, () =>
                    session.TickTotemStormbind(totem, gem, ReleaseAim(), sequence, ProjectileWorldTime(player)));
                continue;
            }
            if (fallingStorm)
            {
                var sacrifice = new SacrificeUse(player, totem.SkillId, gem.Effect, gem.Gem, triggered: true);
                session.ScheduleContact(ProjectileRuntime.Time(totem.NextCast), Pending, () =>
                    session.ScheduleFallingStorm(gem, ReleaseAim(), 0, Current, sacrifice,
                        CaptureSkillCriticalRoll(player, totem.SkillId), totem: totem, sequence: sequence));
                continue;
            }
            if (IsContagionEffect(effect))
            {
                session.ScheduleContact(ProjectileRuntime.Time(totem.NextCast), Pending, () =>
                {
                    var skill = SupportedSkill(player, totem.SkillId);
                    if (ContagionCast(player, totem.SkillId, skill.Effect, skill, totem: true) is not { } cast) return;
                    var centre = SpellCentre(player, skill.Effect, totem.At, ReleaseAim());
                    ApplyContagionLocked(player, centre, cast with { SpreadAo = ContagionSkinAo(player, gem.Gem) });
                });
                continue;
            }
            if (effect is "StormCall" or "StormCallAltX")
            {
                session.ScheduleContact(ProjectileRuntime.Time(totem.NextCast), Pending, () =>
                    session.PlaceTotemStormCall(totem, gem, ReleaseAim(), sequence, Current));
                continue;
            }
            if (effect == ManabondEffect)
            {
                session.ScheduleContact(ProjectileRuntime.Time(totem.NextCast), Pending, () =>
                {
                    var centre = ReleaseAim();
                    var spell = SupportedSkill(player, totem.SkillId);
                    var area = ManabondArea(player, gem.Effect, spell.Stats, centre,
                        TotemCasterStats(CharacterPlayerStats(player)));
                    TotemNovaLocked(player, session, totem, centre, area.Reach, sequence, targetFilter: area.Covers);
                });
                continue;
            }
            if (IsLightningConduit(effect))
            {
                var spell = SupportedSkill(player, totem.SkillId);
                var caster = TotemCasterStats(CharacterPlayerStats(player));
                int radius = SkillRadius(player, SkillArea.BaseRadius(effect, spell.Stats.GetValueOrDefault), spell.Stats,
                    spell: true, gem.Effect, caster);
                var centre = aim;
                var conduitCast = ConsumesConduitShock(effect) ? HoldConduitShocks(player, centre, radius, seconds, Pending, totem: totem) : null;
                session.Runtime.Schedule(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast)), () =>
                {
                    using var held = conduitCast;
                    if (!Pending()) return;
                    var selected = effect == ConduitOfTheHeavens
                        ? HeavensTargets(player, centre, radius, spell.Stats.GetValueOrDefault(Stat.LightningConduitMaxNumTargets),
                            ProjectileWorldTime(player)) : null;
                    TotemNovaLocked(player, session, totem, centre, radius, sequence,
                        targetFilter: selected is null ? null : (id, _) => selected.Contains(id));
                });
                continue;
            }
            if (IsBloodSpell(effect))
            {
                session.ScheduleContact(ProjectileRuntime.Time(totem.NextCast), Pending, () =>
                {
                    var spell = SupportedSkill(player, totem.SkillId);
                    var caster = TotemCasterStats(CharacterPlayerStats(player));
                    int radius = SkillRadius(player, SkillArea.BaseRadius(effect, spell.Stats.GetValueOrDefault), spell.Stats,
                        spell: true, gem.Effect, caster);
                    var releasedAim = ReleaseAim();
                    if (IsBloodTendrils(effect))
                    {
                        var selected = SelectBloodTendrils(player, totem.At, releasedAim, target.Id,
                            ProjectileWorldTime(player), spell.Stats, caster);
                        TotemNovaLocked(player, session, totem, totem.At, BloodTendrilReach, sequence, selected: selected);
                    }
                    else
                        TotemNovaLocked(player, session, totem, SpellCentre(player, gem.Effect, totem.At, releasedAim), radius, sequence);
                });
                continue;
            }
            if (IsCracklingLance(effect))
            {
                session.ScheduleContact(ProjectileRuntime.Time(totem.NextCast), Pending, () =>
                {
                    var spell = SupportedSkill(player, totem.SkillId);
                    session.ReleaseCracklingLance(gem.Effect, spell.Stats, TotemCasterStats(CharacterPlayerStats(player)),
                        totem.At, ReleaseAim(), (reach, filter, _) =>
                            TotemNovaLocked(player, session, totem, totem.At, reach, sequence, targetFilter: filter));
                });
                continue;
            }
            if (IsFlameSurgeTotemSpell(effect))
            {
                session.ScheduleContact(ProjectileRuntime.Time(totem.NextCast), Pending, () =>
                {
                    var own = SupportedSkill(player, totem.SkillId).Stats;
                    int reach = SkillRadius(player, 30 + own.GetValueOrDefault(Stat.ActiveSkillBaseAreaLengthPlus),
                        own, spell: true, gem.Effect, TotemCasterStats(CharacterPlayerStats(player)));
                    var direction = GroundSlamWave.Direction(totem.At, ReleaseAim());
                    if (direction == default) direction = (1, 0);
                    TotemNovaLocked(player, session, totem, totem.At, reach, sequence,
                        covers: at => GroundSlamWave.Covers(direction, totem.At, at, 25, reach));
                });
                continue;
            }
            if (effect == "VaalColdSnap")
            {
                long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast));
                totem.NextCast = double.PositiveInfinity;
                session.ScheduleContact(due, Pending, () =>
                {
                    var spell = SupportedSkill(player, totem.SkillId);
                    var caster = TotemCasterStats(CharacterPlayerStats(player));
                    double more = Math.Max(0, 1 + spell.Stats.GetValueOrDefault(Stat.SupportTotemDamagePlusPctFinal) / 100d);
                    var centre = SpellCentre(player, gem.Effect, totem.At, ReleaseAim());
                    int radius = SkillRadius(player, SkillArea.BaseRadius(effect, spell.Stats.GetValueOrDefault), spell.Stats, spell: true, gem.Effect, caster);
                    TotemNovaLocked(player, session, totem, centre, radius, sequence);
                    session.PlaceColdSnapTotemGround(gem, centre, spell, caster, more);
                });
                continue;
            }
            if (effect is ForceWallEffect or FlameWallEffect || BladefallEffect(effect) || FrostBombEffect(effect) || OrbOfStormsEffect(effect) || VoidSphereEffect(effect) || HydrosphereEffect(effect) || TornadoEffect(effect)
                || IsPurifyingFlame(effect) || IsWaveOfConviction(effect)
                || IsGroundBladeBlast(effect) || IsBladeBlastOfUnloading(effect)
                || IsVortex(effect) || effect is "ColdSnap" or "ColdSnapAltX" or "ColdSnapAltY" or "ColdSnapRoyale"
                || IsVoltaxicBurst(effect) || IsFrostWall(effect))
            {
                session.Runtime.Schedule(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast)), () =>
                {
                    if (!Pending()) return;
                    var at = ReleaseAim();
                    if (effect == ForceWallEffect)
                        session.ReleaseForceWall(gem.Effect, SupportedSkill(player, totem.SkillId).Stats,
                            TotemCasterStats(CharacterPlayerStats(player)), totem.At, at);
                    else if (effect == FlameWallEffect)
                    {
                        var own = SupportedSkill(player, totem.SkillId).Stats;
                        double more = Math.Max(0, 1 + own.GetValueOrDefault(Stat.SupportTotemDamagePlusPctFinal) / 100d);
                        var caster = TotemCasterStats(CharacterPlayerStats(player));
                        more *= Math.Max(0, 1 + caster.GetValueOrDefault(Stat.StygianSpireTotemDamagePlusPctFinalPerMaximumTotem)
                            * (double)TotemAllowance(player, gem.Effect, own, caster) / 100d);
                        session.ReleaseFlameWall(totem.Id, gem.Effect, own, caster, totem.At, at, more);
                    }
                    else if (IsFrostWall(effect))
                        session.ReleaseFrostWall(totem.Id, gem.Effect, SupportedSkill(player, totem.SkillId).Stats,
                            TotemCasterStats(CharacterPlayerStats(player)), totem.At, at, Current,
                            contact => TotemNovaLocked(player, session, totem, contact.At, contact.Radius, sequence,
                                targetFilter: contact.Covers, onHit: contact.Hit,
                                damageMore: contact.More, ailmentDamageMore: contact.More));
                    else if (BladefallEffect(effect)) session.ReleaseTotemBladefall(totem, at, sequence, Current);
                    else if (IsVortex(effect) || effect is "ColdSnap" or "ColdSnapAltX" or "ColdSnapAltY" or "ColdSnapRoyale")
                    {
                        var spell = SupportedSkill(player, totem.SkillId);
                        var caster = TotemCasterStats(CharacterPlayerStats(player));
                        double more = Math.Max(0, 1 + spell.Stats.GetValueOrDefault(Stat.SupportTotemDamagePlusPctFinal) / 100d);
                        more *= Math.Max(0, 1 + caster.GetValueOrDefault(Stat.StygianSpireTotemDamagePlusPctFinalPerMaximumTotem)
                            * (double)TotemAllowance(player, gem.Effect, spell.Stats, caster) / 100d);
                        var centre = IsVortex(effect) ? SpellCentre(player, gem.Effect, totem.At, at) : at;
                        int radius = SkillRadius(player, spell.Stats, spell: true, gem.Effect);
                        TotemNovaLocked(player, session, totem, centre, radius, sequence);
                        if (IsVortex(effect))
                            session.PlaceVortexTotemGround(totem, gem.Effect, spell.Stats, caster, centre, more);
                        else
                            session.PlaceColdSnapTotemGround(gem, centre, spell, caster, more);
                    }
                    else if (IsVoltaxicBurst(effect))
                        session.ReleaseTotemVoltaxicBurst(totem, gem, at, sequence, Current);
                    else if (FrostBombEffect(effect))
                        session.ReleaseFrostBomb(gem.Effect, SupportedSkill(player, totem.SkillId).Stats, at, Current,
                            impact => TotemNovaLocked(player, session, totem, impact.Centre, impact.Radius, sequence,
                                damageMore: impact.HitMore, ailmentDamageMore: effect == ForthcomingFrostBomb ? impact.AilmentMore : null));
                    else if (OrbOfStormsEffect(effect))
                    {
                        var own = SupportedSkill(player, totem.SkillId).Stats;
                        session.ReleaseStormOrb(totem.Id, gem.Effect, totem.SkillId, own,
                            at, Current, (centre, reach, ids, struck) => TotemNovaLocked(player, session, totem, centre, reach,
                                sequence, targetFilter: (id, _) => ids.Contains(id), onHit: struck, ailmentDamageMore: 1));
                    }
                    else if (VoidSphereEffect(effect))
                    {
                        var own = SupportedSkill(player, totem.SkillId).Stats;
                        session.ReleaseVoidSphere(totem.Id, gem.Effect, own, at, Current,
                            (centre, radius, _) => TotemNovaLocked(player, session, totem, centre, radius, sequence));
                    }
                    else if (HydrosphereEffect(effect))
                    {
                        var source = SupportedSkill(player, totem.SkillId);
                        session.ReleaseHydrosphere(totem.Id, totem.SkillId, gem.Effect, source.Stats, at, Current,
                            (centre, radius, drenched, cold, lightning) => TotemNovaLocked(player, session, totem, centre, radius,
                                sequence, targetFilter: drenched, capturedGem: HydroDamageSource(source, cold, lightning)));
                    }
                    else if (TornadoEffect(effect))
                    {
                        var source = SupportedSkill(player, totem.SkillId);
                        var element = TornadoElement(player, source);
                        var damage = TornadoDamageSource(source, element);
                        session.ReleaseTornado(gem.Effect, source.Level, source, element, totem.At, at, Current,
                            (centre, radius) => TotemNovaLocked(player, session, totem, centre, radius, sequence,
                                capturedGem: damage));
                    }
                    else if (IsPurifyingFlame(effect))
                        SchedulePurifyingFlame(player, session, gem.Effect, SupportedSkill(player, totem.SkillId).Stats,
                            TotemCasterStats(CharacterPlayerStats(player)), totem.At, at, Current,
                            (radius, covers, more, onHit) => TotemNovaLocked(player, session, totem, at, radius, sequence,
                                damageMore: more, targetFilter: covers, onHit: onHit));
                    else if (IsGroundBladeBlast(effect) || IsBladeBlastOfUnloading(effect))
                    {
                        var critical = CaptureSkillCriticalRoll(player, totem.SkillId);
                        var own = SupportedSkill(player, totem.SkillId).Stats;
                        var caster = TotemCasterStats(CharacterPlayerStats(player));
                        void Hit((int X, int Y) centre, int radius, double scale) =>
                            TotemNovaLocked(player, session, totem, centre, radius, sequence, damageMore: scale, sharedCritical: critical);
                        if (IsBladeBlastOfUnloading(effect))
                            session.ReleaseBladeBlastOfUnloading(totem.Id, gem.Effect, own, caster,
                                () => SpellCentre(player, gem.Effect, totem.At, at), Current, Hit);
                        else
                            session.ReleaseBladeBlast(gem.Effect, own, caster, at, Current,
                                (centre, radius, _) => Hit(centre, radius, 1));
                    }
                    else
                        session.ReleaseConvictionWave(totem.Id, gem.Effect, SupportedSkill(player, totem.SkillId).Stats,
                            TotemCasterStats(CharacterPlayerStats(player)), totem.At, at, Current,
                            (origin, reach, filter) => TotemNovaLocked(player, session, totem, origin, reach, sequence,
                                targetFilter: filter));
                });
                continue;
            }
            if (rain)
            {
                session.Runtime.Schedule(Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast)), () =>
                {
                    if (Pending())
                        ReleaseArrowRain(session, totem.SkillId, gem, ReleaseAim(),
                            CaptureSkillCriticalRoll(player, totem.SkillId), sequence,
                            mirage: false, transform: null, podDamageFactor: 1, totem: totem);
                });
                continue;
            }
            bool VolleyCurrent() => castInterruption == totem.CastInterruption && ReferenceEquals(lifetime, CombatLifetime)
                && SpellTotemCurrent(player, totem);
            if (totem.Ballista && IsBarrageGem(SkillsFor(player).EffectId(gem.Effect)))
            {
                ScheduleBarrage(player, session, totem.SkillId, gem.Effect, now, seconds, sequence, VolleyCurrent,
                    _ => ClientDrawnVolley(player, session, totem.SkillId, gem,
                        CaptureGemProjectile(player, session, totem.SkillId, gem, ReleaseAim(),
                            CaptureSkillCriticalRoll(player, totem.SkillId), sequence, totem: totem), sequence, 0));
                continue;
            }
            long releaseAt = ProjectileRuntime.Time(totem.NextCast);
            if (formation is not null) totem.NextCast = double.PositiveInfinity;
            Action? released = formation is null ? null : () => totem.Until = Math.Min(totem.Until, AreaTime(player));
            if (ShapesVaalProxyVolley(SkillsFor(player).EffectId(gem.Effect)))
            {
                TotemVaalVolleys.GetValue(totem, static _ => new()).Due = releaseAt;
                // Not called for a cast that was stunned, found no target or had no projectile path: it is cast again.
                released += () => totem.VolleyReleased = true;
            }
            session.Schedule(releaseAt, VolleyCurrent,
                () =>
                {
                    var use = CaptureGemProjectile(player, session, totem.SkillId, gem, ReleaseAim(),
                        CaptureSkillCriticalRoll(player, totem.SkillId), sequence, totem: totem);
                    if (formation is not null)
                        use = use with { Profile = use.Profile with { Range = 3 * Dist(totem.At, aim) } };
                    if (scourgeStages > 0)
                    {
                        if (TotemChannels.TryGetValue(totem, out var scourgeChannel) && scourgeChannel.Sequence == sequence)
                            scourgeChannel.Active = false;
                        session.World(totem.Id, InstanceProtocol.ChannelFinished(totem.Id, sequence));
                        use = use with { Payload = ScourgeWithStages((ProjectileOffense)use.Payload!, scourgeStages, scourgeStages) };
                    }
                    return ShapeVaalProxyVolley(player, SkillsFor(player).EffectId(gem.Effect),
                        ClientDrawnVolley(player, session, totem.SkillId, gem, use, sequence, 0), totem.At, () => seconds,
                        // Current, not VolleyCurrent: the volley is released once, so a later stun keeps its arrows.
                        Current);
                }, released);
        }
    }
}
