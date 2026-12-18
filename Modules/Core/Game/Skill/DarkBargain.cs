using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.Projectiles;
using GameServer.Core.World;

public static partial class Game
{
    // Dark Bargain (DarkPact; Dark Pact before 3.29): at the cast's contact it takes the player's skeleton nearest the aimed
    // point (else nearest the player), sacrifices skeletal_chains_aoe_%_health_dealt_as_chaos_damage of its maximum life
    // (never its last point: not damage, so it cannot kill) and explodes there, adding the sacrificed life as base chaos
    // damage. It then chains number_of_chains times, each to the nearest unvisited skeleton, which pays and explodes the
    // same way. With no skeleton in reach it sacrifices that share of the player's maximum life instead, explodes around
    // the player and deals skeletal_chains_no_minions_damage_+%_final more damage (even if no life could be paid).
    const string DarkBargainSkin = "default";
    const string TrarthanBargain = "DarkPactAltX";
    const ushort TrarthanRuin = 2632; // dark_pact_ruin
    const int TrarthanRuinThreshold = 7;
    public const string DarkBargainSkeletonAo = "Metadata/Effects/Spells/skeletal_chains/minion_explode.ao";
    public const string DarkBargainPlayerAo = "Metadata/Effects/Spells/skeletal_chains/explosion.ao";
    // ESTIMATE: no table carries how far the skill looks for a skeleton or how far a chain jumps.
    public const int DarkBargainSeekRadius = 40;
    public const int DarkBargainChainRadius = 40;
    public const double DarkBargainChainSeconds = 0.1;
    const int DarkBargainArtMs = 1500;

    // Traps and mines are life actors with one point (the same rule Blood Offering uses for placed devices in
    // MinionUtility.cs). Dark Bargain's no-skeleton branch sacrifices a percentage of the caster's maximum life and
    // never takes the last point: 12% of 1 life floors to 0, so a placed device pays no life, but still takes the
    // no-skeleton skill part and its skeletal_chains_no_minions_damage_+%_final more multiplier. Native reports for
    // trap/mine Dark Pact agree it sacrifices no life; PoB's preDamageFunc substitutes TotemLife only for totems and
    // models no trap/mine life pool, so this one-point device rule is the data-driven proxy policy for both Dark
    // Bargain and Dark Bargain of Trarthus.
    public const uint PlacedDeviceLife = 1;

    public static bool IsDarkBargain(Player player, int effect) =>
        SkillsFor(player).EffectId(effect) is "DarkPact" or "DarkPactRoyale" or "DarkPactAltY";

    static double DarkBargainSelfMore(IReadOnlyDictionary<uint, int> stats) =>
        Math.Max(0, 1 + stats.GetValueOrDefault(global::Stat.SkeletalChainsNoMinionsDamagePlusPctFinal) / 100d);

