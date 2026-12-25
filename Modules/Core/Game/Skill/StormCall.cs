using System.Net.Sockets;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

/// <summary>
/// Storm Call: each landing of the cast (the aim, Spell Cascade's areas, every Spell Echo repeat) sets a marker
/// instead of hitting. A marker strikes when its skill duration ends (base_skill_effect_duration with skill effect
/// duration), and the strike also calls lightning down on every other marker the player has out (StormCallMarkers).
/// Quality's storm_call_chance_to_strike_on_cast_% strikes a new marker once as it is set, which leaves it in place.
/// The markers and strikes are server art: the worn skin's storm_call_loop and storm_call_impact
/// (MiscAnimatedArtVariations by skill_art_variation), the impact scaled to the strike's radius.
/// </summary>
public static partial class Game
{
    public static bool IsStormCall(string? effectId) => effectId is "StormCall" or "StormCallAltX" or "StormCallRoyale";

    const double StormCallImpactArtSeconds = 1.5;
    const int MercenaryGreaterStormCallEffect = 3025;
    internal const int MercenaryBloodStormCallEffect = 3029;
    internal const int TrarthusBloodArt = 10; // GroundEffects row 136: Blood / stormcall_blood_ground.

    static readonly uint[] StormCallGroundMore =
    [
        Stat.SupportAreaConcentrateAreaDamagePlusPctFinal, Stat.SupportControlledDestructionSpellDamagePlusPctFinal,
        Stat.SupportEfficacySpellDamagePlusPctFinal, Stat.SupportEfficacyDamageOverTimePlusPctFinal,
        Stat.SupportBrutalityPhysicalDamagePlusPctFinal, Stat.SupportReducedDurationDamagePlusPctFinal,
        Stat.SupportRapidDecayDamageOverTimePlusPctFinal, Stat.CrueltyDamageOverTimePlusPctFinal,
        Stat.SupportTrapAndMineDamagePlusPctFinal, Stat.SupportTrapDamagePlusPctFinal,
        Stat.SupportRemoteMine2DamagePlusPctFinal,
    ];

    static int StormCallVariation(Player player, ushort skillId, int effect, uint gem, IReadOnlyDictionary<uint, int> stats) =>
        SentSkillStat(player, skillId, Stat.SkillArtVariation, effect)
        ?? SkillArtBase.Variation(SkillsFor(player), effect, WornSkillArt(player, gem), stats.GetValueOrDefault(Stat.SkillArtVariation));

    // The skin's marker and impact art (MiscAnimatedArtVariations), the base skin's where the skin has none.
    static (string? Loop, string? Impact) StormCallArt(int variation) =>
        (Art.Animated("storm_call_loop", variation) ?? Art.Animated("storm_call_loop", 0),
            Art.Animated("storm_call_impact", variation) ?? Art.Animated("storm_call_impact", 0));

    /// <summary>The impact art's scale for a strike of the radius (cells): the art drawn at the area's size.</summary>
    public static float AreaArtScale(double radius, string art) => (float)(radius * (250.0 / 23) / (Art.ArtRadius(art) ?? 250));

