using System.Collections.Frozen;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string BrineTorrentEffect = "BrineTorrent";
    const ushort TideCallerNode = 17080;
    const ushort BrineAllyBuff = 2727;
    const ushort BrineEnemyBuff = 2728;
    // GroundEffects' Brine piece has a 250-world-unit radius (23 cells).
    const int BrineBaseRadius = 23;
    const string BrineGroundStatKey = "BrineGround";
    // MiscAnimated BrineRotBrineTorrentLoop and BrineRotBrineTorrentImpact.
    const string BrineMarkerArt = "Metadata/Effects/Spells/monsters_effects/League_Deepwater/notables/geyser_loop.ao";
    const string BrineImpactArt = "Metadata/Effects/Spells/monsters_effects/League_Deepwater/notables/geyser_burst.ao";

    static readonly object BrinePlayerStatsOwner = new();
    static readonly IReadOnlyDictionary<uint, int> BrineAllyStats = new Dictionary<uint, int>
    {
        [Stat.PhysicalDamagePctToAddAsCold] = 10,
        [Stat.PhysicalDamagePctToAddAsLightning] = 10,
    }.ToFrozenDictionary();
    static readonly IReadOnlyDictionary<uint, int> BrineEnemyStats = new Dictionary<uint, int>
    {
        [Stat.ColdAilmentEffectOnSelfPlusPct] = 30,
        [Stat.LightningAilmentEffectOnSelfPlusPct] = 30,
        [Stat.PhysicalDamageReductionRatingPlusPct] = -25,
        [Stat.EvasionRatingPlusPct] = -25,
    };
    static readonly Buff BrineAlly = new(BrineAllyBuff);
    static readonly Buff BrineEnemy = new(BrineEnemyBuff);

    static readonly RuleTable<GameArea, BrineArea> BrineAreas = new();

    static bool HasAllyBrine(SpawnedMonster? monster) => monster is { TemporaryStats.Count: > 0 }
        && monster.TemporaryStats.TryGetValue(BrineGroundStatKey, out var stats) && ReferenceEquals(stats, BrineAllyStats);

    static bool HasTideCaller(Player player) => player.Character.DescendancyNodes.Contains(TideCallerNode);
    static bool BrineSourceActive(Player player) => !player.Closed && !player.LeavingArea
        && player.PendingTransfer is null && player.PlayerLife > 0 && HasTideCaller(player);

    // Only accepted self-casts enter here: triggers, repeats and placed proxies have their own release paths.
    static void TryTriggerBrineTorrent(Player player, ushort cast, int effect, (int X, int Y) aim, double acceptedAt)
    {
        if (!HasTideCaller(player)) return;
        var skills = SkillsFor(player);
        if (!skills.IsSpell(effect) || !(skills.HasType(effect, "Fire") || skills.HasType(effect, "Cold") || skills.HasType(effect, "Lightning"))
            || skills.HasType(effect, "Triggered") || skills.HasType(effect, "InbuiltTrigger") || IsTotemSkill(player, cast))
            return;
        TriggerBrineTorrent(player, aim, acceptedAt);
    }

    static void TriggerBrineTorrent(Player player, (int X, int Y) aim, double acceptedAt)
    {
        using var mutation = ProjectileMutation(player, advance: false);
        if (!BrineSourceActive(player) || player.Paused || InTown(player)) return;
        var skills = SkillsFor(player);
        var torrent = GemSkillEffects(player).FirstOrDefault(g => skills.EffectId(g.Effect) == BrineTorrentEffect);
        if (torrent.Id == 0 || GemSkillInstanceDisabled(player, torrent.Effect, torrent.Id, triggered: true) is not null)
            return;
        var source = SupportedSkill(player, torrent.Id);
        if (!source.Granted || CooldownForSkill(player, torrent.Id) is not { } plan
            || !RandomRolls.Chance(source.Stats.GetValueOrDefault(Stat.CastOnElementalSpellUsePct), 100, AreaRng(player)))
            return;

        var session = ProjectilesFor(player);
        if (!session.Active) return;
        int key = CooldownKey(player, torrent.Effect, torrent.Id);
        var cooldown = CooldownStateLocked(player, key, plan, acceptedAt);
        if (!cooldown.Ready) return;
        bool preventsCooldown = CooldownResetTriggered(player, torrent.Effect, torrent.Id, AreaRng(player));
        if (!preventsCooldown && !cooldown.TryUse(acceptedAt, plan)) return;

        player.CooldownSources[torrent.Effect] = torrent.Id;
        player.SkillReadyAt[key] = acceptedAt + cooldown.RemainingSeconds;
        if (preventsCooldown) cooldown.SynchronizeNativeReset(torrent.Id, plan.BaseMilliseconds);
        else cooldown.ConfirmNativeUse(cooldown.UseVersion, torrent.Id, synchronizeProgress: true);
        var stats = CharacterPlayerStats(player);
        int Caster(uint stat) => stats.GetValueOrDefault(stat);
        int Own(uint stat) => source.Stats.GetValueOrDefault(stat);
        double delay = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration), Caster, Own);
        double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSecondarySkillEffectDuration), Caster, Own,
            SkillDurationModifiers.Kinds.Secondary);
        var from = player.Walk.Position(acceptedAt);
        int hitRadius = SkillRadius(player, source.Stats, spell: true, torrent.Effect);
        var areaStats = SkillAreaStats(player, source.Stats, torrent.Effect, stats);
        int groundRadius = SkillArea.Radius(BrineBaseRadius, areaStats.GetValueOrDefault, spell: true);
        ushort sequence = NextLockstepSequence(player);
        if (!player.Connection.LockstepClient) sequence &= 0x7fff;

        bool Current() => session.Active && BrineSourceActive(player)
            && SameTriggerSource(source, SupportedSkill(player, torrent.Id));
        // The delay and impact use their native effect objects, independent of casting the parent spell.
        uint marker = session.CreateBrineVisual(aim, BrineMarkerArt, 1,
            $"Surging Torrent marker at {aim}");
        session.Enqueue(() => SendNativeCooldownRefresh(player));
        session.ScheduleContact(ProjectileRuntime.Time(acceptedAt + delay), () => true, () =>
        {
            session.RemoveBrineVisual(marker);
            if (!Current()) return;
            uint impact = session.CreateBrineVisual(aim, BrineImpactArt, 1,
                $"Surging Torrent impact at {aim}");
            if (impact != 0) session.ScheduleContact(session.Runtime.Now + ProjectileRuntime.Time(1), () => true,
                () => session.RemoveBrineVisual(impact));

            var hit = AreaSkillHitForUse(null, player, torrent.Id, torrent, from, aim, immediate: true, sequence: sequence,
                melee: false, triggeredCurrent: Current, nearbyOnly: true, triggeredSpellSource: source,
                radiusOverride: hitRadius, scheduledSession: session);
            if (!hit.IsCompleted) throw new InvalidOperationException("A scheduled Surging Torrent must not yield.");
            hit.GetAwaiter().GetResult();
            session.PlaceBrineGround(aim, groundRadius, duration);
        });
    }

    sealed class BrineArea
    {
        public Player[] Players = [];
        public readonly List<BrinePatch> Patches = [];
        public readonly Dictionary<EntityId, BrineCoverage> Covered = [];
    }

    sealed record BrinePatch(ProjectileSession Source, Zone Zone, uint Visual, double Ends);

    sealed class BrineCoverage(SpawnedMonster? monster)
    {
        public readonly SpawnedMonster? Monster = monster;
        public bool Hostile = monster?.Hostile == true;
        public int Count = 1;
    }

    static void EnterBrine(GameArea area, BrineArea ground, EntityId id)
    {
        if (ground.Covered.TryGetValue(id, out var covered))
        {
            covered.Count++;
            return;
        }
        var recipient = new BrineCoverage(area.Monsters.GetValueOrDefault(id.Value));
        ground.Covered.Add(id, recipient);
        ApplyBrine(area, id, recipient);
    }

    static void ApplyBrine(GameArea area, EntityId id, BrineCoverage covered)
    {
        if (covered.Monster is { } monster)
        {
            monster.SetTemporaryStats(BrineGroundStatKey, covered.Hostile ? BrineEnemyStats : BrineAllyStats);
            monster.PresentationChanged?.Invoke();
        }
        else area.SetStatBuff(id, BrinePlayerStatsOwner, BrineAllyStats);
        area.Buffs.Set(id.Value, covered.Hostile ? BrineEnemy : BrineAlly);
    }

    static void LeaveBrine(GameArea area, BrineArea ground, EntityId id)
    {
        if (!ground.Covered.TryGetValue(id, out var covered) || --covered.Count > 0) return;
        ground.Covered.Remove(id);
        if (covered.Monster is { } monster)
        {
            monster.RemoveTemporaryStats(BrineGroundStatKey);
            monster.PresentationChanged?.Invoke();
        }
        else area.RemoveStatBuff(id, BrinePlayerStatsOwner);
        area.Buffs.Clear(id.Value, covered.Hostile ? BrineEnemyBuff : BrineAllyBuff);
    }

    static void RemoveBrinePatch(GameArea area, BrineArea ground, int index)
    {
        var patch = ground.Patches[index];
        foreach (var id in patch.Zone.Inside) LeaveBrine(area, ground, id);
        area.Zones.Remove(patch.Zone);
        ground.Patches.RemoveAt(index);
        patch.Source.RemoveBrineVisual(patch.Visual);
    }

    internal static void AdvanceBrineGround(GameArea area, Player[] players)
    {
        double now = area.Time;
        if (BrineAreas.TryGetValue(area, out var ground))
        {
            ground.Players = players;
            for (int i = ground.Patches.Count - 1; i >= 0; i--)
            {
                var patch = ground.Patches[i];
                if (now >= patch.Ends || !patch.Source.Active || !BrineSourceActive(patch.Source.Player))
                    RemoveBrinePatch(area, ground, i);
            }
            // Conversion can change a monster's side without moving it out of the patch.
            foreach (var (id, covered) in ground.Covered)
            {
                if (covered.Monster is not { Dead: false, Life: > 0 } monster || monster.Hostile == covered.Hostile)
                    continue;
                area.Buffs.Clear(id.Value, covered.Hostile ? BrineEnemyBuff : BrineAllyBuff);
                covered.Hostile = monster.Hostile;
                ApplyBrine(area, id, covered);
            }
        }

        foreach (var player in players)
        {
            if (!BrineSourceActive(player) || player.Paused || InTown(player)) continue;
            var at = player.Walk.Position(now);
            if (!player.Walk.Moving(now)) continue;
            var session = ProjectilesFor(player);
            if (!session.BrinesAt(at, now)) continue;
            int duration = StatSourceValues(player).GetValueOrDefault(Stat.BloodlineGroundBrineDurationMs);
            if (duration > 0) session.PlaceBrineGround(at, BrineBaseRadius, duration / 1000d, players);
        }
    }

    public sealed partial class ProjectileSession
    {
        Dictionary<uint, Visual>? brineVisuals;
        GameArea? brineGroundArea;
        (int X, int Y) lastBrineStep;
        double nextBrineStep = double.NegativeInfinity;

        internal bool BrinesAt((int X, int Y) at, double now)
        {
            // Only lay another patch after travelling to a different cell. An immediate relocation starts a new patch,
            // while successive patches along an ordinary walk overlap.
            if (now < nextBrineStep || !double.IsNegativeInfinity(nextBrineStep) && at == lastBrineStep) return false;
            lastBrineStep = at;
            nextBrineStep = now + .25;
            return true;
        }

        internal void PlaceBrineGround((int X, int Y) at, int radius, double duration, Player[]? players = null)
        {
            if (!Active || !BrineSourceActive(Player) || duration <= 0 || Player.Frames.Area is not { } area) return;
            var ground = BrineAreas.GetOrCreateValue(area);
            ground.Players = players ?? Player.Frames.Players();
            brineGroundArea = area;
            var art = GroundArt.Of("Brine", 0);
            uint visual = CreateBrineVisual(at, art?.Pieces[0], radius / (float)BrineBaseRadius,
                $"Brine Ground at {at}, radius {radius}, expires in {duration:0.00}s");
            var zone = area.Zones.Add(new()
            {
                At = at,
                Radius = () => radius,
                Reach = id =>
                {
                    if (area.Monsters.TryGetValue(id.Value, out var monster))
                        return monster is { Dead: false, Life: > 0, WorldHidden: false }
                            && (monster.Hostile || monster.FightsForPlayers || monster.IsAlliedCompanion || monster.OwnerId is not null) ? 0 : null;
                    foreach (var peer in ground.Players)
                        if (peer.Id == id.Value && peer.PlayerLife > 0 && !peer.Closed && !peer.LeavingArea) return 0;
                    return null;
                },
                Entered = id => EnterBrine(area, ground, id),
                Left = id => LeaveBrine(area, ground, id),
            }, CombatLifetime);
            ground.Patches.Add(new(this, zone, visual, area.Time + duration));
        }

        internal uint CreateBrineVisual((int X, int Y) at, string? art, float scale, string log)
        {
            if (art is null || !Active) return 0;
            uint id = Player.TakeObjectId();
            Visual visual;
            lock (unremoved)
            {
                if (!Active) return 0;
                visual = unremoved[id] = new Visual(id, default, Player.Area);
                (brineVisuals ??= []).Add(id, visual);
                visual.Registration = Player.RegisterProjectileObject(id);
            }
            var effect = new EffectObject(at.X, at.Y, art) { Flags0 = EffectObject.FixedRotation, Scale = scale };
            Create(id, () =>
            {
                if (!visual.TryCreate()) return null;
                return InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob());
            }, wake: true, log: log);
            return id;
        }

        internal void RemoveBrineVisual(uint id)
        {
            Visual? visual;
            lock (unremoved)
                if (brineVisuals is null || !brineVisuals.Remove(id, out visual)) return;
            bool made = visual.End();
            if (!Active)
            {
                RemoveInactive(visual, made);
                return;
            }
            RemoveVisual(visual, () => Player.UntrackProjectileObject(id, visual.Registration) && visual.Created
                ? [InstanceProtocol.RemoveObject(id)] : null);
        }

        void ClearBrineTorrent()
        {
            if (brineGroundArea is { } area && BrineAreas.TryGetValue(area, out var ground))
            {
                // Undo the zone and its temporary stats even if the area parks before the next step.
                if (area.Driven && !area.Owned) area.Defer(RemovePatches);
                else RemovePatches(area);

                void RemovePatches(GameArea a)
                {
                    for (int i = ground.Patches.Count - 1; i >= 0; i--)
                        if (ReferenceEquals(ground.Patches[i].Source, this)) RemoveBrinePatch(a, ground, i);
                }
            }
            // Invalidate retires them from unremoved.
            lock (unremoved) brineVisuals?.Clear();
        }
    }
}
