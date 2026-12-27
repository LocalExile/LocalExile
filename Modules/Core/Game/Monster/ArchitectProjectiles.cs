using GameServer.Core.Projectiles;
using static Game;
using static Program;

internal static class ArchitectProjectiles
{
    internal const int Nova = 8531, Ruckus = 7943;
    const int First = 6505, Last = 6510;

    internal static bool Child(MonsterCatalog.Variety? variety, int effect) =>
        effect is >= First and <= Last && variety?.GrantedEffects?.Contains(Ruckus) == true;

    internal static IReadOnlyList<MonsterKitHooks.ComboEventBinding> Bindings(MonsterCatalog.Variety variety,
        MonsterKitHooks.ComboEventBinding cascade)
    {
        // pentagram_01 has three nova_epic events separated by eight nova events each.
        // The server chooses the mix. Cycle the six granted paths and fan all six on
        // the accents. The clone has the same set, without the independent 8531 nova.
        List<MonsterKitHooks.ComboEventBinding> events = [cascade];
        int[] shots = [.. variety.GrantedEffects!.Where(e => e is >= First and <= Last)];
        if (shots.Length == 0) return events;
        for (int i = 0; i < 16; ++i)
            events.Add(new("nova", shots[i % shots.Length], MonsterComboDispatch.Projectile));
        events.Add(new("nova_epic", shots[0], MonsterComboDispatch.Projectile));
        return events;
    }

    internal static MonsterAttack? Attack(Player player, MonsterCatalog.Variety variety, byte level, int effect, MonsterAttack raw)
    {
        // LunarisGlaiveProjectile selects the phantasm for art 4 (141cb5d70).
        // Reuse its native speed and contact size from the matching spell projectile.
        var catalog = SkillsFor(player);
        if (catalog.ArtVariation(effect) != 4 || catalog.MonsterProjectile(Nova) is not { } shot) return null;
        var stats = GolemData.Skill(catalog, effect, level).Stats;
        int count = Math.Max(1, stats.GetValueOrDefault(Stat.BaseNumberOfProjectiles))
            + stats.GetValueOrDefault(Stat.NumberOfAdditionalProjectiles);
        return raw with
        {
            Range = Math.Max(raw.Range, variety.AggroRange),
            Ranged = true, Release = null,
            Projectile = shot with { Count = count, SpreadRadians = Math.Tau, Variation = 0, SpellMortarRow = 0 }
        };
    }

    internal static void Fire(Player player, uint id, SpawnedMonster monster, int action, ushort sequence,
        MonsterComboStep step, (int X, int Y) origin, (int X, int Y) aim)
    {
        if (step.ChildAttack.Projectile is not { } shot) return;
        var attack = step.ChildAttack with { Release = new("pentagram_01", step.Fraction, step.Point, false) };
        Launch(player, id, monster, attack, shot, action, aim, sequence, origin,
            step.EventName == "nova_epic" ? Epic : null);

        // These six variants differ only in path. One simultaneous volley
        // shares the runtime's per-victim hit rule, even at the muzzle.
        ProjectileUse Epic(ProjectileUse use)
        {
            var catalog = SkillsFor(player);
            var paths = monster.Variety!.GrantedEffects!.Where(e => e is >= First and <= Last)
                .Select(e => Glaive(use.Profile, id, sequence, attack with { Effect = e },
                    GolemData.Skill(catalog, e, monster.Level).Stats.GetValueOrDefault).Legs!).ToArray();
            int each = use.Profile.Count;
            return use with { Profile = use.Profile with
            {
                Count = Math.Min(256, each * paths.Length),
                Legs = i => paths[i / each](i % each),
            } };
        }
    }

    // A spark summon (DelayedSparks.DelayedSparkPairs) places a
    // UseSkillOnceDaemon that grants only its nova. Emit it from the marker,
    // independently of the summoner's current action, without another visible
    // actor.
    internal static void Spark(Player player, uint id, SpawnedMonster monster, (int X, int Y) at,
        ushort sequence, int effect)
    {
        var pair = SparkPair(effect);
        if (pair is null) return;
        var daemon = pair.Value.Daemon;
        effect = pair.Value.Spark;
        var catalog = SkillsFor(player);
        if (daemon >= Monsters.All.Count) return;
        var body = Monsters.All[daemon];
        var ge = body?.GrantedEffects;
        if (ge is null || ge.Count != 1 || ge[0] != effect) return;
        if (catalog.ActionHash(effect) is not ushort hash
            || BossKits.ArtShot(catalog, effect, monster.Level) is not { } shot) return;
        var stats = GolemData.Skill(catalog, effect, monster.Level).Stats;
        double life = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        int variation = stats.GetValueOrDefault(Stat.SparkRandomDurationPct);
        var raw = BossKits.AttackFor(player, body!, monster.Level, effect, (ushort)(hash & 0x3fff)) with
            { Effect = effect, Projectile = shot };
        // The nova takes the summoner's rarity and map modifiers (damage, added projectiles), as its own kit casts do.
        var mods = monster.Mods.Effects;
        var attack = (mods.Ids.Count > 0
            ? BossKits.ScaleOwnedKit([new MonsterKitSkill(effect, raw, 0)], mods, monster.Level)[0].Attack
            : BossKits.ApplyNativeConversion(raw, monster.Level));
        Launch(player, id, monster, attack, attack.Projectile!, monster.ActionGeneration,
            (at.X + 150, at.Y), sequence, at,
            use => use with { Profile = use.Profile with
            {
                Legs = i => new SparkLegs(sequence, i, id, life, variation, use.Profile.Speed),
                LegLeash = 150,
            } });
    }