    /// <summary>Storm Call as any caster's skill plays it (a monster's: BossKits.Shaped): a marker that strikes after the
    /// skill's duration (base_skill_effect_duration with its own duration modifiers) and calls down the caster's other
    /// markers with it, in the skill_art_variation skin.</summary>
    public static MonsterDelayedStrike? StormCallStrikeOf(SkillCatalog catalog, int effect, byte level)
    {
        var stats = GolemData.Skill(catalog, effect, level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        int duration = Get(Stat.BaseSkillEffectDuration);
        if (duration <= 0 && catalog.EffectId(effect) == "WbFrostCall") duration = 1500;
        if (duration <= 0) return null;
        var (loop, impact) = StormCallArt(Get(Stat.SkillArtVariation));
        return new(SkillDurationModifiers.Seconds(duration, _ => 0, Get), loop, impact,
            StormCallImpactArtSeconds, StrikesTogether: Get(Stat.MonsterStormcallIndividuallyTrigger) == 0);
    }

    internal static MonsterDelayedStrike? ExileVaalStormCallStrikeOf(Func<uint, int> get)
    {
        int baseDuration = get(Stat.BaseSkillEffectDuration);
        int baseDelay = get(Stat.VaalStormCallBaseDelayMs);
        if (baseDuration <= 0 || baseDelay <= 0) return null;
        double seconds = SkillDurationModifiers.Seconds(baseDuration, _ => 0,
            stat => get(stat) + (stat == Stat.SkillEffectDurationPlusPct ? get(Stat.StormCallDurationPlusPct) : 0));
        var (loop, impact) = StormCallArt(get(Stat.SkillArtVariation));
        return new(seconds, loop, impact, StormCallImpactArtSeconds, StrikesTogether: false)
        {
            PulseSeconds = seconds * baseDelay / baseDuration,
            PulseRadius = SkillArea.Radius(20, get, spell: true),
            TargetRadius = SkillArea.Radius(46, get, spell: true),
        };
    }

    sealed record StormCallUse(SkillCriticalRoll? Critical, SacrificeUse Sacrifice, double DamageMore, IntensityCast? Intensity,
        double DotMore, double BeidatMore, string? Impact, MasterDistillerCast? Distiller = null, bool AllowDead = false,
        SpawnedMonster? BrandedTarget = null, bool ExtraUnnerveOnHit = false);
    internal sealed record PlacedStormCallUse(PlacedAreaHit Placement, Func<bool> Current, string? Loop, string? Impact);

    public static async Task PlaceStormCall(Player player,
        ushort skillId, (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) at,
        int repeat, int? actionToken, CooldownUseTicket? cooldownUse, SkillCriticalRoll? criticalRoll, SacrificeUse sacrifice,
        double sealDelay = 0, double damageMore = 1, IReadOnlyList<(int X, int Y)>? suspendExtraAreas = null)
    {
        int? castMs = CastMs(player, gem.Effect, skillId);
        if (castMs is null) return;
        int variation = StormCallVariation(player, skillId, gem.Effect, gem.Gem, SupportedSkill(player, skillId).Stats);
        bool TokenCurrent() => cooldownUse?.Current(player) ?? (actionToken is null || player.ActionCount == actionToken);
        double delay;
        delay = sealDelay + castMs.Value / 1000.0 * (repeat + Animations.SpellAreaRelease(SkillsFor(player).ClassFor(player.Character.ClassRow).AnimatedObject));
        await AreaDelay(player, Math.Max(0.05, delay));
        await WhilePaused(player);
        await PlaceStormCallMarker(player, skillId, gem, at, repeat, criticalRoll, sacrifice, damageMore, TokenCurrent,
            suspendExtraAreas: suspendExtraAreas, capturedArt: variation);
    }

    static async Task TriggerStormCall(Player player, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) aim,
        (int X, int Y)? origin, SkillCriticalRoll critical, SacrificeUse sacrifice, Func<bool> current,
        bool allowDead, SpawnedMonster? brandedTarget, bool extraUnnerveOnHit = false)
    {
        if (!current()) return;
        var from = origin ?? player.Walk.Position(AreaTime(player));
        var stats = SupportedSkill(player, skillId).Stats;
        var areas = SpellCascadeAreas(player, gem.Effect, stats, from, aim);
        int variation = StormCallVariation(player, skillId, gem.Effect, gem.Gem, stats);
        await PlaceStormCallMarker(player, skillId, gem, aim, 0, critical, sacrifice, 1, current, allowDead,
            brandedTarget: brandedTarget, extraUnnerveOnHit: extraUnnerveOnHit, capturedArt: variation);
        foreach (var area in areas)
            await PlaceStormCallMarker(player, skillId, gem, area, 0, critical, sacrifice, 1, current, allowDead,
                brandedTarget: brandedTarget, extraUnnerveOnHit: extraUnnerveOnHit, capturedArt: variation);
    }