    // Shared skeleton selection and life payment for direct, totem, trap/mine and trigger casts. The owner's skeletons
    // always pay (and are mutated once); life is the caster's own pool: the player's, a totem's, or a placed device's
    // one point (PlacedDeviceLife: which cannot be sacrificed, matching Trarthan Bargain). Returns the blasts, whether
    // the caster paid itself, and the caster's remaining life.
    static (List<((int X, int Y) At, int Sacrificed, uint Skeleton)> Blasts, bool Self, uint RemainingLife) DarkBargainPrepare(
        Player player, IReadOnlyDictionary<uint, int> skillStats, (int X, int Y) aim, (int X, int Y) casterAt,
        double now, uint life, uint maxLife, int extraChains = 0)
    {
        int percent = Math.Max(0, skillStats.GetValueOrDefault(global::Stat.SkeletalChainsAoePctHealthDealtAsChaosDamage));
        var stats = CharacterPlayerStats(player);
        int chains = FinalChainCount((long)skillStats.GetValueOrDefault(global::Stat.NumberOfChains) + extraChains
            + stats.GetValueOrDefault(global::Stat.NumberOfChains),
            skillStats.GetValueOrDefault(global::Stat.SupportChainCountPlusPctFinal));
        var skeletons = player.Summons.Fighters.Values
            .Where(g => g.Definition.Kind is ("Skeleton" or "VaalSkeleton") && GolemCurrent(player, g)
                && !g.Monster.Dead && g.Monster.Life > 0)
            .ToDictionary(g => g.Id);
        var blasts = new List<((int X, int Y) At, int Sacrificed, uint Skeleton)>();
        foreach (var blast in DarkBargainChain(
            [.. skeletons.Values.Select(g => (g.Id, g.Monster.Walk.Position(now), g.Monster.Life, g.Monster.MaxLife))],
            aim, casterAt, percent, chains, ArcChainRange(DarkBargainChainRadius,
                (long)skillStats.GetValueOrDefault(global::Stat.ChainingRangePlusPct) + stats.GetValueOrDefault(global::Stat.ChainingRangePlusPct))))
        {
            var m = skeletons[blast.Skeleton].Monster;
            if (blast.Sacrificed > 0)
            {
                m.Life -= (uint)blast.Sacrificed;
                player.Minions.OutputQueue.Add(new([], null, blast.Skeleton, m, PlayerMinions.OutputKind.Life));
            }
            blasts.Add(blast);
        }
        if (blasts.Count == 0)
        {
            int paid = DarkBargainLifePaid(life, maxLife, percent);
            return ([(casterAt, paid, 0)], true, life - (uint)Math.Min((int)life, paid));
        }
        return (blasts, false, life);
    }

    static (List<((int X, int Y) At, int Sacrificed, uint Skeleton)> Blasts, bool Self, uint RemainingLife) DarkBargainPlacedPrepare(
        Player player, IReadOnlyDictionary<uint, int> skillStats, (int X, int Y) aim, double now) =>
        DarkBargainPrepare(player, skillStats, aim, aim, now, PlacedDeviceLife, PlacedDeviceLife);

    static long GainTrarthanRuin(Player owner, uint caster, ushort skill, IReadOnlyDictionary<uint, int> stats,
        uint life, uint maxLife, out uint sacrificed)
    {
        var buffs = owner.Area.Buffs;
        int count = (buffs.Get(caster, TrarthanRuin, caster)?.Stacks ?? 0) + 1;
        int extraChance = stats.GetValueOrDefault(Stat.DarkPactChanceToGainAnAdditionalRuinPct);
        if (extraChance > 0 && RandomRolls.Chance(extraChance, 100, AreaRng(owner))) count++;
        if (count < TrarthanRuinThreshold)
        {
            buffs.Set(caster, new(TrarthanRuin, caster, skill, Stacks: (ushort)count, KeepInstance: true));
            sacrificed = 0;
            return 0;
        }

        buffs.Clear(caster, TrarthanRuin, caster);
        int percent = stats.GetValueOrDefault(Stat.DarkPactSacrificePctLifeFromMaxRuin);
        sacrificed = (uint)DarkBargainLifePaid(life, maxLife, percent);
        return sacrificed * (long)Math.Max(0, stats.GetValueOrDefault(Stat.DarkPactChaosDamageAddedFromSacrificePlusPct)) / 100;
    }