    // Each session tests its own player. Keep the same aim, seed and release
    // point on every copy, with just one session publishing the visuals.
    internal static void Launch(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        SkillCatalog.MonsterProjectileInfo shot, int action, (int X, int Y) aim, ushort sequence,
        (int X, int Y)? origin, Func<ProjectileUse, ProjectileUse>? shape = null)
    {
        var area = player.Area;
        var from = origin ?? monster.Walk.Position(AreaTime(player));
        // A spark nova placed by a marker outlives the action that set it off; every other shot ends with its action.
        bool Current(Player p) => p.Area == area && p.PlayerLife > 0 && !InGracePeriod(p)
            && (IsSparkNova(attack.Effect) ? MonsterPresent(p, id, monster)
                : MonsterActionCurrent(p, id, monster, action));
        var peers = player.Instance.PlayersExcept(player.Id).Prepend(player)
            .Where(p => Current(p) && InWakeZone(from, p.Walk.Position(AreaTime(p)))).ToArray();
        ProjectileSession? visible = null;
        ObjectProjectileOffense[]? paths = null;
        foreach (var peer in peers)
        {
            var session = ProjectilesFor(peer);
            session.Advance();
            session.Schedule(session.Runtime.Now, () => Current(peer), () =>
            {
                if (visible?.Active != true) visible = session;
                var use = MonsterProjectileUse(session, id, monster, attack, shot, action, orderedAim: aim,
                    sequence: sequence, releasedFrom: origin, hideVisual: visible != session);
                if (shape is not null) use = shape(use);
                if (peers.Length == 1 || use.Profile is not { Pierce: 0, Split: 0, Chain: 0, Fork: 0 }
                    || use.Payload is not HostileProjectileOffense offense) return use;
                paths ??= VolleyPaths(offense, visible, use.Profile.Count);
                return use with { ProjectilePayloads = paths };
            });
        }
    }

    // Non-piercing flights in a party have one victim. Compare actual contact
    // times after the area frame so the first session stepped cannot win a
    // later hit. Each copy still traces the terrain and moving players.
    // One volley hits a minion or totem once: every projectile of the volley shares
    // one set of struck victims, so a later copy cannot hit the same one twice.
    internal static ObjectProjectileOffense[] VolleyPaths(HostileProjectileOffense shot, ProjectileSession visible,
        int count)
    {
        var struck = new HashSet<uint>();
        return Enumerable.Range(0, count).Select(_ => Path(shot, visible, struck)).ToArray();
    }

