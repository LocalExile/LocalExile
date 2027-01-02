using System.Net.Sockets;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    public static Task CreateMercenaryDecoyTotem(Player player, uint sourceId, SpawnedMonster source, int effect,
        int varietyRow, (int X, int Y) at, int limit, IReadOnlyDictionary<uint, int>? supportStats = null)
    {
        var catalog = SkillsFor(player);
        var (skillLevel, native, _, _) = GolemData.Skill(catalog, effect, source.Level);
        int Get(uint stat) => ActorScale.Saturate((long)native.GetValueOrDefault(stat)
            + source.Effects[stat] + (supportStats?.GetValueOrDefault(stat) ?? 0));
        int radius = native.GetValueOrDefault(Stat.BaseTotemRange);
        double duration = native.GetValueOrDefault(Stat.BaseTotemDuration) / 1000d
            * TotemDurationFactor(Get(Stat.TotemDurationPlusPct));
        double cast = Math.Max(0.1, catalog.CastTimeMs(effect) / 1000d);
        if (radius <= 0 || duration <= 0 || Monsters.Find(varietyRow.ToString()) is not { } variety)
            return Task.CompletedTask;
        byte level = source.Level;
        int baseLife = Monsters.BaseLife(variety, level) ?? 1;
        double moreLife = Math.Max(0, 1 + Get(Stat.TotemLifePlusPctFinal) / 100d);
        uint life = (uint)Math.Clamp(baseLife * Math.Max(0, 100d + Get(Stat.TotemLifePlusPct)) / 100d * moreLife, 1, int.MaxValue);
        int size = Math.Clamp(variety.ObjectSize - 1, 0, 127);
        var skills = new Dictionary<uint, int>(native)
        {
            [Stat.IsTotem] = 0,
            [Stat.BaseSkillIsTotemified] = 0,
            [Stat.SkillIsTotemified] = 0,
            [Stat.UsesNoMana] = 1,
            [Stat.SkillIsNonPathing] = 1,
            [Stat.ActiveSkillAreaOfEffectRadius] = radius,
        };
        if (catalog.FindByRow(TotemActionSkill, effect, skillLevel, [.. skills.Select(p => (p.Key, p.Value))]) is not { } grant)
            return Task.CompletedTask;
        return Place();

        async Task Place()
        {
            var area = player.Area;
            bool Valid() => CurrentGameWork && !player.Closed && !player.LeavingArea && player.PlayerLife > 0
                && ReferenceEquals(player.Area, area) && player.Companion?.EntityId == sourceId
                && !source.Dead && ReferenceEquals(area.Monsters.GetValueOrDefault(sourceId), source);
            await EnsureMonsterTypeSent(player, variety, level, Valid);
            await SendPlacedWorldBatch(player, [], bytes =>
            {
                if (!Valid()) return null;
                uint id = player.TakeObjectId();
                bool Floor(int x, int y) => player.Layout.WalkableFor(x, y, size) && !player.Barrier.Contains((x, y));
                if (CollisionEscape.Find(at, player.Layout.GridW, player.Layout.GridH, Floor,
                        player.MonsterPlacementBlockers(id), maxRadius: TotemPlacementSearchRadius, moverSize: size) is not { } cell)
                    return null;
                double now = AreaTime(player);
                var decoy = new TotemState.Totem(id, 0, cell, life, now + duration, null,
                    grantedId: TotemActionSkill, row: variety.Row, varietyId: variety.Id, level: level, effectRow: effect)
                {
                    MercenaryOwner = source, DecoyRadius = radius, DecoyCastSeconds = cast, BodySize = size, RosterRemovalSent = true,
                };
                var blob = new MonsterObject(cell.X, cell.Y, life, variety.ComponentsOrBase, StateMachine: variety.StateMachine,
                    TransitionState: variety.TransitionStates, Team: 0, Skills: [grant])
                    { LifeData = variety.LifeData, Chain = variety.Chain, IsMinion = true };
                bytes.Create(id, InstanceEntities.CreateObject(id,
                    InstanceEntities.ObjectTypeHash(MonsterObject.TypePath(variety.Id, level)), blob.Blob()));
                bytes.Presentation(id, InstanceProtocol.EnterWakeZone(id));
                player.Totems.PlaceMercenaryDecoy(decoy, Math.Max(1, limit), now);
                player.SetObjectBlocker(id, cell.X, cell.Y, size, true, null, blocksPlayer: false);
                StartTotemTimer(player);
                return TotemRecords(player, bytes);
            });
        }
    }

    public static (Player Owner, TotemState.Totem Source, double Until)? DecoyTarget(SpawnedMonster monster, double now)
    {
        if (monster.DecoyTaunt is not { } taunt) return null;
        if (now < taunt.Until && !taunt.Owner.Closed && !taunt.Owner.LeavingArea && !taunt.Owner.RageRetired
            && taunt.Owner.PendingTransfer is null && taunt.Owner.PlayerLife > 0 && taunt.Source.Alive(AreaTime(taunt.Owner)))
            return taunt;
        monster.DecoyTaunt = null;
        return null;
    }

    static bool DecoyCanTaunt(SpawnedMonster monster, TotemState.Totem totem, double radius, double now) =>
        TotemTargetable(monster) && !monster.Scripted && !monster.EntranceGrace && monster.Effects[Stat.CannotBeTaunted] == 0
        && Dist(monster.Walk.Position(now), totem.At) <= radius;

    public static void TauntToEncounterDecoy(Player runner, TotemState.Totem decoy,
        IReadOnlyList<uint> monsterIds, double now)
    {
        foreach (uint id in monsterIds)
        {
            if (!runner.Area.Monsters.TryGetValue(id, out var monster)
                || !DecoyCanTaunt(monster, decoy, decoy.DecoyRadius, now)) continue;
            var previous = DecoyTarget(monster, now);
            if (monster.TauntedUntil > now || previous is { } active && !active.Source.EncounterDecoy) continue;
            monster.DecoyTaunt = (runner, decoy, decoy.Until);
            monster.Aggro = true;
        }
    }

    static void DecoyTotemUseLocked(Player player, TotemState.Totem totem, double now, WorldRecordBuilder bytes)
    {
        if (player.Paused || player.Connection.LockstepClient && !player.Connection.WorldOutput.PublishedObject(totem.Id).IsReady) return;
        if (totem.DecoyActionInterrupted)
        {
            bytes.World(totem.Id, InstanceProtocol.ActionEnded(totem.Id));
            totem.DecoyActionInterrupted = false;
        }
        if (now < totem.StunnedUntil) return;
        if (totem.TauntAt is double contact)
        {
            if (now < contact) return;
            totem.TauntAt = null;
            ApplyDecoyTauntLocked(player, totem, now);
        }
        if (!player.Area.Monsters.Values.Any(m => m.CanFight(player) && DecoyCanTaunt(m, totem, totem.DecoyRadius, now))
            || (totem.DecoyCastSeconds ?? TotemCastSeconds(player, totem, now)) is not double seconds) return;
        totem.TauntAt = now + seconds;
        bytes.World(totem.Id, InstanceProtocol.ActionStarted(totem.Id, totem.At.X, totem.At.Y, totem.At.X, totem.At.Y,
            totem.GrantedId, ++totem.Sequence, 0x0408));
    }

    public static void ApplyDecoyTauntLocked(Player player, TotemState.Totem totem, double now) =>
        TauntFromTotemLocked(player, totem, totem.DecoyRadius, FlaskGrounds.TauntSeconds, now);

    static void TauntFromTotemLocked(Player player, TotemState.Totem totem, double radius, double seconds, double now)
    {
        if (!totem.Alive(now) || radius <= 0 || seconds <= 0) return;
        foreach (var (id, monster) in player.Area.Monsters)
        {
            // Its orders go to the owner's client, which must have been shown the monster (MonsterTargetsLocked).
            if (!monster.CanFight(player) || MonsterAsleep(player, id)
                || !DecoyCanTaunt(monster, totem, radius, now)
                || monster.TauntedUntil > now
                || DecoyTarget(monster, now) is { } previous && !ReferenceEquals(previous.Source, totem)) continue;
            monster.DecoyTaunt = (player, totem, now + seconds / monster.RecipientDebuffRate);
            monster.Aggro = true;
        }
    }

    static bool DecoyShotBlocked(Player player, MonsterAttack attack, (int X, int Y) from, (int X, int Y) to) =>
        attack.Projectile is { Lobbed: false } && player.Layout.Sight is { } sight
        && ClientPathfinder.LineBelow(from, to, sight, 1);

    // Swings at the totem when it reaches it; else asks for a cell around it (PlanDecoyChasesLocked).
    static void PlanDecoyTarget(Player player, MonsterAiCadence cadence, MonsterAiPlan plan, uint id,
        SpawnedMonster monster, TotemState.Totem totem, double now, (int X, int Y) from,
        List<(MonsterSurround.Asker Asker, SpawnedMonster M, TotemState.Totem Totem)> chasers)
    {
        if (monster.Attack is not { Summon: null } attack) return;
        double distance = Dist(from, totem.At);
        double reach = attack.Range + totem.BodySize;
        bool blocked = DecoyShotBlocked(player, attack, from, totem.At);
        if (distance <= reach && !blocked)
        {
            monster.LastTarget = null;
            monster.SwingGeneration = ++monster.ActionGeneration;
            monster.BusyUntil = now + attack.Seconds;
            BossKits.Consume(monster, attack, now);
            cadence.BeginSwing(monster, monster.ActionGeneration);
            plan.DecoySwings.Add((id, monster, monster.ActionGeneration, totem));
        }
        else if (monster.Variety is not ({ MovementSpeed: 0 } or { Immobile: true }) && !monster.Walk.MovementBlocked(now))
            // A shooter whose line is blocked comes to the contact ring, as around the player.
            chasers.Add((new(id, from.X, from.Y, LivingCollision.Size(monster), monster.LastTarget, reach,
                !blocked && attack.Ranged), monster, totem));
    }

    // Each totem's chasers take distinct cells around it (MonsterSurround, as around the player), so a pack does not
    // queue behind its front monster for one cell.
    static void PlanDecoyChasesLocked(Player player, MonsterAiCadence cadence, MonsterAiPlan plan, double now,
        List<(MonsterSurround.Asker Asker, SpawnedMonster M, TotemState.Totem Totem)> chasers,
        IEnumerable<(uint Id, int X, int Y, int Size)> bodies, (int X, int Y) playerAt, Func<int, int, int, bool> walkable)
    {
        // The frame's bodies leave out this player, whom the player's surround has at its centre: here it is a body too.
        var standing = bodies.Select(b => (b.Id, b.X, b.Y, b.Size));
        if (player.PlayerLife > 0 && !player.IsPhasing) standing = standing.Append((player.Id, playerAt.X, playerAt.Y, LivingCollision.PlayerSize));
        foreach (var group in chasers.GroupBy(c => c.Totem))
        {
            var totem = group.Key;
            var asking = group.Select(c => c.Asker.Id).ToHashSet();
            var occupied = standing.Where(b => !asking.Contains(b.Id) && b.Id != totem.Id
                && Math.Max(Math.Abs(b.X - totem.At.X), Math.Abs(b.Y - totem.At.Y)) < 64).Select(b => (b.X, b.Y, b.Size))
                .Concat(totem.DecoyUnreachable.Select(c => (c.X, c.Y, 0)));
            var slots = MonsterSurround.Assign(group.Select(c => c.Asker), totem.At, occupied, walkable, totem.BodySize);
            foreach (var (asker, monster, _) in group)
            {
                // A full surround: aim at the totem and queue behind the others.
                var to = slots.TryGetValue(asker.Id, out var slot) ? slot : totem.At;
                if ((asker.X, asker.Y) == to) { monster.LastTarget = to; continue; }
                if (!LockstepReorderDue(player, plan, monster, cadence, now)
                    || !cadence.TryChase(monster, to, now, player, retryAfterArrival: now >= monster.Walk.ArrivesAt)) continue;
                // Standing where the last order to this cell found it: the search found no way in (live: a cell between
                // the player, the totem and two swinging monsters). The next pass gives it another.
                if (totem.DecoyOrders.TryGetValue(asker.Id, out var last) && last == (to, (asker.X, asker.Y))
                    && !monster.Walk.Moving(now))
                {
                    totem.DecoyUnreachable.Add(to);
                    continue;
                }
                totem.DecoyOrders[asker.Id] = (to, (asker.X, asker.Y));
                monster.LastTarget = to;
                monster.ClientChase = null;
                monster.ClientChaseAttack = null;
                monster.ClientSwingAt = null;
                monster.SwingGeneration = null;
                plan.Moves.Add((asker.Id, monster, NextPlannedAction(monster), PlaceMove(plan, monster, to, now), to,
                    totem.DecoyRadius > 0 ? "chases Decoy Totem" : "chases totem"));
            }
        }
    }

    static async Task RunDecoySwing(Player player,
        MonsterAiCadence cadence, uint id, SpawnedMonster attacker, int action, TotemState.Totem totem)
    {
        try
        {
            await RunTotemSwing(player, id, attacker, action, totem, requireDecoyTaunt: true, label: "Decoy Totem");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
        finally { cadence.CompleteSwing(attacker, action); }
    }

    static async Task RunTotemSwing(Player player, uint id, SpawnedMonster attacker, int action, TotemState.Totem totem,
        bool requireDecoyTaunt, string label)
    {
        if (attacker.Attack is not { } attack) return;
        double startedAt = 0, contact = 0;
        ushort sequence = 0;
        if (!await SendMonsterAction(player, id, attacker, action, () =>
        {
            double now = AreaTime(player);
            // The ordinary swing's order: its start on a lockstep frame, the chilled attack time, the busy time and
            // a lockstep client's walk stop.
            if (!totem.Alive(now) || (requireDecoyTaunt && DecoyTarget(attacker, now)?.Source != totem)
                || MonsterSwingOrderLocked(player, attacker, attack, action, true, attack.Seconds, now) is not { } order) return null;
            sequence = player.Connection.LockstepClient ? order.Sequence : attacker.NextSequence();
            // The clip, and so the release, the action's sequence picks (the Sand Spitter's attack1 or attack2).
            attack = MonsterFrenzyAttackDamage(attacker, MonsterAttackForSequence(player, attacker, attack, sequence));
            (startedAt, contact) = (order.StartedAt, MonsterLaunchDelay(attack, attack.Release?.Fraction ?? .5, order.Seconds));
            var from = order.From;
            // An in-place attack leaves a walk going under it, as the client does; a melee one stands to swing and
            // needs the 0x1ac to begin (MonsterSwing).
            if (attack.InPlace)
                return InstanceProtocol.ActionStarted(id, from.X, from.Y, totem.At.X, totem.At.Y, attack.SkillId,
                    sequence, player.MonsterOrderFlags, targetObjectId: totem.EncounterDecoy ? null : totem.Id);
            attacker.Walk.Order(from.X, from.Y, order.StartedAt);
            if (totem.EncounterDecoy)
                return [.. InstanceProtocol.ActionStarted(id, from.X, from.Y, totem.At.X, totem.At.Y,
                    attack.SkillId, sequence, 0), .. InstanceProtocol.ActionEnded(id)];
            return InstanceProtocol.ActionStartedNow(id, from.X, from.Y, totem.At.X, totem.At.Y, attack.SkillId,
                sequence, 0, totem.Id);
        }, ServerTrace.Ai ? $"Monster 0x{id:x} attacks {label} 0x{totem.Id:x}" : null)) return;
        if (player.Connection.LockstepClient && attack.Projectile is { Variation: > 0, Lobbed: false } native)
        {
            // As at the player (MonsterSwing): a native shot leaves at the end of the frame that crosses the contact.
            LaunchMonsterProjectile(player, id, attacker, attack, native, action, totem.At,
                LockstepShotAt(startedAt, contact), sequence);
            return;
        }
        if (!await WaitMonsterActionTime(player, id, attacker, action, startedAt + contact)) return;
        if (attack.Effect == MercenaryDivineRetribution)
        {
            using (ProjectileMutation(player))
                if (MonsterActionCurrent(player, id, attacker, action))
                    ProjectilesFor(player).ReleaseMercenaryDivineRetribution(id, attacker, attack,
                        attacker.Walk.Position(startedAt), totem.At, sequence);
            return;
        }
        if (attack.Projectile is { } shot)
        {
            LaunchMonsterProjectile(player, id, attacker, attack, shot, action, totem.At, sequence: sequence);
            return;
        }
        if (totem.EncounterDecoy) return;
        MeleeSplashStrike? splash = null;
        try
        {
            await SendMonsterAction(player, id, attacker, action, () =>
            {
                double now = AreaTime(player);
                var from = attacker.Walk.Position(now);
                var pending = MonsterSplashStrike(player, id, attacker, attack, totem.At, totem.Id, sequence);
                if (Dist(from, totem.At) > attack.Range + totem.BodySize + 2
                    || !TotemTakeHitLocked(player, totem, id, attacker, attack, now, 1, sequence)) return null;
                splash = pending;
                return InstanceProtocol.ActionHit(id, sequence, totem.Id,
                    flags: MonsterHitFlags(blocked: false, critical: false), kind: 0x03,
                    code: HitCode(attack.Damage), angle: HitAngle(totem.At.X - from.X, totem.At.Y - from.Y));
            });
        }
        finally
        {
            await MonsterMeleeSplash(player, splash);
        }
    }

    public static bool DecoyTakeHitLocked(Player player, TotemState.Totem totem, SpawnedMonster attacker,
        MonsterAttack attack, double now, double multiplier) =>
        TotemTakeHitLocked(player, totem, 0, attacker, attack, now, multiplier);

    /// <summary>Defensive aura bonuses reaching a totem (Determination, Grace, Discipline, Vitality, Purities,
    /// and Commander of Darkness elemental resistances from any eligible aura).</summary>
    public readonly record struct TotemDefences(int Armour, int Evasion, uint MaxEnergyShield, int EsRechargeRatePct,
        int LifeRegenPerMinute, int FireResistance, int ColdResistance, int LightningResistance,
        int FireMaxResistance, int ColdMaxResistance, int LightningMaxResistance, bool ElementalAilmentImmune);

    internal static bool IsTotemDefensiveAura(string effectId) => AuraCatalog.Family(effectId) is
        "Determination" or "Grace" or "Discipline" or "Vitality"
        or "PurityOfFire" or "PurityOfIce" or "PurityOfLightning" or "PurityOfElements";

    internal static bool IsTotemVitalityOrDisciplineAura(string effectId) =>
        AuraCatalog.Family(effectId) is "Vitality" or "Discipline";

    static bool CasterCanShareAuras(Player caster) =>
        caster.PlayerLife > 0 && !caster.Closed && !caster.LeavingArea && caster.SharedAuras.Count > 0
        && !InTown(caster) && !NonCurseAurasOnlyReachLinks(caster);

    internal static bool HasAnyDefensiveSharedAura(Player owner, Player[]? snapshot = null)
    {
        var skills = SkillsFor(owner);
        if (HasCasterAura(owner, skills)) return true;
        var all = snapshot ?? owner.Instance?.PlayersSnapshot;
        if (all is not null)
        {
            for (int i = 0; i < all.Length; i++)
            {
                var peer = all[i];
                if (peer.Id != owner.Id && InstancePresence.IsInGame(peer) && HasCasterAura(peer, skills))
                    return true;
            }
        }
        return false;

        static bool HasCasterAura(Player caster, SkillCatalog skills)
        {
            if (!CasterCanShareAuras(caster)) return false;
            var shared = caster.SharedAuras;
            for (int i = 0; i < shared.Count; i++)
            {
                var aura = shared[i].Aura;
                if (IsTotemDefensiveAura(aura.EffectId)
                    || (aura.CommanderElementalResistancePct > 0 && AuraCatalog.CommanderEligible(aura, skills)))
                    return true;
            }
            return false;
        }
    }

    internal static bool HasAnyTotemRegenOrShieldSharedAura(Player owner, Player[] snapshot)
    {
        if (HasCasterAura(owner)) return true;
        for (int i = 0; i < snapshot.Length; i++)
        {
            var peer = snapshot[i];
            if (peer.Id != owner.Id && InstancePresence.IsInGame(peer) && HasCasterAura(peer))
                return true;
        }
        return false;

        static bool HasCasterAura(Player caster)
        {
            if (!CasterCanShareAuras(caster)) return false;
            var shared = caster.SharedAuras;
            for (int i = 0; i < shared.Count; i++)
                if (IsTotemVitalityOrDisciplineAura(shared[i].Aura.EffectId)) return true;
            return false;
        }
    }

    static int ScaledDefensiveAuraStat(SkillCatalog skills, AuraCatalog.Aura aura, string family, int sharedEffectPct, uint statKey)
    {
        var effectStats = aura.SkillStats ?? skills.EffectStats(aura.Effect, aura.Level, aura.Quality);
        int raw = 0;
        for (int i = 0; i < effectStats.Count; i++)
        {
            if (effectStats[i].Key == statKey)
            {
                raw = effectStats[i].Value;
                break;
            }
        }
        if (raw == 0) return 0;
        // Align with AuraCatalog.Value: generic aura effect applies only to Aura skills, PerAuraEffectPct applies
        // unconditionally, and both MoreEffectPct and SecondaryMoreEffectPct clamp at >= 0.
        long effectPct = (skills.IsAura(aura.Effect) ? (long)(aura.ExternalEffectPct ?? sharedEffectPct) : 0L)
            + aura.PerAuraEffectPct;
        decimal baseFactor = Math.Max(0m, 100m + effectPct);
        decimal moreFactor = Math.Max(0m, 100m + aura.MoreEffectPct)
            * Math.Max(0m, 100m + aura.SecondaryMoreEffectPct);
        if (family is "Discipline" or "Determination" or "Grace")
            return (int)Math.Clamp(decimal.Truncate(raw * baseFactor * moreFactor / 1_000_000m), int.MinValue, int.MaxValue);
        return (int)Math.Clamp(Math.Round((double)(raw * baseFactor * moreFactor / 1_000_000m), MidpointRounding.AwayFromZero),
            int.MinValue, int.MaxValue);
    }

    /// <summary>Zero-allocation hot-path reader for Vitality/Discipline aura effects reaching a totem at 30 Hz.</summary>
    internal static (uint MaxEnergyShield, int EsRechargeRatePct, int LifeRegenPerMinute) TotemRegenAndShieldAuras(
        Player owner, Player[] snapshot, (int X, int Y) at, double now)
    {
        var skills = SkillsFor(owner);
        int maxEs = 0, esRecharge = 0, lifeRegen = 0;
        Collect(owner);
        for (int i = 0; i < snapshot.Length; i++)
        {
            var peer = snapshot[i];
            if (peer.Id != owner.Id && InstancePresence.IsInGame(peer)) Collect(peer);
        }
        uint shield = maxEs > 0 ? (uint)Math.Min(int.MaxValue, maxEs) : 0u;
        return (shield, esRecharge, Math.Max(0, lifeRegen));

        void Collect(Player caster)
        {
            if (!CasterCanShareAuras(caster)) return;
            var shared = caster.SharedAuras;
            var centre = caster.Walk.Position(now);
            for (int i = 0; i < shared.Count; i++)
            {
                var entry = shared[i];
                string family = AuraCatalog.Family(entry.Aura.EffectId);
                if (family is not ("Vitality" or "Discipline") || Dist(centre, at) > entry.Radius) continue;
                if (family == "Vitality")
                    lifeRegen = Math.Max(lifeRegen, ScaledDefensiveAuraStat(skills, entry.Aura, family, entry.Effect, Stat.BaseLifeRegenerationRatePerMinute));
                else
                {
                    maxEs = Math.Max(maxEs, ScaledDefensiveAuraStat(skills, entry.Aura, family, entry.Effect, Stat.BaseMaximumEnergyShield));
                    esRecharge = Math.Max(esRecharge, ScaledDefensiveAuraStat(skills, entry.Aura, family, entry.Effect, Stat.EnergyShieldRechargeRatePlusPct));
                }
            }
        }
    }

    public static TotemDefences TotemDefensiveAuras(Player owner, (int X, int Y) at, double now) =>
        TotemDefensiveAuras(owner, at, now, owner.Instance?.PlayersSnapshot);

    static TotemDefences TotemDefensiveAuras(Player owner, (int X, int Y) at, double now, Player[]? snapshot)
    {
        var skills = SkillsFor(owner);
        int detArmour = 0, detArmourMore = 0, graceEvasion = 0, graceEvasionMore = 0;
        int discEs = 0, discRecharge = 0, vitRegen = 0;
        int allRes = 0, fireRes = 0, coldRes = 0, lightRes = 0;
        int fireMax = 0, coldMax = 0, lightMax = 0, commanderRes = 0;
        bool ailmentImmune = false;
        Collect(owner);
        if (snapshot is not null)
        {
            for (int i = 0; i < snapshot.Length; i++)
            {
                var peer = snapshot[i];
                if (peer.Id != owner.Id && InstancePresence.IsInGame(peer)) Collect(peer);
            }
        }
        int armour = detArmour > 0
            ? (int)Math.Clamp(Math.Floor((double)detArmour * Math.Max(0d, 100d + detArmourMore) / 100d), 0, int.MaxValue)
            : 0;
        int evasion = graceEvasion > 0
            ? (int)Math.Clamp(Math.Floor((double)graceEvasion * Math.Max(0d, 100d + graceEvasionMore) / 100d), 0, int.MaxValue)
            : 0;
        uint maxShield = discEs > 0 ? (uint)Math.Min(int.MaxValue, discEs) : 0u;
        return new(armour, evasion, maxShield, discRecharge, Math.Max(0, vitRegen),
            fireRes + allRes + commanderRes, coldRes + allRes + commanderRes, lightRes + allRes + commanderRes,
            fireMax, coldMax, lightMax, ailmentImmune);

        void Collect(Player caster)
        {
            if (!CasterCanShareAuras(caster)) return;
            var shared = caster.SharedAuras;
            var centre = caster.Walk.Position(now);
            for (int i = 0; i < shared.Count; i++)
            {
                var entry = shared[i];
                if (Dist(centre, at) > entry.Radius) continue;
                var aura = entry.Aura;
                // Commander of Darkness grants elemental resistances from any eligible aura, including offensive auras.
                if (aura.CommanderElementalResistancePct > 0 && AuraCatalog.CommanderEligible(aura, skills))
                    commanderRes = Math.Max(commanderRes, aura.CommanderElementalResistancePct);
                string family = AuraCatalog.Family(aura.EffectId);
                switch (family)
                {
                    case "Determination":
                        detArmour = Math.Max(detArmour, ScaledDefensiveAuraStat(skills, aura, family, entry.Effect, Stat.BasePhysicalDamageReductionRating));
                        detArmourMore = Math.Max(detArmourMore, ScaledDefensiveAuraStat(skills, aura, family, entry.Effect, Stat.DeterminationAuraArmourPlusPctFinal));
                        break;
                    case "Grace":
                        graceEvasion = Math.Max(graceEvasion, ScaledDefensiveAuraStat(skills, aura, family, entry.Effect, Stat.BaseEvasionRating));
                        graceEvasionMore = Math.Max(graceEvasionMore, ScaledDefensiveAuraStat(skills, aura, family, entry.Effect, Stat.GraceAuraEvasionRatingPlusPctFinal));
                        break;
                    case "Discipline":
                        discEs = Math.Max(discEs, ScaledDefensiveAuraStat(skills, aura, family, entry.Effect, Stat.BaseMaximumEnergyShield));
                        discRecharge = Math.Max(discRecharge, ScaledDefensiveAuraStat(skills, aura, family, entry.Effect, Stat.EnergyShieldRechargeRatePlusPct));
                        break;
                    case "Vitality":
                        vitRegen = Math.Max(vitRegen, ScaledDefensiveAuraStat(skills, aura, family, entry.Effect, Stat.BaseLifeRegenerationRatePerMinute));
                        break;
                    case "PurityOfElements":
                        ailmentImmune = true;
                        allRes = Math.Max(allRes, ScaledDefensiveAuraStat(skills, aura, family, entry.Effect, Stat.BaseResistAllElementsPct));
                        break;
                    case "PurityOfFire":
                        fireRes = Math.Max(fireRes, ScaledDefensiveAuraStat(skills, aura, family, entry.Effect, Stat.BaseFireDamageResistancePct));
                        fireMax = Math.Max(fireMax, ScaledDefensiveAuraStat(skills, aura, family, entry.Effect, Stat.BaseMaximumFireDamageResistancePct));
                        break;
                    case "PurityOfIce":
                        coldRes = Math.Max(coldRes, ScaledDefensiveAuraStat(skills, aura, family, entry.Effect, Stat.BaseColdDamageResistancePct));
                        coldMax = Math.Max(coldMax, ScaledDefensiveAuraStat(skills, aura, family, entry.Effect, Stat.BaseMaximumColdDamageResistancePct));
                        break;
                    case "PurityOfLightning":
                        lightRes = Math.Max(lightRes, ScaledDefensiveAuraStat(skills, aura, family, entry.Effect, Stat.BaseLightningDamageResistancePct));
                        lightMax = Math.Max(lightMax, ScaledDefensiveAuraStat(skills, aura, family, entry.Effect, Stat.BaseMaximumLightningDamageResistancePct));
                        break;
                }
            }
        }
    }

    static bool TotemTakeHitLocked(Player player, TotemState.Totem totem, uint attackerId, SpawnedMonster attacker,
        MonsterAttack attack, double now, double multiplier, ushort sequence = MonsterActionSequence) =>
        TotemTakeHitLocked(player, totem, attackerId, attacker, attack, now, multiplier, sequence, out _);

    // hitRolled: the totem passed every refusal that comes before the hit's rolls.
    static bool TotemTakeHitLocked(Player player, TotemState.Totem totem, uint attackerId, SpawnedMonster attacker,
        MonsterAttack attack, double now, double multiplier, ushort sequence, out bool hitRolled)
    {
        hitRolled = false;
        double clock = AreaTime(player);
        if (!totem.Alive(clock) || FriendlyCastShieldBlocksLocked(player, attacker, totem.At, now)) return false;
        if (MercenaryChainHookContact(player, attackerId, attacker, attack, totem.At, now)) return false;
        hitRolled = true;
        var random = player.IncomingHitRandom;
        bool decoy = totem.DecoyRadius > 0;
        var snapshot = player.Instance?.PlayersSnapshot;
        var defences = HasAnyDefensiveSharedAura(player, snapshot)
            ? TotemDefensiveAuras(player, totem.At, now, snapshot) : default;
        if (!attack.Spell && !attack.Secondary && defences.Evasion > 0
            && !attack.GuaranteedAccuracy
            && GolemStat(SupportedSkill(player, totem.SkillId).Stats, Stat.TotemsCannotEvade) == 0
            && CharacterPlayerStats(player).GetValueOrDefault(Stat.TotemsCannotEvade) == 0
            && attacker.Effects[Stat.GlobalAlwaysHit] == 0
            && attacker.Effects[Stat.ResoluteTechnique] == 0
            && attacker.Effects[Stat.MapMonstersAlwaysHit] == 0)
        {
            int baseAccuracy = attacker.Effects.Accuracy(Monsters.BaseAccuracy(attacker.Variety, attacker.Level) ?? 0);
            uint blindId = attackerId != 0 ? attackerId : attacker.ObjectId;
            int accuracy = blindId != 0
                ? MonsterBlindRating(player, blindId, attacker, baseAccuracy, now, CharacterPlayerStats(player))
                : baseAccuracy;
            if (random.Next(100) >= DamageModel.AccuracyHitChance(defences.Evasion, accuracy)) return false;
        }
        ApplyMercenaryStrikeContact(player, attackerId, attacker, attack, totem.Id, totem.At, now, sequence);
        double sigil = decoy ? SigilEnemyDamageFactor(player, attacker, now) : 1;
        uint sourceId = attackerId != 0 ? attackerId : attacker.ObjectId;
        var tempHit = ApplyEnemyAttackResources(player.Area, sourceId, attacker, attack,
            MonsterTemporaryHit(attacker, attack, random, nearbyStats: null,
                altarAura: EldritchAltarAuraStats(player, attacker, PlayerStatValues(player), now)), now);
        var rolled = MonsterModHit(attacker, tempHit.Roll(random, BoneFeederHitUnlucky(attacker, now) ? -1 : 0),
            totem.Life, totem.MaxLife, random,
            out bool critical, now: now, cannotCrit: MonsterAttackCannotCrit(player, attacker, attack));
        double incoming = multiplier * CompanionTauntedHitAgainstOtherFactor(player, attacker, now) * SappedDamageFactor(attacker, now) * attacker.Ailments.ChillDamageDealtFactor(now);
        if (incoming != 1) rolled = rolled.Scale(incoming);
        int fireConversion = attacker.Ignites.ActivePhysicalConversion(now);
        int coldConversion = attacker.Effects[Stat.BaseFromEnemyPhysicalDamagePctToConvertToCold];
        int lightningConversion = attacker.Ailments.ShockPhysicalConversion(now);
        if (fireConversion > 0 || coldConversion > 0 || lightningConversion > 0)
        {
            var conversions = new Dictionary<uint, int>();
            AddAilmentConversions(conversions, fireConversion, coldConversion, lightningConversion);
            rolled = MonsterModEffects.ConvertHit(rolled,
                DamageStats.Conversion(conversions, Stats, attack: true));
        }
        rolled = LimitMonsterHitTypes(rolled, attack, attacker.Effects);
        // Totems/Totem.ot (the variety's base type) has -80% inherent damage taken. Its elemental and chaos resistances
        // are from MonsterTypes; defensive player/ally auras (Determination, Grace, Discipline, Vitality, Purities) apply.
        var variety = Monsters.Find(totem.VarietyId);
        if (sigil != 1) rolled = rolled.Scale(sigil);
        bool elementalHit = !rolled[DamageType.Fire].IsZero || !rolled[DamageType.Cold].IsZero || !rolled[DamageType.Lightning].IsZero;
        int eleResBonus = elementalHit
            ? ActorScale.Saturate((totem.MercenaryOwner is null ? (long)TotemElementalResistanceBonus(CharacterPlayerStats(player)) : 0) + totem.SkillElementalResistancePct)
            : 0;
        var resisted = rolled.Select((type, range) =>
        {
            if (range.IsZero) return range;
            if (type == DamageType.Physical)
            {
                int physHit = (int)Math.Clamp(Math.Round(range.Average), 0, int.MaxValue);
                int inherited = totem.MercenaryOwner is null
                    ? ActorScale.Saturate((long)player.Pools.ArmourAt(player.Walk.Moving(now))
                        * Math.Max(0, PlayerStat(player, Stat.TotemsGainPctOfPlayersArmour)) / 100)
                    : 0;
                int armour = ActorScale.Saturate((long)defences.Armour + inherited);
                int armourPdr = armour > 0 && physHit > 0
                    ? DamageModel.ArmourReduction(armour, physHit) : 0;
                int pdr = Math.Clamp(totem.PhysicalDamageReductionPct + armourPdr, 0, MonsterModEffects.MaxTotalPhysicalReduction);
                return range.Scale(1 - pdr / 100d);
            }
            int resistance = TotemUncappedResistance(variety, totem.Level, type, eleResBonus);
            var (added, maximum) = type switch
            {
                DamageType.Fire => (defences.FireResistance, defences.FireMaxResistance),
                DamageType.Cold => (defences.ColdResistance, defences.ColdMaxResistance),
                DamageType.Lightning => (defences.LightningResistance, defences.LightningMaxResistance),
                _ => (0, 0),
            };
            return range.Scale(1 - DamageModel.Capped(resistance + added, DamageModel.DefaultMaxResistance + maximum) / 100d);
        });
        double channelFactor = TotemChannels.TryGetValue(totem, out var channel) && channel.Active && channel.HitFactor != 1
            && totem.Movement?.Path.Moving(clock) != true && SpellTotemCurrent(player, totem)
            ? channel.HitFactor : 1;
        long preFrostDamage = Math.Max(0, (long)Math.Round(resisted.AverageTotal * .2 * channelFactor));
        long damage = preFrostDamage;
        if (decoy && attacker.Hostile)
            damage = AbsorbFrostShield(player, totem.At, attacker.Walk.Position(now), damage, now);
        long lifeDamage = damage;
        bool hadEnergyShield = false;
        if (damage > 0 && (defences.MaxEnergyShield > 0 || TotemVitality.TryGetValue(totem, out _)))
        {
            var vitality = TotemVitality.GetOrCreateValue(totem);
            SyncTotemShieldMaximum(vitality, defences.MaxEnergyShield, refill: false);
            hadEnergyShield = vitality.Shield.Current > 0;
            if (vitality.Shield.Maximum > 0)
            {
                double chaosRaw = resisted[DamageType.Chaos].Average * .2 * channelFactor;
                if (preFrostDamage > 0 && damage < preFrostDamage)
                    chaosRaw *= (double)damage / preFrostDamage;
                long chaosDamage = Math.Clamp((long)Math.Round(chaosRaw), 0, damage);
                long nonChaosDamage = damage - chaosDamage;
                int remainder = nonChaosDamage > 0
                    ? vitality.Shield.Damage((int)Math.Min(int.MaxValue, nonChaosDamage), bypass: false, clock)
                    : 0;
                if (nonChaosDamage == 0) vitality.Shield.Interrupt(clock);
                lifeDamage = remainder + chaosDamage;
            }
        }
        uint before = totem.Life;
        totem.Life = (uint)Math.Max(0, before - lifeDamage);
        if (attacker.Hostile && totem.Life > 0)
            PoisonTotemOnHit(player, totem, attacker, attack, rolled, critical, clock, random);
        if (totem.Life > 0 && attacker.Hostile && !defences.ElementalAilmentImmune)
            totem.Ailments.ChillFromHit(resisted.Scale(.2 * channelFactor), critical, totem.MaxLife, clock,
                key => MonsterHitAilmentStat(attacker.Effects, key), _ => 0, area: 1, coldTakenFromChill: false);
        if (totem.Life > 0 && damage > 0 && attacker.Hostile && !attack.Secondary
            && !attack.CannotStun && attacker.Effects[Stat.CannotStun] == 0
            && !(critical && resisted[DamageType.Cold].Min > 0 && !defences.ElementalAilmentImmune))
            StunTotemLocked(player, totem, attacker, attack, damage, resisted, hadEnergyShield, clock, random);
        if (totem.MercenaryOwner is null) RecoupTotemHitLocked(player, (uint)Math.Min(uint.MaxValue, damage), clock);
        if (attacker.Hostile && totem.MercenaryOwner is null) OnUniqueHitTotemHitLocked(player, totem, PlayerStatValues(player), clock);
        if (attacker.Hostile && totem.Life > 0 && FlamewoodTotems.TryGetValue(totem, out var flamewood))
        {
            if (attackerId == 0)
                attackerId = player.Area.Monsters.FirstOrDefault(entry => ReferenceEquals(entry.Value, attacker)).Key;
            TriggerFlamewoodLocked(player, totem, flamewood, attackerId, attacker, Math.Max(now, clock));
        }
        if (totem.Life == 0)
        {
            TotemVitality.Remove(totem);
            totem.DiedAt = clock;
            EndStormBurstTotem(player, totem, clock);
            if (totem.MercenaryOwner is null) TotemsDiedLocked(player, clock, CharacterPlayerStats(player));
        }
        if (!attack.Spell && !attack.Secondary && !MonsterDamageSuppressed(attacker, now))
        {
            MercenaryRelicOnAttackHitLocked(player, attacker, now);
            GainEnemyTraumaLocked(player, sourceId, attacker, attack, now);
            GainMercenaryChainRage(player, sourceId, attacker, attack, totem.Id, totem.At, now);
        }
        return true;
    }

    static void PoisonTotemOnHit(Player player, TotemState.Totem totem, SpawnedMonster attacker, MonsterAttack attack,
        DamagePacket rolled, bool critical, double now, Random random)
    {
        if (PlayerStat(player, Stat.TotemChaosImmunity) != 0) return;
        var effects = attacker.Effects;
        int Get(uint stat) => effects[stat];
        if (Get(Stat.NeverAnyAilment) != 0 || Get(Stat.NeverDamagingAilments) != 0 || MonsterPoisons.Prohibited(Get)) return;
        bool attackHit = !attack.Spell && !attack.Secondary;
        if (Get(Stat.KeystoneElementalOverload) != 0) critical = false;
        if (!critical && Get(Stat.KeystoneAilmentCrit) != 0) return;
        double hitCriticalMultiplier = critical ? MonsterCriticalDamageFactor(effects, 0) : 1;
        var baseHit = critical ? rolled.Scale(1 / hitCriticalMultiplier) : rolled;
        var limits = MonsterPoisons.SourceLimits.Read(Get);
        double physical = limits.Allows(DamageType.Physical) ? baseHit[DamageType.Physical].Min : 0;
        double chaos = limits.ChaosBlocked ? 0 : baseHit[DamageType.Chaos].Min;
        bool allDamage = Get(Stat.AllDamageCanPoison) != 0;
        double elemental = limits.OnlyChaos ? 0
            : (allDamage || Get(Stat.BaseFireDamageCanPoison) != 0 ? baseHit[DamageType.Fire].Min : 0)
            + (allDamage || Get(Stat.BaseColdDamageCanPoison) != 0 ? baseHit[DamageType.Cold].Min : 0)
            + (allDamage || Get(Stat.BaseLightningDamageCanPoison) != 0 ? baseHit[DamageType.Lightning].Min : 0);
        double poisonBase = physical + chaos + elemental;
        if (!(poisonBase > 0)) return;

        int stacks = totem.IncomingPoisons?.Stacks(now) ?? 0;
        if (Get(Stat.CannotPoisonPoisonedEnemies) != 0 && stacks > 0
            || Get(Stat.CannotPoisonEnemiesWithXPoisons) is > 0 and var limit && stacks >= limit) return;

        long PoisonChance(Func<uint, int> read) => read(Stat.BaseChanceToPoisonOnHitPct)
            + (attackHit ? read(Stat.ChanceToPoisonOnHitWithAttacksPct)
                : attack.Spell && !attack.Secondary ? read(Stat.SpellsChanceToPoisonOnHitPct) : 0);
        long chance = PoisonChance(Get) + Math.Max(0, attack.PoisonChance)
            + (chaos > 0 ? Get(Stat.ChaosDamageChanceToPoisonPct) : 0);
        if (Get(Stat.GlobalPoisonOnHit) != 0 || attackHit && Get(Stat.BaseAttacksPoison) != 0
            || chaos > 0 && Get(Stat.ChaosDamagePoisons) != 0)
            chance = Math.Max(100, chance);
        if (chance <= 0) return;

        bool spellHit = !attackHit && attack.Spell && !attack.Secondary;
        double increased = (double)Get(Stat.DamageOverTimePlusPct) + Get(Stat.BaseAilmentDamagePlusPct)
            + (attackHit ? Get(Stat.AttackAilmentDamagePlusPct)
                : spellHit ? Get(Stat.DamageOverTimePlusPctWithSpells) : 0)
            + Get(Stat.ChaosDamageOverTimePlusPct) + Get(Stat.BasePoisonDamagePlusPct);
        long multiplier = (long)Get(Stat.DotMultiplierPlus) + Get(Stat.AilmentDotMultiplierPlus)
            + (attackHit ? Get(Stat.DamageOverTimeMultiplierPlusWithAttacks)
                : spellHit ? Get(Stat.DamageOverTimeMultiplierPlusWithSpells) : 0);
        double DotFactor(uint typed, uint ailment, uint crit) =>
            Math.Max(0, 1 + (multiplier + Get(typed) + Get(ailment)
                + (critical ? 30L + Get(Stat.CriticalAilmentDotMultiplierPlus) + Get(crit) : 0)) / 100d);
        double More(uint stat) => Math.Max(0, 1 + Get(stat) / 100d);
        double poisonSpeed = MonsterPoisons.Faster(Get);
        if (poisonSpeed <= 0) return;
        double dps = poisonBase * .30 * poisonSpeed
            * Math.Max(0, 1 + increased / 100d)
            * DotFactor(Stat.ChaosDotMultiplierPlus, Stat.PoisonDotMultiplierPlus, Stat.CriticalPoisonDotMultiplierPlus)
            * More(Stat.MonsterPoisonDamagePlusPctFinal)
            * More(Stat.ActiveSkillPoisonDamagePlusPctFinal)
            * (critical ? More(Stat.PoisonFromCriticalStrikesDamagePlusPctFinal) : 1);
        if (!(dps > 0)) return;
        double durationMultiplier = MonsterIgnites.DurationMultiplier(Get)
            * More(Stat.ActiveSkillAilmentDurationPlusPctFinal);
        double poisonBaseSeconds = attack.PoisonSeconds > 0 ? attack.PoisonSeconds : Ailments.PoisonDurationSeconds;
        double seconds = MonsterPoisons.BaseSeconds(Get) * (poisonBaseSeconds / Ailments.PoisonDurationSeconds)
            * durationMultiplier / poisonSpeed * More(Stat.ActiveSkillPoisonDurationPlusPctFinal);
        if (!(seconds > 0)) return;
        var settings = new MonsterPoisons.Settings((int)Math.Clamp(chance, 0, 100), dps, dps, dps, dps, seconds);
        (totem.IncomingPoisons ??= new()).TryApply(settings, critical, now, 0, false, random);
    }

    static void StunTotemLocked(Player player, TotemState.Totem totem, SpawnedMonster attacker,
        MonsterAttack attack, long damage, DamagePacket resisted, bool hadEnergyShield, double now, Random random)
    {
        var stun = MinionIncomingStun(attacker, attack, damage, resisted) with
        {
            Guaranteed = attacker.Effects[Stat.AlwaysStun] != 0,
        };
        double chance = HitReaction.EffectiveChance(stun, totem.MaxLife, hadEnergyShield);
        if (chance <= 0 || (totem.MercenaryOwner is null && PlayerStat(player, Stat.TotemsCannotBeStunned) != 0)
            || chance < 100 && random.NextDouble() * 100 >= chance) return;
        double seconds = .35 * Math.Max(0, 1 + stun.DurationPct / 100d) * (stun.Melee ? 1.5 : 1);
        if (seconds <= 0) return;
        totem.StunnedUntil = Math.Max(totem.StunnedUntil, now + seconds);
        if (ConduitTotemActions.TryGetValue(totem, out var watched) && watched.Action == totem.CastInterruption)
            watched.Until = now;
        totem.CastInterruption++;
        if (totem.TauntAt is null) return;
        totem.TauntAt = null;
        totem.DecoyActionInterrupted = true;
    }
}