    static async Task DarkBargainCast(Player player,
        ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) to,
        int repeat, int? actionToken, CooldownUseTicket? cooldownUse, SkillCriticalRoll? criticalRoll, SacrificeUse sacrifice,
        double sealDelay = 0, double reoccurrenceMore = 1, bool immediate = false, Func<bool>? triggeredCurrent = null)
    {
        if (CastMs(player, gem.Effect, skillId) is not int castMs) return;
        bool Current() => !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && (triggeredCurrent?.Invoke() ?? true)
            && (cooldownUse?.Current(player) ?? (actionToken is null || player.ActionCount == actionToken));
        double delay;
        delay = immediate ? 0 : sealDelay + castMs / 1000.0 * (repeat + Animations.SpellAreaRelease(SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject));
        if (!immediate) await AreaDelay(player, Math.Max(0.05, delay));
        await WhilePaused(player);
        if (!Current())
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} dark bargain: cast replaced before its contact, nothing sacrificed");
            return;
        }
        var skillStats = SupportedSkill(player, skillId).Stats;
        int Stat(uint k) => skillStats.GetValueOrDefault(k);
        int percent = Math.Max(0, Stat(global::Stat.SkeletalChainsAoePctHealthDealtAsChaosDamage));
        var beidat = CastingBeidatSpell(player, skillId);
        List<((int X, int Y) At, int Sacrificed, uint Skeleton)> blasts;
        bool self;
        int epoch = player.ProjectileEpoch;
        using (ProjectileMutation(player))
        {
            if (!Current() || !sacrifice.Current) return;
            double now = ProjectileWorldTime(player);
            var playerAt = player.Walk.Position(now);
            (blasts, self, uint remaining) = DarkBargainPrepare(player, skillStats, to, playerAt, now,
                player.PlayerLife, player.PlayerMaxLife, beidat?.Chains ?? 0);
            if (self) player.PlayerLife = remaining;
        }
        double more = self ? DarkBargainSelfMore(skillStats) : 1;
        int RepeatAreaStat(uint stat) => skillStats.GetValueOrDefault(stat)
            + (stat == global::Stat.FinalRepeatOfSpellsAreaOfEffectPlusPct ? PlayerStat(player, stat) : 0);
        int repeatArea = RepeatSpellAreaIncrease(RepeatAreaStat, repeat, repeat == SpellRepeats(player, skillId, gem.Effect));
        var areaStats = new Dictionary<uint, int>(skillStats)
            { [SkillArea.BaseIncreased] = ActorScale.Saturate((long)skillStats.GetValueOrDefault(SkillArea.BaseIncreased) + repeatArea) };
        int radius = SkillRadius(player, areaStats, true, gem.Effect);
        string ao = self ? DarkBargainPlayerAo : DarkBargainSkeletonAo;
        Console.WriteLine($"[gateway] {player.Connection.Remote} dark bargain: {(self ? "own life" : $"{blasts.Count} skeleton(s)")}, "
            + $"sacrificed [{string.Join(", ", blasts.Select(b => b.Sacrificed))}] ({percent}%), radius {radius}, more x{more:0.##}");
        // The art is drawn at MiscAnimated __col4 world units at scale 1 (SkeletalChainsExplodePlayer 200,
        // SkeletalChainsExplode 120): scale it to the blast's radius.
        float scale = (float)(radius * (250.0 / 23) / (Art.ArtRadius(ao) ?? (self ? 200 : 120)));
        Console.WriteLine($"[gateway] {player.Connection.Remote} dark bargain skin {DarkBargainSkin}: art {ao}");
        var art = new List<uint>();
        for (int i = 0; i < blasts.Count; i++)
        {
            if (i > 0) await AreaDelay(player, DarkBargainChainSeconds);
            if (player.Closed || player.LeavingArea || !player.ProjectileActive(epoch)) break;
            var (at, paid, skeleton) = blasts[i];
            uint effect;
            effect = player.TakeObjectId();
            art.Add(effect);
            await Send(player, InstanceEntities.CreateObject(effect, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                new EffectObject(at.X, at.Y, ao) { Flags0 = EffectObject.FixedRotation, Scale = scale }.Blob()),
                $"0x02bb create effect 0x{effect:x} {ao} at ({at.X}, {at.Y}) scale {scale:0.##}");
            await Send(player, InstanceProtocol.EnterWakeZone(effect), null);
            int addedChaos = paid;
            Console.WriteLine($"[gateway] {player.Connection.Remote} dark bargain blast {i + 1}/{blasts.Count} at ({at.X}, {at.Y})"
                + $"{(skeleton != 0 ? $" skeleton 0x{skeleton:x}" : "")}: paid {paid}, added chaos {addedChaos}");
            await AreaSkillHitForUse(null, player, skillId, gem, at, at, immediate: true,
                repeat: repeat, criticalRoll: criticalRoll, sacrifice: sacrifice,
                baseChaos: paid, damageMore: more * reoccurrenceMore,
                hitAndAilmentMore: beidat?.More ?? 1, triggeredCurrent: triggeredCurrent);
        }
        if (art.Count > 0)
            _ = AreaFrames.Start(async () =>
            {
                await AreaDelay(player, DarkBargainArtMs / 1000.0);
                foreach (uint effect in art)
                    if (player.ProjectileActive(epoch)) await Send(player, InstanceProtocol.RemoveObject(effect), null);
            });
    }

    // Spell-totem proxy: the totem owns its life and stats; the skeletons remain the owner's.
    static void ScheduleDarkBargainTotem(Player player, ProjectileSession session, TotemState.Totem totem,
        (int X, int Y) aim, ushort sequence, Func<bool> current, Func<bool>? pending = null)
    {
        var lifetime = CombatLifetime;
        var source = SupportedSkill(player, totem.SkillId);
        var stats = source.Stats;
        int radius = SkillRadius(player, stats, spell: true, totem.Effect);
        bool Current() => session.Active && ReferenceEquals(lifetime, CombatLifetime) && current()
            && SpellTotemCurrent(player, totem);
        bool Pending() => Current() && (pending?.Invoke() ?? true);
        long due = Math.Max(session.Runtime.Now, ProjectileRuntime.Time(totem.NextCast));
        session.ScheduleContact(due, Pending, () =>
        {
            if (!Current()) return;
            List<((int X, int Y) At, int Sacrificed, uint Skeleton)> blasts;
            bool self;
            using (ProjectileMutation(player, advance: false))
            {
                if (!Current()) return;
                double now = ProjectileWorldTime(player);
                var beidat = CastingBeidatSpell(player, totem.SkillId);
                (blasts, self, uint remaining) = DarkBargainPrepare(player, stats, aim, totem.At, now,
                    totem.Life, totem.MaxLife, beidat?.Chains ?? 0);
                if (self && remaining != totem.Life)
                {
                    totem.Life = remaining;
                    session.World(totem.Id, InstanceProtocol.LifeUpdate(totem.Id, totem.Life));
                }
            }
            double more = self ? DarkBargainSelfMore(stats) : 1;
            var critical = CaptureSkillCriticalRoll(player, totem.SkillId);
            long start = session.Runtime.Now;
            for (int i = 0; i < blasts.Count; i++)
            {
                var blast = blasts[i];
                void Release() => TotemNovaLocked(player, session, totem, blast.At, radius, sequence,
                    damageMore: more, baseChaos: blast.Sacrificed, sharedCritical: critical);
                if (i == 0) Release();
                else session.ScheduleContact(start + ProjectileRuntime.Time(DarkBargainChainSeconds * i), Current, Release);
            }
        });
    }

    // Triggered Dark Bargain: the trigger source paid the use; the player is the caster and pays its own life when no
    // skeleton is in reach, exactly as a self-cast does at contact.
    static async Task DarkBargainTriggeredCast(Player player, ProjectileSession session, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) aim,
        Func<bool> current, SacrificeUse sacrifice, SkillCriticalRoll? critical, (int X, int Y)? origin = null,
        bool extraUnnerveOnHit = false)
    {
        var lifetime = CombatLifetime;
        var source = SupportedSkill(player, skillId);
        var stats = source.Stats;
        bool Current() => session.Active && ReferenceEquals(lifetime, CombatLifetime) && current() && sacrifice.Current
            && !player.Closed && !player.LeavingArea && !player.Paused && player.PlayerLife > 0
            && SameTriggerSource(source, SupportedSkill(player, skillId))
            && GemSkillInstanceDisabled(player, gem.Effect, skillId, triggered: true) is null;
        if (!Current()) return;
        var beidat = CastingBeidatSpell(player, skillId);
        double beidatMore = beidat?.More ?? 1;
        List<((int X, int Y) At, int Sacrificed, uint Skeleton)> blasts;
        bool self;
        using (ProjectileMutation(player))
        {
            if (!Current()) return;
            double now = ProjectileWorldTime(player);
            var casterAt = origin ?? player.Walk.Position(now);
            (blasts, self, uint remaining) = DarkBargainPrepare(player, stats, aim, casterAt, now,
                player.PlayerLife, player.PlayerMaxLife, beidat?.Chains ?? 0);
            if (self) player.PlayerLife = remaining;
        }
        double more = self ? DarkBargainSelfMore(stats) : 1;
        for (int i = 0; i < blasts.Count; i++)
        {
            if (i > 0) await AreaDelay(player, DarkBargainChainSeconds);
            if (!Current()) return;
            var blast = blasts[i];
            await AreaSkillHitForUse(null, player, skillId, gem, blast.At, blast.At, immediate: true,
                criticalRoll: critical, sacrifice: sacrifice, baseChaos: blast.Sacrificed, damageMore: more,
                hitAndAilmentMore: beidatMore, triggeredCurrent: Current, extraUnnerveOnHit: extraUnnerveOnHit);
        }
    }

    // The life a blast pays: the percent of the maximum, never the last point (a sacrifice, not damage: it cannot kill).
    public static int DarkBargainLifePaid(uint life, uint maxLife, int percent) =>
        (int)Math.Max(0, Math.Min((long)life - 1, (long)maxLife * Math.Max(0, percent) / 100));

    // The skeletons a cast explodes, in order: the one nearest the aim within the seek radius (else nearest the player),
    // then number_of_chains jumps, each to the nearest skeleton not yet used within the chain radius. Empty: none in reach.
    public static List<((int X, int Y) At, int Sacrificed, uint Skeleton)> DarkBargainChain(
        IReadOnlyList<(uint Id, (int X, int Y) At, uint Life, uint MaxLife)> skeletons, (int X, int Y) aim,
        (int X, int Y) player, int percent, int chains) =>
        DarkBargainChain(skeletons, aim, player, percent, chains, DarkBargainChainRadius);

    public static List<((int X, int Y) At, int Sacrificed, uint Skeleton)> DarkBargainChain(
        IReadOnlyList<(uint Id, (int X, int Y) At, uint Life, uint MaxLife)> skeletons, (int X, int Y) aim,
        (int X, int Y) player, int percent, int chains, int chainRange)
    {
        var used = new HashSet<uint>();
        (uint Id, (int X, int Y) At, uint Life, uint MaxLife)? Nearest((int X, int Y) point, int reach) =>
            skeletons.Where(s => !used.Contains(s.Id) && Dist(s.At, point) <= reach).OrderBy(s => Dist(s.At, point))
                .Select(s => ((uint, (int, int), uint, uint)?)s).FirstOrDefault();
        var next = Nearest(aim, DarkBargainSeekRadius) ?? Nearest(player, DarkBargainSeekRadius);
        var blasts = new List<((int X, int Y) At, int Sacrificed, uint Skeleton)>();
        for (int link = 0; link <= Math.Max(0, chains) && next is { } skeleton; link++)
        {
            used.Add(skeleton.Id);
            blasts.Add((skeleton.At, DarkBargainLifePaid(skeleton.Life, skeleton.MaxLife, percent), skeleton.Id));
            next = Nearest(skeleton.At, chainRange);
        }
        return blasts;
    }

}