    internal static ObjectProjectileOffense Path(HostileProjectileOffense shot, ProjectileSession visible,
        HashSet<uint>? struck = null)
    {
        // Every contact of the flight stays a candidate until one of them is really hit.
        struck ??= new HashSet<uint>();
        var contacts = new List<(ProjectileSession Session, ProjectileDamage Contact)>();
        bool taken = false;
        void DiscardCopy(ProjectileDamage contact)
        {
            if (visible.Active)
                visible.ScheduleContact(visible.Runtime.Now, () => true, () =>
                    visible.Runtime.Discard(u => ReferenceEquals(u.Payload, contact.Projectile.Use.Payload)));
        }
        void Resolve(ProjectileSession session, ProjectileDamage contact, int waits)
        {
            if (taken) return;
            // An earlier candidate goes first. A disconnected one no longer counts, and the wait is bounded (8
            // ticks, about a quarter second) so that a session that stops stepping cannot swallow the hit.
            if (waits > 0 && contacts.Any(c => c.Session.Active
                && (c.Contact.At < contact.At
                    || c.Contact.At == contact.At && c.Contact.Target.Id < contact.Target.Id)))
            {
                session.ScheduleContact(session.Runtime.Now + ProjectileRuntime.TickQuanta, () => !taken,
                    () => Resolve(session, contact, waits - 1));
                return;
            }
            contacts.Remove((session, contact));
            // A minion or totem an earlier projectile of this volley already struck: no second hit.
            if (contact.Target.Id != session.Player.Id && struck.Contains(contact.Target.Id))
            {
                taken = true;
                DiscardCopy(contact);
                return;
            }
            if (HostileHit(session, contact, shot) == ProjectileHitResult.Miss) return;
            if (contact.Target.Id != session.Player.Id) struck.Add(contact.Target.Id);
            taken = true;
            DiscardCopy(contact);
        }
        ProjectileHitResult Contact(ProjectileSession session, ProjectileDamage contact)
        {
            var player = session.Player;
            // A piercing shot keeps each copy's own flight; once one copy has taken the victim the rest miss.
            if (contact.Projectile.Use.TargetPierce?.Invoke(contact.Target) == true)
                return taken ? ProjectileHitResult.Miss : HostileHit(session, contact, shot);
            if (contact.Target.Id == player.Id)
            {
                // A paused or immune player is passed through, not counted as the flight's one victim.
                if (InGracePeriod(player) || player.Paused || player.Immune) return ProjectileHitResult.Miss;
            }
            // FlightIntercepts (a Game partial in DelayedSparks) tests the four interceptors HostileHit uses:
            // OwnedFighter golems, the live Companion, DarkEffigyBodies and the player's Totems.
            else if (!FlightIntercepts(player, contact.Target.Id))
                return HostileHit(session, contact, shot);
            // A minion or totem this volley already struck: the ledger blocks the copy, no second hit.
            if (contact.Target.Id != player.Id && struck.Contains(contact.Target.Id))
                return ProjectileHitResult.Blocked;
            // A candidate met after the victim is taken flies on instead of blocking the copy.
            if (taken) return ProjectileHitResult.Miss;
            contacts.Add((session, contact));
            long afterFrame = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(AreaTime(player))) + 1;
            session.ScheduleContact(afterFrame, () => !taken, () => Resolve(session, contact, 8));
            // A minion candidate must let the copy fly on: Resolve stops the copy only when the hit lands.
            return contact.Target.Id == player.Id ? ProjectileHitResult.Blocked : ProjectileHitResult.Miss;
        }
        return new(shot.Label, Contact) { Presentation = shot.Presentation };
    }

    internal static ProjectileProfile Glaive(ProjectileProfile profile, uint id, ushort sequence,
        MonsterAttack attack, Func<uint, int> stat)
    {
        double ax = stat(Stat.LunarisGlaiveAccelerationX) / WorldUnits.PerCell;
        double ay = stat(Stat.LunarisGlaiveAccelerationY) / WorldUnits.PerCell;
        // Each nova projectile starts at a random bearing. Give simultaneous
        // releases separate seeds without changing the parent sequence on hits.
        int offset = (int)Math.Round((attack.Release?.Fraction ?? 0) * ushort.MaxValue);
        ushort seed = unchecked((ushort)(sequence + offset + (attack.Effect ?? First) - First));
        return profile with { Legs = index => new Arc(seed, id, index, ax, ay, profile.Range) };
    }

    // Integrate v*t + a*t²/2 (141cb5720), following each chord through the
    // ordinary projectile runtime so terrain, players and the two views agree.
    sealed class Arc(ushort seed, uint actor, int index, double ax, double ay, double range) : IProjectileLegs
    {
        ProjectileVector velocity, acceleration;
        double elapsed;

        public double Lifetime { get; private set; }
        public bool EndsAfterLegs => true;
        public ProjectileLeg First(ProjectileVector from, ProjectileVector aim) => First(from, aim, (aim - from).Length);
        public ProjectileLeg First(ProjectileVector from, ProjectileVector aim, double launchSpeed)
        {
            var rng = new AnimationVariantSelector.NativeRandom([seed, (uint)(index + 2), actor, 0, 0, 0, 0, 0]);
            float angle = rng.Range(0, MathF.Tau);
            velocity = new ProjectileVector(0, -launchSpeed).Rotate(angle);
            acceleration = new ProjectileVector(((seed + index) & 1) == 0 ? -ax : ax, ay).Rotate(angle);
            // Limit the ordinary hostile flight time to the native 9782.608 world units.
            Lifetime = Math.Min(range, 900) / launchSpeed;
            return Next(from, false);
        }

        public ProjectileLegTurn? NextTurn(ProjectileVector from, bool blocked) =>
            blocked || elapsed >= Lifetime ? null : new ProjectileLegTurn(Next(from, false));

        public ProjectileLeg Next(ProjectileVector from, bool blocked)
        {
            // Cap the maximum deviation from the parabola at a quarter cell.
            double dt = Math.Min(Lifetime - elapsed, Math.Sqrt(2 / acceleration.Length));
            var delta = (velocity + acceleration * (elapsed + dt * .5)) * dt;
            elapsed += dt;
            return new(from + delta, delta.Length / dt);
        }
    }
}
