using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

static partial class Game
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadMonsterContagionsData()
    {
        MtxTypeIds = LoadMtxTypeIds();
    }

    /// <summary>BuffDefinitions row 504 <c>contagion</c> ("You are taking Chaos Damage Over Time").</summary>
    internal const ushort ContagionBuffRow = 504;

    sealed record AreaChaosDot(SpawnedMonster Monster, MonsterContagion Damage);

    static DegenLootSource? EarliestChaosDebuffLootAt(GameArea area, SpawnedMonster monster, double at)
    {
        var earliest = DegenLootSource.Earliest(monster.Bane?.EarliestLootAt(at), FromArea(SoulrendDots));
        earliest = DegenLootSource.Earliest(earliest, FromArea(DarktongueKissDots));
        return DegenLootSource.Earliest(earliest, FromArea(PestilentDots));

        DegenLootSource? FromArea(RuleTable<GameArea, Dictionary<uint, AreaChaosDot>> index) =>
            index.TryGetValue(area, out var dots) && dots.TryGetValue(monster.ObjectId, out var entry)
            && ReferenceEquals(entry.Monster, monster) ? entry.Damage.EarliestLootAt(at) : null;
    }

    // More multipliers for an area spell's chaos damage over time.
    static readonly uint[] ChaosAreaDotSupportMore =
    [
        Stat.SupportAreaConcentrateAreaDamagePlusPctFinal, Stat.SupportControlledDestructionSpellDamagePlusPctFinal,
        Stat.SupportVoidManipulationChaosDamagePlusPctFinal, Stat.SupportRapidDecayDamageOverTimePlusPctFinal,
        Stat.SupportEfficacySpellDamagePlusPctFinal, Stat.SupportEfficacyDamageOverTimePlusPctFinal,
        Stat.CrueltyDamageOverTimePlusPctFinal, Stat.SupportTrapDamagePlusPctFinal,
        Stat.SupportTrapAndMineDamagePlusPctFinal, Stat.SupportRemoteMine2DamagePlusPctFinal,
        Stat.SupportDivineCryDamagePlusPctFinal,
        Stat.SupportStormBarrierDamagePlusPctFinal,
    ];

    static double ChaosAreaSpellDotMore(Player player, Func<uint, int> caster, Func<uint, int> own, double now, bool areaDamage = true)
    {
        double more = Math.Max(0, 1 + own(Stat.SupportCastWhileChannellingTriggeredSkillDamagePlusPctFinal) / 100d);
        foreach (uint key in ChaosAreaDotSupportMore)
            if (areaDamage || key != Stat.SupportAreaConcentrateAreaDamagePlusPctFinal)
                more *= Math.Max(0, 1 + own(key) / 100d);
        if (own(Stat.SpellDamageModifiersApplyToSkillDot) != 0)
            more *= PlayerHitDamage.SpellDamageMore(caster, DamageTypeHistory.Chaos);
        return more * LifetapDamageOverTimeMore(player, now, own);
    }

    static bool IsContagionEffect(string? effect) => effect is "Contagion" or "ContagionAltX" or "ContagionAltY";

    /// <summary>Contagion (GrantedEffects <c>Contagion</c>) or Contagion of Subsiding (<c>ContagionAltX</c>): what one cast
    /// puts on each monster in its area; null for any other skill. Its damage is base_chaos_damage_to_deal_per_minute (the
    /// gem level's resolved value) with the increases a spell's chaos damage over time takes (its implicit
    /// spell_damage_modifiers_apply_to_skill_dot and is_area_damage admit spell and area damage), the supports' more
    /// multipliers and the damage over time multipliers. Transference spreads on hit.</summary>
    static double ContagionDps(Player player, ushort skillId, IReadOnlyDictionary<uint, int> playerStats,
        IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> merged,
        bool trap, bool mine, bool totem, double seconds, double now)
    {
        int Get(uint k) => merged.GetValueOrDefault(k);
        int Own(uint k) => own.GetValueOrDefault(k);
        int Player(uint k) => playerStats.GetValueOrDefault(k);

        double perSecond = Get(Stat.BaseChaosDamageToDealPerMinute) / 60.0;
        if (DamageStats.ProhibitedOverTime(DamageType.Chaos, Get)) perSecond = 0;
        double increased = DamageStats.GlobalDamageIncrease(Get) + DamageStats.SpellIncrease(Get) + Get(Stat.AreaDamagePlusPct) + Get(Stat.ChaosDamagePlusPct)
            + Get(Stat.DamageOverTimePlusPct) + Get(Stat.ChaosDamageOverTimePlusPct)
            + Get(Stat.DamageOverTimePlusPctWithSpells);
        if (trap || mine)
            increased += (double)Get(mine ? Stat.MineDamagePlusPct : Stat.TrapDamagePlusPct)
                + Get(Stat.TrapOrMineDamagePlusPct);
        double more = ChaosAreaSpellDotMore(player, Player, Own, now);
        if (totem)
        {
            increased += Get(Stat.TotemDamagePlusPct);
            more *= Math.Max(0, 1 + Own(Stat.SupportTotemDamagePlusPctFinal) / 100d)
                * Math.Max(0, 1 + Own(Stat.SupportAdditionalTotemDamagePlusPctFinal) / 100d);
        }
        double multiplier = 1 + ((double)Get(Stat.DotMultiplierPlus) + Get(Stat.ChaosDotMultiplierPlus)
                + Get(Stat.DamageOverTimeMultiplierPlusWithSpells)) / 100.0;
        double dps = perSecond * Math.Max(0, 1 + increased / 100.0) * more * Math.Max(0, multiplier)
            * GhorrDotMore(player, skillId) * Game.SupportedDotMore(DamageType.Chaos, Get, lifetap: false);
        return new SkillDamageContext(SkillHitKind.Spell, playerStats)
            .OverTime(new(DamageType.Chaos, dps, seconds)).DamagePerSecond;
    }

    internal static MonsterContagion.Cast? ContagionCast(
        Player player, ushort skillId, int effect, SupportedGem? supported = null,
        bool fromPlacement = false, bool totem = false)
    {
        string? id = SkillsFor(player).EffectId(effect);
        if (!IsContagionEffect(id)) return null;
        var gem = supported ?? SupportedSkill(player, skillId);
        var own = gem.Stats;
        var owner = CharacterPlayerStats(player);
        var playerStats = totem ? TotemCasterStats(owner) : fromPlacement ? PlacedCasterStats(owner) : owner;
        var merged = MergeSkillStats(playerStats, own);
        int Get(uint k) => merged.GetValueOrDefault(k);
        int Own(uint k) => own.GetValueOrDefault(k);
        int Player(uint k) => playerStats.GetValueOrDefault(k);
        var placed = PlacedKind(gem);
        double seconds = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Player, Own);
        double dps = ContagionDps(player, skillId, playerStats, own, merged, placed.Trap, placed.Mine, totem,
            seconds, ProjectileWorldTime(player));
        int radius = totem ? SkillRadius(player, SkillArea.BaseRadius(id, Get), own, spell: true, effect, playerStats)
            : SkillRadius(player, own, spell: true, effect);
        return new(dps, seconds, radius, id == "ContagionAltX" ? 0.75 : 1, skillId, Caster: player)
        {
            Loot = KillLootSupport.Read(own),
            ChillStats = Get(Stat.EnemiesChilledByBaneAndContagion) != 0 ? merged : null,
            Proxy = fromPlacement || totem,
            SpreadOnHitChance = id == "ContagionAltY" ? Own(Stat.ContagionSpreadOnHitAffectedEnemyPct) : 0,
        };
    }

    /// <summary>A Contagion cast: once the area cast clip reaches its contact (as AreaSkillHit times a spell), every live
    /// hostile monster within the radius of the centre is affected. It has no hit, so it deals nothing until it ticks.</summary>
    internal static async Task CastContagion(Player player, int effect, ushort skillId, (int X, int Y) from, (int X, int Y) to,
        MonsterContagion.Cast cast, int repeat, double radiusMore, int action, bool instant, Func<bool> current)
    {
        int? castMs = CastMs(player, effect, skillId);
        if (castMs is null) return;
        double delay = castMs.Value / 1000.0
            * (repeat + Animations.SpellAreaRelease(VisualClassFor(player).AnimatedObject));
        int radius = (int)Math.Round(cast.Radius * radiusMore);
        var centre = SpellCentre(player, effect, from, to);
        await AreaDelay(player, Math.Max(0.05, delay));
        await WhilePaused(player);
        if ((!instant && player.ActionCount != action) || player.Closed || !current()) return;
        using (ProjectileMutation(player))
            if (current()) ApplyContagionLocked(player, centre, cast with { Radius = radius });
    }

    // Diagnostic lines are queued for the area's next frame when it has a driver, so Console I/O never runs
    // while the area mutation lock is held; fixtures without frames write directly.
    static void LogContagion(GameArea area, string line)
    {
        if (area.Driven) area.Defer(_ => Console.WriteLine(line));
        else Console.WriteLine(line);
    }

    static void ApplyContagionLocked(Player player, (int X, int Y) centre, MonsterContagion.Cast cast)
    {
        if (!(cast.DamagePerSecond > 0)) return;
        int affected = 0;
        int radius = cast.Radius;
        double now = ProjectileWorldTime(player);
        foreach (var (_, m) in player.Area.Monsters)
            if (m.Hostile && !m.Dead && !m.Invulnerable && m.Life > 0 && m.OwnerId is null && Dist(m.Walk.Position(now), centre) <= radius)
            {
                ApplyRecipientChaosDebuff(m, m.Contagion, now, cast);
                Activities.GetOrCreateValue(player.Area).ObserveDots(m.ObjectId, m);
                affected++;
            }
        LogContagion(player.Area, $"[gateway] contagion: {affected} monster(s) within {radius} of ({centre.X}, {centre.Y}), " +
            $"{cast.DamagePerSecond:0.#}/s for {cast.Seconds:0.##} s");
    }

    static void ApplyRecipientChaosDebuff(SpawnedMonster monster, MonsterContagion effect, double now, MonsterContagion.Cast cast)
    {
        var recipient = monster.Effects;
        double rate = RecipientEffectTime.Rate(2, stat => recipient[stat]);
        effect.SetExpiryRate(now, rate);
        effect.Apply(now, cast);
        if (cast.ChillStats is not { } stats || cast.Caster is not { } caster || cast.Seconds <= 0 || cast.DamagePerSecond <= 0)
            return;
        double oldAilmentRate = monster.Ailments.ExpiryRate;
        monster.Ailments.SetExpiryRate(now, rate);
        RetimeAilmentMarksLocked(monster, now, monster.Ignites.ExpiryRate, oldAilmentRate);
        var chill = monster.Ailments.ChillFromDebuff(cast.Seconds, now, stats.GetValueOrDefault, key => recipient[key]);
        if (chill is not null) InflictedLocked(caster, monster, chill, countAsInflicted: !cast.Proxy);
    }

    /// <summary>The art played where a Contagion spreads from: MiscAnimated <c>ContagionCast</c>, the cast's own circle,
    /// drawn for a radius of 180 world units, so it is scaled to the spread radius as Righteous Fire's ring is.</summary>
    internal const string ContagionSpreadAo = "Metadata/Effects/Spells/contagion/contagion_main.ao";
    const double ContagionSpreadArtSeconds = 1.5;

    // The Contagion skins' cast circles (MiscAnimated ContagionCast<Skin>), by the word in the skin's MtxTypes Id. No art
    // variation table links these skins to their art (SkillArtVariations has no contagion row), so the name picks it.
    // Skins with no MiscAnimated/game-file art (Delirium 4868, Chaosborn 5606, Breachflame 5638) safely fall back.
    static readonly (string Skin, string Ao)[] ContagionSkinArt =
    [
        ("Arcane", "Metadata/Effects/Microtransactions/Spells/arcane_contagion/arcane_contagion_main.ao"),
        ("Celestial", "Metadata/Effects/Microtransactions/Spells/contagion_celestial/aoe_main.ao"),
        ("Sunprism", "Metadata/Effects/Microtransactions/Spells/SunprismContagion/sunprism_contagion_main.ao"),
        ("Scientist", "Metadata/Effects/Microtransactions/Spells/ScientistContagion/contagion_main.ao"),
        ("Project", "Metadata/Effects/Microtransactions/Spells/contagion/project/contagion_main.ao"),
    ];

    // MtxTypes Ids in row order (an owned record's Id is its row + 1).
    static string[] MtxTypeIds = default!;

    static string[] LoadMtxTypeIds() =>
        GameServer.Core.ClientTables.TableOrNull("MtxTypes") is { } rows
            ? [.. rows.Select(r => r.TextOrNull("Id") ?? "")]
            : [];

    /// <summary>The spread art of the Contagion skin worn on the gem (its Cosmetics tab slot), or null for none or a skin
    /// without art of its own.</summary>
    internal static string? ContagionSkinAo(Player player, uint gem)
    {
        try
        {
            foreach (var (key, worn) in CharacterSaves.SkillCosmetics(CharacterName(player)))
            {
                if (CharacterSaves.SkillCosmeticGem(key) != gem || Mtx.Resolve(worn) is not { } record
                    || SavedSkillEffect(player, gem, key, record.MtxTypeHash) is null) continue;
                var ids = MtxTypeIds;
                string type = record.Id >= 1 && record.Id <= ids.Length ? ids[record.Id - 1] : "";
                if (!type.Contains("Contagion", StringComparison.Ordinal)) continue;
                foreach (var (skin, ao) in ContagionSkinArt)
                    if (type.Contains(skin, StringComparison.Ordinal))
                    {
                        LogContagion(player.Area, $"[gateway] contagion skin {type}: spread art {ao}");
                        return ao;
                    }
                LogContagion(player.Area, $"[gateway] contagion skin {type} has no spread art; default");
            }
        }
        catch (Exception e) { LogContagion(player.Area, $"[gateway] contagion skin lookup failed: {e.Message}"); }
        return null;
    }

    /// <summary>A monster died: if it was affected by Contagion with time left, that Contagion goes on every other live hostile
    /// monster within the cast's radius of where it fell, for the time it had left (Subsiding's at three quarters of the
    /// damage), and with it the monster's Essence Drain debuff, at its full damage for the time it had left ("The debuff is
    /// spread by Contagion"). Returns where it spread from, the radius and the art; null when the monster was not affected.</summary>
    internal static ((int X, int Y) At, int Radius, string Ao)? SpreadContagion(Player player, uint id, SpawnedMonster m)
    {
        using (ProjectileMutation(player))
            return SpreadContagionLocked(player, id, m, ProjectileWorldTime(player));
    }

    /// <summary>The same death spread for a kill already committed inside the area's frame lock (skill/minion hits and
    /// projectile kills): consumes the remaining Contagion once and applies it to nearby monsters at <paramref name="now"/>.
    /// </summary>
    internal static ((int X, int Y) At, int Radius, string Ao)? SpreadContagionLocked(
        Player player, uint id, SpawnedMonster m, double now)
    {
        var drain = m.EssenceDrain.TakeSpread(now);
        // PoE1: the spread carries the time the dead monster's Contagion had left; nothing spreads with none left.
        if (m.Contagion.TakeSpread(now) is not { } cast) return null;
        var at = m.Walk.Position(now);
        int spread = ApplyContagionSpreadLocked(player, m, at, cast, drain, now);
        LogContagion(player.Area, $"[gateway] contagion spread from 0x{id:x} to {spread} monster(s)" + (drain is null ? ""
            : $", with essence drain {drain.DamagePerSecond:0.#}/s for {drain.Seconds:0.##} s"));
        return (at, cast.Radius, cast.SpreadAo ?? ContagionSpreadAo);
    }

    static void ContagionSpreadOnHitLocked(Player player, SpawnedMonster source, double now)
    {
        if (source.Contagion.ForHitSpread(now) is not { } cast || !RandomRolls.Chance(cast.SpreadOnHitChance, 100, AreaRng(player))) return;
        var at = source.Walk.Position(now);
        if (ApplyContagionSpreadLocked(player, source, at, cast, source.EssenceDrain.ForHitSpread(now), now) > 0
            && player.Connection.PlayerSent)
            player.KillShares.Enqueue(_ => ShowContagionSpread(player, at, cast.Radius, cast.SpreadAo ?? ContagionSpreadAo));
    }

    /// <summary>Spreads an active Contagion (and any attached Essence Drain) when a monster hits a non-lethal life floor,
    /// without killing it. Call inside the area's frame lock.</summary>
    public static void SpreadContagionAtFloorLocked(Player player, SpawnedMonster m)
    {
        if (m.Contagion.Idle) return;
        double now = ProjectileWorldTime(player);
        var drain = m.EssenceDrain.TakeSpread(now);
        var cast = m.Contagion.TakeSpread(now);
        if (cast is null) return;
        var at = m.Walk.Position(now);
        ApplyContagionSpreadLocked(player, m, at, cast, drain, now);
        var viewer = DotOwner(player, cast.Caster) ?? player;
        if (viewer.Connection.PlayerSent)
            viewer.KillShares.Enqueue(_ => ShowContagionSpread(viewer, at, cast.Radius, cast.SpreadAo ?? ContagionSpreadAo));
    }

    static int ApplyContagionSpreadLocked(Player player, SpawnedMonster source, (int X, int Y) at,
        MonsterContagion.Cast cast, MonsterEssenceDrain.Cast? drain, double now)
    {
        int spread = 0;
        var next = cast with { DamagePerSecond = cast.DamagePerSecond * cast.SpreadMore };
        foreach (var (otherId, other) in player.Area.MonstersNear(at, cast.Radius, now))
            if (!ReferenceEquals(other, source) && other is { Hostile: true, Dead: false, Invulnerable: false, Life: > 0, OwnerId: null }
                && Dist(other.Walk.Position(now), at) <= cast.Radius)
            {
                ApplyRecipientChaosDebuff(other, other.Contagion, now, next);
                if (drain is not null)
                {
                    other.EssenceDrain.SetExpiryRate(now, other.RecipientDebuffRate);
                    other.EssenceDrain.ApplySpread(now, drain);
                }
                Activities.GetOrCreateValue(player.Area).ObserveDots(otherId, other);
                SpreadBlightLocked(player.Area, source, otherId, other, now);
                spread++;
            }
        return spread;
    }

    /// <summary>The player who owns a damage over time's kill: its caster while present in the runner's instance (connected,
    /// not leaving); null when gone. Never the runner merely for running the world.</summary>
    internal static Player? DotOwner(Player runner, Player? caster) =>
        caster is null || caster.Closed || caster.LeavingArea ? null
            : ReferenceEquals(caster, runner) || (caster.Instance is not null && ReferenceEquals(caster.Instance, runner.Instance))
                ? caster : null;

    /// <summary>Plays the Contagion circle (<paramref name="ao"/>: the caster's skin's, else the default) at a spread, sized
    /// to its radius, for <see cref="ContagionSpreadArtSeconds"/>.</summary>
    internal static async Task ShowContagionSpread(Player player,
        (int X, int Y) at, int radius, string ao, string effectName = "contagion")
    {
        float scale = (float)(radius * (250.0 / 23) / (Art.ArtRadius(ao) ?? 180));
        // Every player in the instance sees it, each under an object id of its own client and through its own world output:
        // the killer here, the others on their own frame (KillShares, as shared kills are).
        async Task Show(Player viewer)
        {
            uint effect;
            effect = viewer.TakeObjectId();
            await SendWorldCreate(viewer, effect, InstanceEntities.CreateObject(effect,
                InstanceEntities.ObjectTypeHash(EffectObject.TypePath), new EffectObject(at.X, at.Y, ao) { Scale = scale }.Blob()),
                $"0x02b9 create effect 0x{effect:x} {effectName} spread at ({at.X}, {at.Y}), radius {radius}, art {ao}");
            await SendWorldRecord(viewer, effect, InstanceProtocol.EnterWakeZone(effect), null);
            SendAfter(viewer, ContagionSpreadArtSeconds, async () =>
            {
                if (viewer.Closed || viewer.LeavingArea) return;
                await SendWorldRemoval(viewer, effect, null);
            });
        }
        await Show(player);
        foreach (var peer in player.Instance?.Presence.PlayersExcept(player.Id) ?? [])
            if (peer is { } other && !other.Closed && !other.LeavingArea && other.Connection.PlayerSent)
                other.KillShares.Enqueue(_ => Show(other));
    }

    static double ChaosDamageToKill(SpawnedMonster m) => DotDamageToKill(m, chaos: true);

    // Contacts and retiming can accrue damage before the area pays it. Life and ES can
    // change in between. Keep the last earning interval inline and save earlier ones only
    // when another interval earns a whole point, even if the same caster owns both.
    struct PendingDotDamage
    {
        readonly record struct Interval(double From, double Until, double Rate, double Before, int Through, Player? Caster);
        double balance;
        Interval last;
        List<Interval>? earlier;

        readonly int Whole => (int)Math.Clamp(RecoveryPool.SnapWholePoint(balance), 0, int.MaxValue);

        public void Accrue(SpawnedMonster monster, double from, double until, DamageType type, double dps, Player? caster)
        {
            if (MonsterDotTakenBoundaries(monster, from, until) is { } cuts)
                foreach (double cut in cuts)
                {
                    Add(from, cut, dps * MonsterDotTaken(monster, type, Math.BitDecrement(cut)), caster);
                    from = cut;
                }
            Add(from, until, dps * MonsterDotTaken(monster, type, Math.BitDecrement(until)), caster);
        }

        public void Add(double from, double until, double rate, Player? caster)
        {
            if (!(rate > 0)) return;
            double before = balance;
            balance += (until - from) * rate;
            int whole = Whole;
            if (whole <= last.Through) return;
            if (last.Through > 0) (earlier ??= []).Add(last);
            last = new(from, until, rate, before, whole, caster);
        }

        public int Take(SpawnedMonster monster, DamageType type, out Player? caster, out double at)
        {
            int whole = last.Through;
            var part = last;
            at = part.Until;
            uint lethal = whole >= monster.Life ? DotDamageToKill(monster, type == DamageType.Chaos) : uint.MaxValue;
            if (whole > 0 && lethal <= whole)
            {
                if (earlier is not null)
                    foreach (var candidate in earlier)
                        if (candidate.Through >= lethal)
                        {
                            part = candidate;
                            break;
                        }
                at = Math.Clamp(part.From + (lethal - part.Before) / part.Rate, part.From, part.Until);
            }
            caster = part.Caster;
            earlier?.Clear();
            last = default;
            balance = whole == int.MaxValue ? 0 : balance - whole;
            return whole;
        }
    }

    internal static async Task TickContagions(Player player)
    {
        if (!MonsterContagion.AnyApplied && !HasPestilentDamage(player.Area) && !HasSoulrendDamage(player.Area)
            && !HasDarktongueKissDamage(player.Area) && !HasFleshrendDamage(player.Area) && !HasBlightDamage(player.Area)
            && !HasScorchingRayDamage(player.Area) && !HasBloodSpellDamage(player.Area)) return;
        var hits = new List<(uint Id, SpawnedMonster M, uint Life, int Damage, Player? Owner, string Effect)>();
        using (ProjectileMutation(player))
        {
            if (player.Closed || player.LeavingArea) return;
            double now = ProjectileWorldTime(player);
            if (MonsterContagion.AnyApplied)
                foreach (var (id, m) in player.Area.Monsters)
                {
                    Tick(id, m, m.Contagion, "Contagion", ContagionBuffRow);
                    // An idle debuff still knows the loot support of applications
                    // that ended in this pass. Later effects, including Essence Drain,
                    // can kill inside that interval. Retire it on the next pass.
                    if (m.Bane is { } bane)
                    {
                        if (bane.Idle || m.Dead || m.Life == 0) m.Bane = null;
                        else Tick(id, m, bane, "Bane");
                    }
                }
            if (PestilentDots.TryGetValue(player.Area, out var pestilent))
                TickIndexed(pestilent, "Pestilent Strike", PestilentStrikeDamageRow);
            if (SoulrendDots.TryGetValue(player.Area, out var soulrend))
                TickIndexed(soulrend, "Soulrend", SoulrendBuffRow);
            if (DarktongueKissDots.TryGetValue(player.Area, out var darktongue))
                TickIndexed(darktongue, "Darktongue's Kiss", DarktongueKissBuffRow);
            if (FleshrendMonsters.TryGetValue(player.Area, out var fleshrend))
                foreach (var (id, m) in fleshrend)
                {
                    if (!FleshrendDebuffs.TryGetValue(m, out var state) || state.Retired || player.Area.Monsters.GetValueOrDefault(id) != m)
                    {
                        FleshrendDebuffs.Remove(m);
                        fleshrend.Remove(id);
                        continue;
                    }
                    if (!m.Dead && m.Life > 0)
                    {
                        state.Accrue(m, now);
                        CommitPending(id, m, ref state.Damage, "Fleshrend", DamageType.Physical);
                    }
                    if (m.Dead || m.Life == 0) state.Stacks.Clear();
                    PresentFleshrend(player.Area, id, state);
                    if (state.Stacks.Count == 0)
                    {
                        // Keep only the damage-taken history through this pass.
                        state.Damage = default;
                        state.Retired = true;
                    }
                }

            if (BloodSpellMonsters.TryGetValue(player.Area, out var bloodMonsters))
                foreach (var (id, m) in bloodMonsters)
                {
                    if (!BloodSpellDebuffs.TryGetValue(m, out var effects) || player.Area.Monsters.GetValueOrDefault(id) != m)
                    {
                        BloodSpellDebuffs.Remove(m);
                        bloodMonsters.Remove(id);
                        continue;
                    }
                    TickBloodSpell(id, m, effects.Tendrils, "Exsanguinate");
                    TickBloodSpell(id, m, effects.Reap, "Reap");
                    if (!effects.Idle) continue;
                    BloodSpellDebuffs.Remove(m);
                    bloodMonsters.Remove(id);
                }

            if (BlightMonsters.TryGetValue(player.Area, out var blightArea))
            {
                var blighted = blightArea.Monsters;
                var pending = blightArea.Tick;
                // An encounter's life floor can spread Contagion while Commit runs.
                pending.Clear();
                pending.AddRange(blighted);
                foreach (var (id, m) in pending)
                {
                    if (!BlightDebuffs.TryGetValue(m, out var state) || player.Area.Monsters.GetValueOrDefault(id) != m)
                    {
                        blighted.Remove(id);
                        BlightDebuffs.Remove(m);
                        continue;
                    }
                    if (!m.Dead && m.Life > 0)
                    {
                        state.Accrue(m, now);
                        CommitPending(id, m, ref state.Damage, "Blight", DamageType.Chaos);
                    }
                    bool living = !m.Dead && m.Life > 0;
                    PresentBlight(player.Area, id, state, living);
                    // Recovery steps less often than damage. Keep the last fraction of Atrophy's Hinder available.
                    double recoveryCursor = state.Regeneration == 0 ? now : now - MonsterRegeneration.IntervalSeconds;
                    if (living && (state.Layers.Count != 0 || state.HinderUntil > recoveryCursor || state.VaalHinderUntil > now)) continue;
                    blighted.Remove(id);
                    // A killing application must remain available for Contagion's death callback.
                    if (living || m.Contagion.Idle && !m.Contagion.HasPendingSpread) BlightDebuffs.Remove(m);
                }
                pending.Clear();
            }

            if (ScorchingRayAreas.TryGetValue(player.Area, out var rays) && rays.Targets.Count > 0)
            {
                var pending = rays.Pending;
                pending.Clear();
                pending.AddRange(rays.Targets);
                foreach (var (id, m) in pending)
                {
                    if (!ScorchingRayBurns.TryGetValue(m, out var burn) || player.Area.Monsters.GetValueOrDefault(id) != m)
                    {
                        rays.Targets.Remove(id);
                        ScorchingRayBurns.Remove(m);
                        continue;
                    }
                    if (!m.Dead && m.Life > 0)
                    {
                        burn.Accrue(m, now);
                        CommitPending(id, m, ref burn.Damage, "Scorching Ray", DamageType.Fire);
                    }
                    bool living = !m.Dead && m.Life > 0;
                    PresentScorchingRay(player.Area, id, burn, now, living);
                    if (living && burn.ShownStages != 0) continue;
                    rays.Targets.Remove(id);
                    ScorchingRayBurns.Remove(m);
                }
                pending.Clear();
            }

            void CommitPending(uint id, SpawnedMonster m, ref PendingDotDamage pending, string by, DamageType type)
            {
                int damage = pending.Take(m, type, out var caster, out double at);
                Commit(id, m, damage, caster, by, type, at);
            }

            void TickBloodSpell(uint id, SpawnedMonster m, BloodSpellDamage dot, string by)
            {
                if (!m.Dead && m.Life > 0)
                {
                    dot.Accrue(m, now);
                    CommitPending(id, m, ref dot.Damage, by, DamageType.Physical);
                    dot.FinishPayment(now);
                }
                if (m.Dead || m.Life == 0) dot.Active.Clear();
                dot.Present(player.Area, id, now);
            }

            void TickIndexed(Dictionary<uint, AreaChaosDot> dots, string by, ushort row)
            {
                foreach (var (id, entry) in dots)
                {
                    // As with Bane, let this pass finish sampling the ended applications.
                    if (!entry.Damage.Idle && player.Area.Monsters.GetValueOrDefault(id) == entry.Monster)
                    {
                        Tick(id, entry.Monster, entry.Damage, by, row);
                        if (!entry.Monster.Dead && entry.Monster.Life > 0) continue;
                    }
                    dots.Remove(id);
                }
            }

            void Tick(uint id, SpawnedMonster m, MonsterContagion dot, string by, ushort row = 0)
            {
                if (dot.Idle) return;
                var previous = row is PestilentStrikeDamageRow or SoulrendBuffRow or DarktongueKissBuffRow ? dot.Active : null;
                if (m.Dead || m.Life == 0) dot.Clear();
                else
                {
                    var cuts = MonsterDotTakenBoundaries(m, dot.AccruedThrough, now);
                    int damage = dot.Advance(now, cuts is null ? MonsterDotTaken(m, DamageType.Chaos, Math.BitDecrement(now)) : 0,
                        cuts is null ? null : (_, end) => MonsterDotTaken(m, DamageType.Chaos, Math.BitDecrement(end)),
                        cuts, ChaosDamageToKill(m), out var winner, out double damageAt);
                    if (damage > 0)
                    {
                        Commit(id, m, damage, winner?.Caster, by, DamageType.Chaos, damageAt,
                            dot.EarliestLootAt(Math.BitDecrement(damageAt)));
                        if (m.Life == 0 && !ReferenceEquals(dot, m.Contagion)) dot.Clear(damageAt);
                    }
                }
                if (row == PestilentStrikeDamageRow)
                {
                    if (m.Dead || m.Life == 0 || !ReferenceEquals(previous, dot.Active))
                        PresentPestilentDamage(player, id, m, dot, now);
                    return;
                }
                if (row == SoulrendBuffRow)
                {
                    if (m.Dead || m.Life == 0 || !ReferenceEquals(previous, dot.Active))
                        PresentSoulrendDamage(player, id, dot, now);
                    return;
                }
                if (row == DarktongueKissBuffRow)
                {
                    if (m.Dead || m.Life == 0 || !ReferenceEquals(previous, dot.Active))
                        PresentDarktongueKissDamage(player, id, dot, now);
                    return;
                }
                if (row != ContagionBuffRow) return;
                if (m.Dead || m.Life == 0 || dot.Active is null)
                {
                    EndDot(player, id, ref dot.Buff, dot.BuffSource);
                }
                else if (dot.Buff is null)
                {
                    // One buff for the debuff's life: shown once with its remaining time, replaced only when it ends.
                    ShowDot(player, id, ref dot.Buff, ref dot.BuffSource, new(ContagionBuffRow, dot.Active.Caster?.Id ?? player.Id,
                        dot.Active.SkillId, U68: Buff.Seconds(dot.Until - now)));
                }
            }

            void Commit(uint id, SpawnedMonster m, int damage, Player? caster, string effect, DamageType type,
                double damageEnd, DegenLootSource? loot = null)
            {
                if (damage <= 0 || m.NonTargetable) return;
                var owner = DotOwner(player, caster);
                uint lifeBefore = m.Life;
                uint shieldBefore = CaptureMonsterShieldForDotLocked(player.Area, m);
                int lifeDamage = ApplyMonsterDotEnergyShieldLocked(player.Area, m, damage, type == DamageType.Chaos, AreaTime(player));
                bool stageStarts = false;
                if (lifeDamage > 0)
                {
                    using var _ = new FloorDamageScope(
                        owner is null ? FloorDamageSource.Unowned : FloorDamageSource.Direct(owner));
                    (m.Life, stageStarts) = owner is null ? TakeAreaDamageLocked(player.Area, m, lifeDamage, now)
                        : TakeOwnerDamageLocked(owner, m, lifeDamage);
                }
                if (!m.EntranceGrace && !m.NonTargetable) m.Aggro = m.Life > 0;
                if (m.Life == 0)
                {
                    CommitDotDeathLocked(player.Area, id, m, damageEnd, loot);
                    m.LastHitBy = owner;
                    if (owner is not null) CollectVaalSoulAtDeathLocked(owner, m);
                    else CollectPartyVaalSoulsAtDeathLocked(player, m, caster);
                    TryProliferateIgniteOnDotKillLocked(player, owner, m, now, damageEnd);
                }
                ReportMonsterDotLocked(owner ?? player, id, m, type, damage, lifeBefore, shieldBefore, now);
                hits.Add((id, m, m.Life, damage, owner, effect));
                if (stageStarts) CommitBossStage(player, id, m, now);
            }
        }
        foreach (var (id, m, life, damage, owner, effect) in hits)
        {
            if (life == 0)
                SetStats(player, id, [(Stat.HideMiniLifeBar, 1)]);
            if (life == 0 && DotDeathKind(m, life) is var deathKind && deathKind != InstanceProtocol.DeathKindNormal)
                await SendWorldRecord(player, id, InstanceProtocol.LifeUpdate(id, life, u2c: deathKind,
                        orderKey: player.Connection.LockstepClient ? uint.MaxValue : 0u),
                    $"0x01b1 monster 0x{id:x} ({m.Label}) died of {effect}");
            else
                Note(life == 0 ? $"0x01b1 monster 0x{id:x} ({m.Label}) died of {effect}" : null);
            // The owner's kill (on its own frame when it is another player); with the owner gone, the death without any
            // player's on-kill effects.
            if (life == 0 && owner is not null) await DotKilled(player, id, m);
            else if (life == 0) await MonsterKilled(player, id, m, byMinion: true);
        }
    }
}