    static async Task PlaceStormCallMarker(Player player, ushort skillId,
        (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, (int X, int Y) at, int repeat,
        SkillCriticalRoll? criticalRoll, SacrificeUse sacrifice, double damageMore, Func<bool> current,
        bool allowDead = false, IReadOnlyList<(int X, int Y)>? suspendExtraAreas = null,
        SpawnedMonster? brandedTarget = null, bool extraUnnerveOnHit = false, int? capturedArt = null)
    {
        if (player.Closed || player.LeavingArea || (!allowDead && player.PlayerLife == 0) || !current()) return;
        var spell = SupportedSkill(player, skillId);
        var own = spell.Stats;
        var playerStats = CharacterPlayerStats(player);
        int Own(uint k) => own.GetValueOrDefault(k);
        int Player(uint k) => playerStats.GetValueOrDefault(k);
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Player, Own);
        int radius = SkillRadius(player, own, spell: true, gem.Effect);
        int variation = capturedArt ?? StormCallVariation(player, skillId, gem.Effect, gem.Gem, own);
        var (loop, impact) = StormCallArt(variation);
        if (!current() || !sacrifice.Current) return;
        double now = AreaTime(player);
        var intensity = CastingIntensity(player, skillId);
        var distiller = CastingMasterDistiller(player, skillId);
        var addedChaos = sacrifice.AddedChaos();
        double dotMore = GhorrDotMore(player, skillId);
        if (sacrifice.Triggered)
            dotMore *= TriggerbotsDamageFactor(playerStats.GetValueOrDefault);
        var use = new StormCallUse(criticalRoll, sacrifice, damageMore, intensity, dotMore,
            CastingBeidatSpell(player, skillId)?.More ?? 1, impact, distiller, allowDead, brandedTarget, extraUnnerveOnHit);
        var marker = new StormCallMarkers.Marker(player.TakeObjectId(), skillId, at, now + duration, repeat,
            player.ProjectileEpoch, addedChaos, use);
        var markers = player.StormCall;
        lock (markers) markers.Place(marker);
        if (suspendExtraAreas is not null && !sacrifice.Triggered
            && playerStats.GetValueOrDefault(Stat.CreateSandMirageOnContactForDamagingNonChannelSpells) > 0)
        {
            using var mutation = ProjectileMutation(player, advance: false);
            if (current() && sacrifice.Current)
                ProjectilesFor(player).SuspendStormCall(gem, spell, player.Walk.Position(now), at, suspendExtraAreas,
                    addedChaos, duration, radius, loop, impact, use.DamageMore, use.DotMore, use.BeidatMore, variation);
        }
        intensity?.Complete();
        Console.WriteLine($"[gateway] {player.Connection.Remote} storm call marker 0x{marker.Object:x} at ({at.X}, {at.Y}), repeat {repeat}, "
            + $"strikes in {duration:0.00}s, radius {radius}; skin variation {variation}: art {loop ?? "none"}");
        if (loop is not null)
        {
            await Send(player, InstanceEntities.CreateObject(marker.Object,
                    InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                    new EffectObject(at.X, at.Y, loop) { Flags0 = EffectObject.FixedRotation }.Blob()),
                $"0x02bb create effect 0x{marker.Object:x} {loop} at ({at.X}, {at.Y})");
            await Send(player, InstanceProtocol.EnterWakeZone(marker.Object), null);
        }
        // Quality: a chance that lightning strikes the new marker as it is set; the marker stays for its own strike.
        int chance = Own(Stat.StormCallChanceToStrikeOnCastPct);
        if (chance > 0 && AreaRng(player).Next(100) < chance)
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} storm call strike on cast at marker 0x{marker.Object:x} ({chance}% chance)");
            await StormCallStrike(player, marker, removeMarker: false);
        }
        _ = StrikeStormCallsWhenDue(player, marker.StrikeAt, marker.Epoch);
    }

    static async Task StrikeStormCallsWhenDue(Player player,
        double at, int epoch)
    {
        try
        {
            while (true)
            {
                double wait = at - AreaTime(player);
                if (wait > 0) await AreaDelay(player, wait);
                await WhilePaused(player);
                if (player.Closed) return;
                if (AreaTime(player) >= at) break;
            }
            await StrikeDueStormCalls(player, AreaTime(player), epoch);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    internal static async Task StrikeDueStormCalls(Player player, double now, int epoch)
    {
        if (player.Closed || player.LeavingArea || player.ProjectileEpoch != epoch) return;
        var markers = player.StormCall;
        IReadOnlyList<StormCallMarkers.Marker> struck;
        lock (markers) struck = markers.TakeStrikes(now, epoch);
        if (struck.Count == 0) return;
        Console.WriteLine($"[gateway] {player.Connection.Remote} storm call strike: {struck.Count} marker(s) "
            + string.Join(", ", struck.Select(m => $"0x{m.Object:x}")));
        await Task.WhenAll(struck.Select(m => StormCallStrike(player, m, removeMarker: true)));
    }

    // One marker's lightning: the impact art there and the skill's area hit around it, with the cast's critical roll and
    // repeat (Spell Echo's final-repeat damage). A dead player or a gem no longer socketed strikes nothing.
    static async Task StormCallStrike(Player player,
        StormCallMarkers.Marker marker, bool removeMarker)
    {
        if (marker.Use is PlacedStormCallUse placed)
        {
            if (player.ProjectileRuntime is not { Active: true } session) return;
            var area = player.Area;
            void Strike(GameArea _)
            {
                using (ProjectileMutation(player, advance: false))
                    if (session.Active) session.CommitPlacedStormCallStrike(marker, placed, removeMarker);
            }

            if (area.Driven && !area.Owned) area.Defer(Strike);
            else Strike(area);
            return;
        }
        if (removeMarker) await Send(player, InstanceProtocol.RemoveObject(marker.Object), null);
        var gem = GemSkillEffects(player).FirstOrDefault(g => g.Id == marker.Skill);
        if (marker.Use is not StormCallUse use || !use.Sacrifice.Current || gem.Name is null
            || !IsStormCall(SkillsFor(player).EffectId(gem.Effect)) || (!use.AllowDead && player.PlayerLife == 0))
        {
            Console.WriteLine($"[gateway] {player.Connection.Remote} storm call marker 0x{marker.Object:x} strikes nothing (gem gone or player dead)");
            return;
        }
        using var intensity = use.Intensity is { } cast ? new IntensityScope(cast) : null;
        using var distiller = use.Distiller is { } distillerCast ? new MasterDistillerScope(distillerCast) : null;
        var source = SupportedSkill(player, marker.Skill);
        var stats = source.Stats;
        int RepeatAreaStat(uint stat) => ActorScale.Saturate((long)stats.GetValueOrDefault(stat)
            + (stat == Stat.FinalRepeatOfSpellsAreaOfEffectPlusPct ? PlayerStat(player, stat) : 0));
        int repeatArea = RepeatSpellAreaIncrease(RepeatAreaStat, marker.Repeat,
            marker.Repeat == SpellRepeats(player, marker.Skill, gem.Effect));
        int radius = SkillRadius(player, repeatArea == 0 ? stats : new Dictionary<uint, int>(stats)
            { [SkillArea.BaseIncreased] = ActorScale.Saturate((long)stats.GetValueOrDefault(SkillArea.BaseIncreased) + repeatArea) },
            spell: true, gem.Effect);
        if (use.Impact is { } impact)
        {
            uint effect;
            effect = player.TakeObjectId();
            float scale = AreaArtScale(radius, impact);
            await Send(player, InstanceEntities.CreateObject(effect, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                    new EffectObject(marker.At.X, marker.At.Y, impact) { Flags0 = EffectObject.FixedRotation, Scale = scale }.Blob()),
                $"0x02bb create effect 0x{effect:x} {impact} at ({marker.At.X}, {marker.At.Y}), scale {scale:0.###} for radius {radius}");
            await Send(player, InstanceProtocol.EnterWakeZone(effect), null);
            SendAfter(player, StormCallImpactArtSeconds, async () =>
            {
                if (player.Closed || player.LeavingArea || player.ProjectileEpoch != marker.Epoch) return;
                await Send(player, InstanceProtocol.RemoveObject(effect), null);
            });
        }

        bool Current() => !player.Closed && !player.LeavingArea && player.ProjectileEpoch == marker.Epoch && (use.AllowDead || player.PlayerLife > 0);
        await AreaSkillHitForUse(null, player, marker.Skill, gem, marker.At, marker.At, immediate: true,
            criticalRoll: use.Critical, repeat: marker.Repeat, sacrifice: use.Sacrifice, damageMore: use.DamageMore,
            triggeredCurrent: Current, hitAndAilmentMore: use.BeidatMore, brandedTarget: use.BrandedTarget,
            extraUnnerveOnHit: use.ExtraUnnerveOnHit);
        if (SkillsFor(player).EffectId(gem.Effect) == "StormCallAltX")
        {
            using (ProjectileMutation(player))
                if (Current() && use.Sacrifice.Current && SameTriggerSource(source, SupportedSkill(player, marker.Skill)))
                    ProjectilesFor(player).PlaceStormCallBlood(marker.At, radius, source.Stats,
                        CharacterPlayerStats(player), use.DamageMore * use.DotMore
                            * GreaterEchoHitMore(marker.Repeat, source.Stats.GetValueOrDefault));
        }
    }

    public sealed partial class ProjectileSession
    {
        sealed record TotemStormCallUse(SkillCriticalRoll Critical, ushort Sequence, string? Loop, string? Impact);

        readonly Dictionary<TotemState.Totem, StormCallMarkers> totemStormCalls = [];

        internal void PlaceTotemStormCall(TotemState.Totem totem,
            (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem,
            (int X, int Y) aim, ushort sequence, Func<bool> current)
        {
            var own = SupportedSkill(Player, gem.Id).Stats;
            var caster = TotemCasterStats(CharacterPlayerStats(Player));
            double duration = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
                caster.GetValueOrDefault, own.GetValueOrDefault);
            if (duration <= 0) return;
            long due = Runtime.Now + ProjectileRuntime.Time(duration);
            var (loop, impact) = StormCallArt(StormCallVariation(Player, totem.SkillId, gem.Effect, gem.Gem, own));
            var use = new TotemStormCallUse(CaptureSkillCriticalRoll(Player, gem.Id), sequence, loop, impact);
            if (!totemStormCalls.TryGetValue(totem, out var markers))
                totemStormCalls.Add(totem, markers = new());
            foreach (var at in new[] { aim }.Concat(SpellCascadeAreas(Player, gem.Effect, own, totem.At, aim)))
            {
                var marker = new StormCallMarkers.Marker(Player.TakeObjectId(), gem.Id, at,
                    due / (double)ProjectileRuntime.QuantaPerSecond, 0, epoch, 0, use);
                markers.Place(marker);
                if (loop is not null)
                {
                    Player.TrackProjectileObject(marker.Object);
                    Create(marker.Object, () => InstanceEntities.CreateObject(marker.Object,
                        InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                        new EffectObject(at.X, at.Y, loop) { Flags0 = EffectObject.FixedRotation }.Blob()), wake: true);
                }
                if (RandomRolls.Chance(own.GetValueOrDefault(Stat.StormCallChanceToStrikeOnCastPct), 100, AreaRng(Player)))
                    StrikeTotemStormCall(totem, marker, use);
            }

            Runtime.Schedule(due, () =>
            {
                if (!Active || totemStormCalls.GetValueOrDefault(totem) != markers) return;
                if (!current()) { RetireTotemStormCall(totem); return; }
                var struck = markers.TakeStrikes(ProjectileWorldTime(Player), epoch);
                if (markers.Count == 0) totemStormCalls.Remove(totem);
                foreach (var marker in struck)
                {
                    RemoveTotemStormCallMarker(marker);
                    if (marker.Use is TotemStormCallUse cast) StrikeTotemStormCall(totem, marker, cast);
                }
            });
        }

        internal void RetireTotemStormCall(TotemState.Totem totem)
        {
            if (!totemStormCalls.Remove(totem, out var markers)) return;
            foreach (var marker in markers.TakeStrikes(double.PositiveInfinity, epoch))
                RemoveTotemStormCallMarker(marker);
        }

        void ClearTotemStormCalls()
        {
            foreach (var markers in totemStormCalls.Values)
                foreach (var marker in markers.TakeStrikes(double.PositiveInfinity, epoch))
                    RemoveTotemStormCallMarker(marker);
            totemStormCalls.Clear();
        }

        void RemoveTotemStormCallMarker(StormCallMarkers.Marker marker)
        {
            if (marker.Use is not TotemStormCallUse { Loop: not null }) return;
            if (!Active) { RetireSkillEffectObject(marker.Object); return; }
            Player.UntrackProjectileObject(marker.Object);
            WorldRecords(marker.Object, () => [InstanceProtocol.RemoveObject(marker.Object)], remove: true);
        }

        void StrikeTotemStormCall(TotemState.Totem totem, StormCallMarkers.Marker marker, TotemStormCallUse use)
        {
            var skill = SupportedSkill(Player, marker.Skill);
            var caster = TotemCasterStats(CharacterPlayerStats(Player));
            var area = SkillAreaStats(Player, skill.Stats, skill.Effect, caster);
            int Area(uint key) => area.GetValueOrDefault(key);
            int radius = SkillArea.Radius(SkillArea.BaseRadius(SkillsFor(Player).EffectId(skill.Effect), Area), Area, spell: true);
            if (use.Impact is { } art)
                Effect(marker.At.X, marker.At.Y, art, ProjectileRuntime.Time(StormCallImpactArtSeconds), radius);
            TotemNovaLocked(Player, this, totem, marker.At, radius, use.Sequence, sharedCritical: use.Critical);
            if (SkillsFor(Player).EffectId(skill.Effect) == "StormCallAltX")
            {
                double more = Math.Max(0, 1 + skill.Stats.GetValueOrDefault(Stat.SupportTotemDamagePlusPctFinal) / 100d)
                    * Math.Max(0, 1 + skill.Stats.GetValueOrDefault(Stat.SupportAdditionalTotemDamagePlusPctFinal) / 100d);
                PlaceStormCallBlood(marker.At, radius, skill.Stats, caster, more, totem: totem);
            }
        }

        internal void SuspendStormCall((ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, SupportedGem spell,
            (int X, int Y) from, (int X, int Y) aim, IReadOnlyList<(int X, int Y)> extraAreas,
            int addedChaos, double duration, int radius, string? loop, string? impact,
            double damageMore, double dotMore, double beidatMore, int suspendedArt)
        {
            if (SuspendInTimeSourceFor(gem.Effect, spell) is not { } suspension
                || CaptureSuspendedAreaSpell(gem.Id, spell, area: true, addedChaos) is not { } snapshot)
                return;

            int chanceOnCast = spell.Stats.GetValueOrDefault(Stat.StormCallChanceToStrikeOnCastPct);
            bool leavesBlood = SkillsFor(Player).EffectId(gem.Effect) == "StormCallAltX";
            QueueSuspendedMirage(suspension, gem.Effect, gem.Level, spell.Stats, from, aim, (id, body) =>
            {
                bool Current() => Active && Player.PlayerLife > 0
                    && ReferenceEquals(Player.Area.Monsters.GetValueOrDefault(id), body);
                var saved = snapshot with { Actor = id, Origin = from };
                var critical = new SkillCriticalRoll(saved.CriticalExtraRolls, saved.CriticalStable);
                long delay = ProjectileRuntime.Time(duration);
                long end = Runtime.Now + delay;
                foreach (var at in extraAreas.Prepend(aim))
                {
                    if (loop is not null && delay > 0) Effect(at.X, at.Y, loop, delay,
                        positionedFlags0: EffectObject.FixedRotation);
                    if (chanceOnCast > 0 && AreaRng(Player).Next(100) < chanceOnCast) Strike(at);
                    ScheduleContact(end, Current, () => Strike(at));
                }
                return Task.FromResult(end);

                void Strike((int X, int Y) at)
                {
                    if (impact is not null) Effect(at.X, at.Y, impact, ProjectileRuntime.Time(StormCallImpactArtSeconds),
                        radius, positionedFlags0: EffectObject.FixedRotation, artRadius: 250);
                    ReplayDelayedMirageHit(gem, saved, at, radius, critical, Current,
                        damageMore, beidatMore * suspension.More);
                    if (leavesBlood)
                        PlaceStormCallBlood(at, radius, spell.Stats, saved.HitInputs.Caster,
                            damageMore * dotMore * suspension.More);
                }
            }, art: suspendedArt);
        }

        internal void SchedulePlacedStormCall(
            (ushort Id, int Effect, string Name, int Level, int Quality, uint Gem) gem, PlacedAreaHit placement,
            (int X, int Y) aim, Func<bool> current)
        {
            if (!Active || !current()) return;
            var stats = placement.Device.Own;
            var caster = CharacterPlayerStats(Player);
            int Own(uint key) => stats.GetValueOrDefault(key);
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration),
                key => caster.GetValueOrDefault(key), Own);
            long due = Runtime.Now + ProjectileRuntime.Time(duration);
            var (loop, impact) = StormCallArt(StormCallVariation(Player, gem.Id, gem.Effect, gem.Gem, stats));
            var use = new PlacedStormCallUse(placement, current, loop, impact);
            var origin = placement.Device.At;
            var markers = Player.StormCall;
            foreach (var at in new[] { aim }.Concat(SpellCascadeAreas(Player, gem.Effect, stats, origin, aim)))
            {
                var marker = new StormCallMarkers.Marker(Player.TakeObjectId(), gem.Id, at,
                    due / (double)ProjectileRuntime.QuantaPerSecond, 0, Player.ProjectileEpoch, 0, use);
                lock (markers) markers.Place(marker);
                if (loop is not null)
                {
                    Player.TrackProjectileObject(marker.Object);
                    Create(marker.Object, () => InstanceEntities.CreateObject(marker.Object,
                        InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                        new EffectObject(at.X, at.Y, loop) { Flags0 = EffectObject.FixedRotation }.Blob()), wake: true);
                }
                int chance = Own(Stat.StormCallChanceToStrikeOnCastPct);
                if (chance > 0 && AreaRng(Player).Next(100) < chance)
                    CommitPlacedStormCallStrike(marker, use, removeMarker: false);
            }

            Runtime.Schedule(due, () =>
            {
                if (!Active) return;
                IReadOnlyList<StormCallMarkers.Marker> struck;
                lock (markers) struck = markers.TakeStrikes(ProjectileWorldTime(Player), Player.ProjectileEpoch);
                foreach (var marker in struck)
                    if (marker.Use is PlacedStormCallUse proxy)
                        CommitPlacedStormCallStrike(marker, proxy, removeMarker: true);
                    else Enqueue(() => StormCallStrike(Player, marker, removeMarker: true));
            });
        }

        internal void CommitPlacedStormCallStrike(StormCallMarkers.Marker marker, PlacedStormCallUse use, bool removeMarker)
        {
            if (Player.ProjectileEpoch != marker.Epoch) return;
            if (removeMarker && use.Loop is not null)
            {
                Player.UntrackProjectileObject(marker.Object);
                WorldRecords(marker.Object, () => [InstanceProtocol.RemoveObject(marker.Object)], remove: true);
            }
            if (Player.PlayerLife == 0 || !use.Current()) return;
            var device = use.Placement.Device;
            int radius = SkillRadius(Player, device.Own, spell: true, device.Effect);
            if (use.Impact is { } art)
                Effect(marker.At.X, marker.At.Y, art, ProjectileRuntime.Time(StormCallImpactArtSeconds), radius);
            use.Placement.Apply(Player, marker.At, radius, ProjectileWorldTime(Player));
            if (SkillsFor(Player).EffectId(device.Effect) == "StormCallAltX")
                PlaceStormCallBlood(marker.At, radius, device.Own,
                    device.Offense?.Caster ?? PlacedCasterStats(CharacterPlayerStats(Player)), use.Placement.DamageMore, device.Mine);
        }

        internal void PlaceStormCallBlood((int X, int Y) at, int radius, IReadOnlyDictionary<uint, int> own,
            IReadOnlyDictionary<uint, int> caster, double damageMore, bool? mine = null, TotemState.Totem? totem = null)
        {
            int Own(uint stat) => own.GetValueOrDefault(stat);
            int Caster(uint stat) => caster.GetValueOrDefault(stat);
            long Get(uint stat) => (long)Own(stat) + Caster(stat);
            double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSecondarySkillEffectDuration), Caster, Own,
                SkillDurationModifiers.Kinds.Secondary);
            double increased = Get(Stat.DamagePlusPct) + Get(Stat.OnWeaponGlobalDamagePlusPct) + Get(Stat.PhysicalDamagePlusPct) + Get(Stat.AreaDamagePlusPct)
                + Get(Stat.DamageOverTimePlusPct) + Get(Stat.PhysicalDamageOverTimePlusPct);
            if (Own(Stat.SpellDamageModifiersApplyToSkillDot) != 0)
                increased += DamageStats.SpellIncrease(s => ActorScale.Saturate(Get(s)));
            if (mine is { } isMine)
                increased += Get(isMine ? Stat.MineDamagePlusPct : Stat.TrapDamagePlusPct) + Get(Stat.TrapOrMineDamagePlusPct);
            else if (totem is not null)
                increased += Get(Stat.TotemDamagePlusPct);
            double more = StormCallGroundMore.Aggregate(damageMore, (m, key) => m * Math.Max(0, 1 + Own(key) / 100d));
            if (Own(Stat.SpellDamageModifiersApplyToSkillDot) != 0)
                more *= PlayerHitDamage.SpellDamageMore(Caster, DamageTypeHistory.Physical);
            more *= LifetapDamageOverTimeMore(Player, ProjectileWorldTime(Player), Own);
            double multiplier = Math.Max(0, 1 + (Get(Stat.DotMultiplierPlus) + Get(Stat.PhysicalDotMultiplierPlus)) / 100d);
            double dps = Own(Stat.BasePhysicalDamageToDealPerMinute) / 60d
                * Math.Max(0, 1 + increased / 100d) * more * multiplier
                * Game.SupportedDotMore(DamageType.Physical, key => ActorScale.Saturate(Get(key)), lifetap: false);
            var damage = new SkillDamageContext(SkillHitKind.Spell, caster)
                .OverTime(new DamageOverTime(DamageType.Physical, dps, duration));
            PlaceDamageGround(Vector(at), radius, duration, DamageType.Physical, damage.DamagePerSecond, Runtime.Now, TrarthusBloodArt,
                loot: KillLootSupport.Read(own), proxy: totem is not null, totem: totem);
        }
    }
}
