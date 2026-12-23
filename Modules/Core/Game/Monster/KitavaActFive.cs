using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

/// <summary>The Cathedral Rooftop encounter. The Feeding Trough and map variants have different scripts.</summary>
static class KitavaActFive
{
    internal const string Area = "1_5_8", Root = "Metadata/Monsters/KitavaBoss/";
    internal const string First = Root + "Kitava1", Second = Root + "Kitava2", Last = Root + "Kitava3", Heart = Root + "KitavaHeart";
    const string Sign = Root + "SignOfPurity/SignOfPurity", Art = "Metadata/Effects/Spells/monsters_effects/act10/Kitava/";
    internal const string Complete = "a5q6-CompletedBoss";
    const ushort Emerge = 16641 & 0x3fff, SignBeam = 54; // ActionTypes.Emerge and MiscBeams.SignOfPurityBeam
    const ushort DestroySign = 33034 & 0x3fff, SinPickup = 24199 & 0x3fff; // ActionTypes basic skills
    // SinPickup (0x1412bd2e0) runs two clips at speed 1.0:
    // 1) Knockdown (0x62 → knock_down_01 / knocked_down_01: 600 ms on Str/Int/DexInt, 666 ms on the other four rigs),
    // 2) DodgeBack (0x57 → pick_up_Sin_01 + attached Metadata/NPC/Act5/Sin.ao pick_up_Swordsman_01: 5666 ms, contact 5466 ms).
    // Start a 0.25 s FadeMove (0.8 * 0.25 = 0.20 s darken) at contact (5.466 s) so full black and 0x01b7 land at 5.666 s;
    // altClear (0x00cb bit 1, 0x141659f70) holds black through the post-clip Idle blend and dock load before a 1.5 s clear.
    const double DefaultKnockdownSeconds = 0.666, PickupContactOffset = 5.466, PickupClipDuration = 5.666;
    const float RescueFadeSeconds = 0.25f;
    const double RescueTeleportDelay = 0.22, RescueHoldAfterClip = 0.50;
    const double SignExplosionPeak = 1.299, SignExplosionDuration = 3.333, ArenaRadius = 240;
    // Bit 15 (0x8000) bypasses Actor::CanStartAction (0x141e941a0) to preempt any active player action immediately;
    // bit 0 (0x0001) runs in place (0x141e95400) so Lockstep clients skip approach pathing before Knockdown.
    const ushort SinPickupFlags = 0x8001;
    static (double FadeAt, double LockDuration) PickupTiming(Player p)
    {
        string ao = Environment.GetEnvironmentVariable("Game_PLAYER_AO")
            ?? Game.SkillsFor(p).ClassFor(p.Character.ClassRow).AnimatedObject;
        double knockdown = (Animations.ClipLengthMs(ao, "knock_down_01")
            ?? Animations.ClipLengthMs(ao, "knocked_down_01")) is int ms and > 0
            ? ms / 1000d
            : DefaultKnockdownSeconds;
        return (knockdown + PickupContactOffset, knockdown + PickupClipDuration + RescueHoldAfterClip);
    }
    static readonly int[] Effects = [6598, 6599, 6600, 6601, 6602, 6590, 6594, 6636, 6638, 6603, 6604, 6619, 6622, 6586];
    static readonly Store<InstanceState, Fight> Fights = new();
    static readonly Store<Player, Exposure> Exposures = new();
    static readonly RuleTable<AreaLayout, AreaPopulation.RoomPoint?> Anchors = new();
    static readonly Store<Player, DockCleanup> Docks = new();
    static readonly RuleTable<SkillCatalog, ConcurrentDictionary<(int, byte), (int Level, Dictionary<uint, int> Stats, double Multiplier, int Crit)>> Native = new();
    sealed class Exposure { public double Dps; }
    sealed class DockCleanup { public double Next; }
    internal static bool IsBody(MonsterCatalog.Variety? v) => v?.Id is First or Second or Last;
    internal static bool IsActor(MonsterCatalog.Variety? v) => IsBody(v) || v?.Id == Heart;
    static string Flag(string name) => Quests.InstanceFlag("KitavaAct5-" + name);
    internal static LifePhaseGate? Phases(MonsterCatalog.Variety v) => v.Id switch
    {
        First => new([90]), Second => new([75, 60, 50]), Heart => new([50, 1]), _ => null,
    };
    internal static AreaPopulation.RoomPoint? FixedAnchor(Player c) => Anchors.GetValue(c.Layout, _ =>
    {
        if (c.LaterFormPoints.TryGetValue(First, out var supplied)) return new("force:mapboss", supplied.X, supplied.Y);
        return AreaPopulation.LoadPoints(Area, c.Seed, []).FirstOrDefault(p => p.Name == "force:mapboss");
    });
    static ushort Skill(int effect) => (ushort)(0x4000 + Array.IndexOf(Effects, effect));
    static (int Level, Dictionary<uint, int> Stats, double Multiplier, int Crit) Data(Player c, int effect, byte level) =>
        Native.GetValue(Game.SkillsFor(c), _ => new()).GetOrAdd((effect, level), p => GolemData.Skill(Game.SkillsFor(c), p.Item1, p.Item2));
    static int Stat(Player c, int effect, byte level, uint name) =>
        Data(c, effect, level).Stats.GetValueOrDefault(name);
    internal static MonsterAttack Attack(Player c, MonsterCatalog.Variety v, byte level, int effect)
    {
        var row = Data(c, effect, level);
        bool spell = Game.SkillsFor(c).IsSpell(effect);
        DamagePacket damage;
        if (spell)
        {
            damage = DamagePacket.Empty;
            foreach (var type in DamageTypes.ConversionOrder)
            {
                string slug = type.ToString().ToLowerInvariant();
                int min = Stat(c, effect, level, global::Stat.Of($"spell_minimum_base_{slug}_damage")), max = Stat(c, effect, level, global::Stat.Of($"spell_maximum_base_{slug}_damage"));
                if (max > 0) damage = damage.Add(type, new(min, max));
            }
        }
        else
        {
            var (min, max) = Monsters.BaseDamage(v, level) ?? (1, 1);
            damage = DamagePacket.Of(DamageType.Physical, min, max).Scale(row.Multiplier * Math.Max(0, 1 + Stat(c, effect, level, global::Stat.ActiveSkillDamagePlusPctFinal) / 100d));
            double fire = Math.Clamp(Stat(c, effect, level, global::Stat.SkillPhysicalDamagePctToConvertToFire), 0, 100) / 100d;
            if (fire > 0) { var physical = damage[DamageType.Physical]; damage = DamagePacket.Of(DamageType.Physical, physical.Min * (1 - fire), physical.Max * (1 - fire)).Add(DamageType.Fire, physical.Scale(fire)); }
        }
        double seconds = Game.SkillsFor(c).CastTimeMs(effect) / 1000d;
        seconds /= Math.Max(.01, 1 + Stat(c, effect, level, spell ? global::Stat.ActiveSkillCastSpeedPlusPctFinal : global::Stat.ActiveSkillAttackSpeedPlusPctFinal) / 100d);
        return new(Skill(effect), Math.Max(.1, seconds), 150, effect is 6619 or 6622 ? DamagePacket.Empty : damage)
        {
            Spell = spell, Scripted = true, Effect = effect,
            Projectile = effect is 6636 or 6638 ? new("Metadata/Projectiles/KitavaDebrisThrow", 750, true, 3)
                { Count = 4, SpreadRadius = 18, AreaRadius = 10 } : Game.SkillsFor(c).MonsterProjectile(effect),
        };
    }
    internal static IReadOnlyList<GrantedSkill>? SkillsFor(Player c, MonsterCatalog.Variety v, byte level)
    {
        if (v.Id is not (First or Second)) return null;
        var catalog = Game.SkillsFor(c);
        var result = new List<GrantedSkill>();
        foreach (int effect in Effects.AsSpan(0, v.Id == Second ? Effects.Length : 11))
        {
            int skillLevel = catalog.MaxLevelAt(effect, level);
            var stats = MonsterProjectileSkillStats(c, effect, skillLevel, Attack(c, v, level, effect));
            // The seven slams share one ActiveSkill. The art variant chooses the hand and contact.
            if (catalog.ArtVariation(effect) is > 0 and var art)
                stats = [.. stats, (global::Stat.SkillArtVariation, art)];
            if (effect is 6619 or 6622)
                stats = [.. stats, (global::Stat.SkillEffectDuration, Stat(c, effect, level, global::Stat.BaseSkillEffectDuration)),
                    (global::Stat.SecondarySkillEffectDuration, Stat(c, effect, level, global::Stat.BaseSecondarySkillEffectDuration))];
            if (catalog.FindByRow(Skill(effect), effect, skillLevel, WithBehaviourVariation(c, effect,
                [.. stats, (global::Stat.ActionDoNotFaceTarget, 1)])) is { } skill) result.Add(skill);
        }
        return result;
    }
    public static async Task Tick(Player c)
    {
        if (c.Layout.Id != Area || !CurrentGameWork || !c.Connection.PlayerSent || c.Closed || c.LeavingArea || c.Paused) return;
        if (c.Character.HasQuestFlag(Complete) && AreaTime(c) >= Docks.GetOrCreateValue(c).Next)
        {
            Docks.GetOrCreateValue(c).Next = AreaTime(c) + 1;
            await ClearDock(c);
        }
        if (!Fights.TryGetValue(c.Instance, out var f))
        {
            KeyValuePair<uint, SpawnedMonster> found;
            found = c.Area.Monsters.FirstOrDefault(p => IsBody(p.Value.Variety) && !p.Value.Dead);
            if (found.Value is null) return;
            f = Fights.GetValue(c.Instance, _ => new(found.Key, found.Value, c));
        }
        await f.Gate.WaitAsync();
        try { await f.Bind(c); if (IsMonsterRunner(c)) await f.Step(c, AreaTime(c)); }
        finally { f.Gate.Release(); }
    }
    internal static List<uint> RetireDockCreatures(Player c)
    {
        var points = c.Layout.Level?.RoomObjects.Where(o => o.Type is "Metadata/Terrain/Act5/Area8/Objects/LandingZone"
            or "Metadata/NPC/Act5/SinKitava" or "Metadata/NPC/Act5/Lilly").Select(o => (o.X, o.Y)).ToArray() ?? [];
        if (points.Length == 0) return [];
        double now = AreaTime(c);
        bool Safe((int X, int Y) at) => points.Any(a => points.Any(b => Fight.LineDistance(at, a, b) < 75));
        var gone = c.Area.Monsters.Where(m => m.Value.Hostile && m.Value.OwnerId is null && !m.Value.Dead
            && m.Value.Rarity != MonsterRarity.Unique && Safe(m.Value.Walk.Position(now))).ToArray();
        foreach (var (id, m) in gone)
        {
            m.Dead = true; m.Life = 0; m.ActionGeneration++;
            c.Area.Monsters.Remove(id); c.Instance.World.MonsterOrigins.TryRemove(id, out _);
        }
        return [.. gone.Select(m => m.Key)];
    }
    static async Task ClearDock(Player c)
    {
        foreach (uint id in RetireDockCreatures(c))
        {
            BossBars(c).Remove(id);
            await SendWorldRemoval(c, id, "[Kitava A5] dock creature retired without rewards");
        }
    }
    public static Task Leaving(Player c)
    {
        if (Exposures.TryGetValue(c, out var e)) { c.Degens[e] = 0; e.Dps = 0; }
        return Task.CompletedTask;
    }
    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose() { foreach (var f in Fights) f.Value.Stop(); foreach (var p in Exposures) _ = Leaving(p.Key); }
    }
    internal static bool? GateShown(Player c, AreaTransitionObject t)
    {
        if (c.Layout.Id != Area) return null;
        // The room includes a decorative Steam portal doodad. It is not a usable telepad.
        if (t.SourceType?.Contains("PortalToggleable", StringComparison.Ordinal) == true
            || t.Model?.Contains("Town_Portals/steam_portals/", StringComparison.OrdinalIgnoreCase) == true) return false;
        if (t.SourceType?.Contains("CathedralKitavaLadder", StringComparison.Ordinal) == true
            || AreaTransitionCatalog.IdOf(t.DestinationHash16) == "2_6_town") return c.Character.HasQuestFlag(Complete);
        return null;
    }
    sealed record Hit(double At, int Generation, int Effect, (int X, int Y) Aim, double Radius);
    static string Animation(int effect) => effect switch
    {
        6598 => "GroundSlam", 6599 => "Melee", 6600 => "OffMelee", 6601 => "GlacialHammer", 6602 => "OffGlacialHammer",
        6603 => "Backstab", 6604 => "OffBackstab", 6590 => "HeavyStrike", 6594 => "OffHeavyStrike",
        6636 => "OffPowerShot", 6638 => "PowerShot", 6619 => "Puncture", 6622 => "OffPuncture",
        6586 => "SpellAreaOfEffect", _ => throw new ArgumentOutOfRangeException(nameof(effect)),
    };
    sealed record Patch((int X, int Y) At, double From, double Until, double Radius, int Effect);
    sealed record Visual(uint Id, (int X, int Y) At, string Model, uint Clip, double Until);
    internal sealed class Fight
    {
        internal readonly SemaphoreSlim Gate = new(1);
        readonly GameArea area;
        readonly List<Player> players = [];
        readonly HashSet<Player> bound = [];
        readonly HashSet<Player> rescued = [];
        readonly HashSet<Player> frozen = [];
        readonly List<Hit> hits = [];
        readonly List<Patch> patches = [];
        readonly List<Visual> visuals = [];
        readonly HashSet<uint> adds = [];
        readonly HashSet<Player> struckPlayers = [];
        readonly HashSet<(Player, uint)> struckMinions = [];
        readonly Dictionary<uint, double> carry = [];
        uint id, heartId, signId, beamId;
        SpawnedMonster body;
        SpawnedMonster? heart;
        readonly AreaPopulation.RoomPoint anchor;
        readonly (int X, int Y) signAt, heartAt;
        double deadline, ready, nextSpecial, nextDark, nextDebris, nextAdds, lastGround;
        bool stopped, initialized, championSpawned;
        int stage, slams, swipes, throws, portals;
        double nextSwipe, nextPulse, beamUntil;
        const string DarkArt = Art + "devouring_darkness/";
        sealed record Portal((int X, int Y) At, uint Id, double Start, double Duration, double Trail, int Effect)
        {
            public int Emitted;
        }
        Portal? portal;
        // 0 emerge, 1 first body, 2 change form, 3 second body, 4 expose, 5 heart, 6 recover, 7 enrage, 8 beam, 9 rescue, 10 complete, 11 second body exits.
        public Fight(uint objectId, SpawnedMonster monster, Player c)
        {
            area = c.Area;
            id = objectId; body = monster; var (x, y) = monster.Walk.Position(AreaTime(c));
            anchor = FixedAnchor(c) ?? new("force:mapboss", x, y);
            var sign = c.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == Sign);
            signAt = sign is null ? (anchor.X, anchor.Y - 100) : (sign.X, sign.Y);
            heartAt = c.Layout.Near(((anchor.X + signAt.X) / 2, (anchor.Y + signAt.Y) / 2));
            var h = c.Area.Monsters.FirstOrDefault(p => p.Value.Variety?.Id == Heart && !p.Value.Dead);
            heartId = h.Key; heart = h.Value;
            foreach (var add in c.Area.Monsters.Where(m => m.Value.SummonerId == objectId && !m.Value.Dead)) adds.Add(add.Key);
            championSpawned = c.Area.Monsters.Values.Any(m => (m.Variety?.Id == Root + "KitavaMinionBoss1" || m.Variety?.Id == Root + "KitavaMinionBoss2") && !m.Dead);
            body.LifePhases ??= Phases(body.Variety!);
            if (body.Variety?.Id == First && body.LifePhases?.Active == true) stage = 2;
            if (body.Variety?.Id == Second)
                stage = body.LifePhases switch
                {
                    { Active: true, Completed: 2 } => 11,
                    { Active: true } when heart?.LifePhases?.Active == true => 6,
                    { Active: true } when heart is { EntranceGrace: false } => 5,
                    { Active: true } => 4,
                    _ => 3,
                };
            if (body.Variety?.Id == Last) stage = 7;
            if (c.Instance.HasState(Flag("Complete"))) stage = 10;
        }
        IEnumerable<Player> Present => players.Where(p => !p.Closed && !p.LeavingArea);
        bool Awake(Player p) => MonsterShown(p, id) && !MonsterAsleep(p, id);
        public async Task Bind(Player c)
        {
            players.RemoveAll(p => p.Closed || p.LeavingArea);
            // A joining client is written the fight's effects by the area's own records (AreaObjectRecords.Join): creating
            // them again here gave it a second 0x02bb for each, and a shared record for every other client too.
            if (!players.Contains(c)) players.Add(c);
            if (Awake(c) && bound.Add(c) && SkillsFor(c, body.Variety!, body.Level) is { } skills)
            {
                // This player's own view of the fight: written to that player alone.
                var previousView = Program.ViewOf.Value;
                Program.ViewOf.Value = c;
                try { await SendWorldRecord(c, id, InstanceEntities.PlayerSkillsChange(id, skills, []), "[Kitava A5] native actor skills"); }
                finally { Program.ViewOf.Value = previousView; }
            }
        }
        Player? SelectBroadcaster(bool requireAwake)
        {
            Player? fallback = null;
            foreach (var p in players)
            {
                if (p.Closed || p.LeavingArea) continue;
                if (requireAwake && !Awake(p)) continue;
                if (p.PlayerLife > 0 && !p.Paused) return p;
                fallback ??= p;
            }
            return fallback;
        }
        Task All(uint target, byte[] bytes, bool actor = false) => All(target, new[] { bytes }, actor);
        async Task All(uint target, byte[][] records, bool actor = false)
        {
            if (SelectBroadcaster(actor) is { } p)
            { await SendWorldRecords(p, target, () => records.Select(r => r.ToArray()).ToArray(), null,
                still: () => !stopped && CurrentGameWork && !p.Closed && !p.LeavingArea); }
        }
        async Task AllRemoval(uint target)
        {
            if (SelectBroadcaster(false) is { } p)
            { await SendWorldRemoval(p, target); }
        }
        async Task Basic(Player c, ushort skill, double now, double seconds, uint? target = null)
        {
            var actor = CampaignBossHelpers.ActionActor(c);
            body.ActionGeneration++; body.SwingGeneration = null; body.BusyUntil = now + seconds;
            ushort seq = body.NextSequence();
            var start = skill == Emerge
                ? InstanceProtocol.ActionStarted(id, anchor.X, anchor.Y, anchor.X, anchor.Y, skill, seq, 0x0800, id)
                : InstanceProtocol.ActionStarted(id, anchor.X, anchor.Y, signAt.X, signAt.Y, skill, seq, actor.MonsterOrderFlags, targetObjectId: target);
            await All(id, [start, InstanceProtocol.ActionEnded(id)], true);
        }
        async Task ShowBar()
        {
            body.BossBarShown = true;
            if (body.States is not { } states) return;
            body.States = states.Set("boss_life_bar", 1).Set("disable_life_bar", 0);
            if ((Present).FirstOrDefault() is { } p)
            {
                CampaignBossHelpers.PublishBossBarProtection(p.Area, id, body, body.EntranceGrace);
                if (p.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                    p.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { StateMachine = body.States } };
                BossBars(p).Add(id);
                int component = body.Variety!.ComponentsOrBase.ToList().IndexOf("StateMachine");
                if (Awake(p) && component >= 0) { await SendWorldRecord(p, id, InstanceEntities.StateMachineUpdate(id, (byte)component, body.States), null); }
            }
        }
        async Task<bool> Swap(Player c, string type, double now)
        {
            var v = Monsters.Find(type);
            if (v is not { Supported: true } || !v.Id.Equals(type, StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine($"[Kitava A5] missing campaign Kitava form {type}");
                return false;
            }
            uint previous = id;
            var previousBody = body;
            uint life = previousBody.Life, maximum = previousBody.MaxLife;
            // Create the successor awake (owned spawn avoids the far-from-player sleep create path) before
            // retiring the old body, so a failed spawn cannot leave the encounter without a boss.
            uint nextId = await SpawnMonster(c, v, previousBody.Level, MonsterRarity.Unique,
                anchor.X, anchor.Y, rotation: anchor.Angle, scripted: true, placement: MonsterPlacement.Established,
                owned: (_, m) => { m.Aggro = true; });
            if (nextId == 0 || !c.Area.Monsters.TryGetValue(nextId, out var nextBody))
            {
                Console.WriteLine($"[Kitava A5] could not create campaign Kitava form {type}");
                return false;
            }
            nextBody.EntranceGrace = true;
            CampaignBossHelpers.ClearInvulnerableOnUnload(c.Area, previous, previousBody, BossForms.CannotBeDamagedBuff);
            await CampaignBossHelpers.RetireMonsters(c, [previous]);
            foreach (var p in Present) { BossBars(p).Remove(previous); }
            id = nextId; body = nextBody; bound.Clear();
            if (maximum > 0) body.Life = (uint)((ulong)body.MaxLife * life / maximum);
            await All(id, InstanceProtocol.LifeUpdate(id, body.Life));
            await ShowBar();
            Console.WriteLine($"[Kitava A5] form {type.Split('/')[^1]} at ({anchor.X}, {anchor.Y})");
            return true;
        }
        static void Protection(Player c, uint actor, SpawnedMonster monster)
        {
            bool active = monster.EntranceGrace;
            if (monster.DamageImmune == active) return;
            CampaignBossHelpers.SetInvulnerable(c, actor, monster, active, BossForms.CannotBeDamagedBuff);
            // Buff 350 grants base_cannot_be_damaged. Publish its value alongside the resolved stat.
            SetProtectionStats(c.Area, actor, active);
        }
        static void SetProtectionStats(GameArea area, uint actor, bool active)
        {
            area.Stats.Set(actor, global::Stat.BaseCannotBeDamaged, active ? 1 : 0);
            area.Stats.Set(actor, global::Stat.CannotBeDamaged, active ? 1 : 0);
        }
        public async Task Step(Player c, double now)
        {
            if (stopped || !CurrentGameWork || c.Paused) return;
            Protection(c, id, body);
            if (heart is not null) Protection(c, heartId, heart);
            foreach (var fx in visuals.Where(v => v.Until <= now).ToArray()) { visuals.Remove(fx); await AllRemoval(fx.Id); }
            patches.RemoveAll(p => p.Until <= now);
            await Ground(c, now);
            if (beamId != 0 && now >= beamUntil) await EndSignBeam();
            if (stage == 10)
            {
                foreach (var p in Present.Where(p => !rescued.Contains(p) && !p.Character.HasQuestFlag(Complete) && p.PlayerLife > 0 && Distance(p.Walk.Position(now), signAt) < ArenaRadius)) await Finish(c, p, now);
                return;
            }
            if (!initialized)
            {
                initialized = true;
                if (body.BossBarShown) CampaignBossHelpers.PublishBossBarProtection(c.Area, id, body, body.EntranceGrace);
                var sign = new Visual(c.TakeObjectId(), signAt, "Metadata/QuestObjects/Act5/SignOfPurity/SignOfPurity.ao", 3, double.PositiveInfinity);
                // One shared create: every client in the area is written it in the frame (one per player gave each N).
                signId = sign.Id; visuals.Add(sign); if (Present.FirstOrDefault() is { } any) await CreateFx(any, sign);
                if (stage == 0)
                {
                    body.EntranceGrace = true;
                    await All(id, InstanceProtocol.Teleport(id, anchor.X, anchor.Y, worldZ: InstanceProtocol.FollowTerrainZ), true);
                    body.Walk.Teleport(anchor.X, anchor.Y, now);
                    await CampaignBossHelpers.SetMonsterTransition(c, id, body, 2);
                    await Basic(c, Emerge, now, 7.333); deadline = now + 7.333;
                }
                else if (stage == 4) { await Expose(c, now); }
                else if (stage == 11) { await BeginEnrage(c, now); }
                else if (stage == 7) { await Basic(c, Emerge, now, 7); deadline = now + 7; }
                else if (stage == 6) deadline = now + 6;
            }
            if (stage == 0 && now >= deadline) { stage = 1; body.EntranceGrace = false; await ShowBar(); ready = now; }
            if (stage == 1 && body.LifePhases!.Begin(body.Life, body.MaxLife))
            {
                stage = 2; await Interrupt();
                await StartSignBeam(c, now);
                await Basic(c, 9115, now, 7.5); deadline = now + 7.5; return;
            }
            if (stage == 2 && now >= deadline)
            {
                if (!await Swap(c, Second, now)) { deadline = now + 2; return; }
                await Basic(c, Emerge, now, 6); stage = 3; ready = now + 6;
                Console.WriteLine("[Kitava A5] second combat form"); return;
            }
            if (stage == 3 && now >= ready && body.EntranceGrace) { body.EntranceGrace = false; await ShowBar(); }
            if (stage == 3 && !body.EntranceGrace && body.LifePhases!.Begin(body.Life, body.MaxLife))
            {
                if (body.LifePhases.Completed == 2) await BeginEnrage(c, now);
                else await Expose(c, now);
                return;
            }
            if (stage == 4 && now >= deadline)
            {
                if (!await EnsureHeart(c)) { deadline = now + 2; return; }
                heart!.EntranceGrace = false;
                stage = 5;
                await SpawnWave(c, now);
                Console.WriteLine($"[Kitava A5] heart exposed, interval {body.LifePhases!.Completed + 1}"); return;
            }
            if (stage == 5)
            {
                if (heart is null) { stage = 4; deadline = now + 2; return; }
                if (heart.LifePhases!.Begin(heart.Life, heart.MaxLife))
                {
                    heart.EntranceGrace = true; hits.Clear(); await RetireAdds(c);
                    await All(heartId, [InstanceProtocol.ActionStarted(heartId, heartAt.X, heartAt.Y, heartAt.X, heartAt.Y,
                        9115, heart.NextSequence(), CampaignBossHelpers.ActionActor(c).MonsterOrderFlags), InstanceProtocol.ActionEnded(heartId)]);
                    stage = 6; deadline = now + 6; await Basic(c, 5831, now, 6); return;
                }
                if (now >= nextAdds) await SpawnWave(c, now);
                return;
            }
            if (stage == 6 && now >= deadline)
            {
                if (heart is not null)
                {
                    CampaignBossHelpers.ClearInvulnerableOnUnload(c.Area, heartId, heart, BossForms.CannotBeDamagedBuff);
                    await CampaignBossHelpers.RetireMonsters(c, [heartId]);
                    heart = null;
                }
                body.LifePhases!.Finish(); stage = 3; ready = now + 1; body.EntranceGrace = false;
                await ShowBar(); Console.WriteLine("[Kitava A5] heart retracted; combat resumes"); return;
            }
            if (stage == 11 && now >= deadline)
            {
                if (!await Swap(c, Last, now)) { deadline = now + 2; return; }
                await Basic(c, Emerge, now, 7);
                stage = 7; deadline = now + 7; return;
            }
            if (stage == 7 && now >= deadline)
            {
                await Basic(c, DestroySign, now, 7.333, signId);
                // Dance already attaches chargeup_rig. The beam ends at 5333 ms, 1299 ms into the Sign explosion.
                stage = 8; deadline = now + 5.333 - 1.299;
                Console.WriteLine("[Kitava A5] enraged; destroying the Sign of Purity"); return;
            }
            if (stage == 8 && now >= deadline)
            {
                await All(signId, InstanceProtocol.AnimationUpdate(signId, 0, 1));
                for (int i = 0; i < visuals.Count; i++)
                    if (visuals[i].Id == signId) visuals[i] = visuals[i] with { Until = now + SignExplosionDuration };
                await Fx(c, signAt, Art + "SignOfPurity_destruction/SignOfPurity_destruction_rig.ao", 0, now + SignExplosionDuration);
                // Knock players down at buildupend (1299 ms, peak shockwave / screen shake) while the Sign's 3.333 s shatter finishes.
                stage = 9; deadline = now + SignExplosionPeak; return;
            }
            if (stage == 9 && now >= deadline)
            {
                stage = 10; c.Instance.SetState(Flag("Complete"));
                foreach (var p in Present.Where(p => !rescued.Contains(p) && p.PlayerLife > 0 && Distance(p.Walk.Position(now), signAt) < ArenaRadius)) await Finish(c, p, now);
                return;
            }
            if (stage is not (1 or 3)) return;
            if (portal is not null) await Darkness(c, portal, now);
            for (int i = 0; i < hits.Count;)
            {
                var hit = hits[i];
                if (hit.At > now) { i++; continue; }
                hits.RemoveAt(i);
                if (hit.Generation != body.ActionGeneration) continue;
                // A swipe can hit again as the hand passes. Each ring of X Blast shares one hit limit.
                if (hit.Effect is 6590 or 6594 or 6586 && hit.At >= nextPulse)
                {
                    nextPulse = hit.At + .2;
                    struckPlayers.Clear();
                    struckMinions.Clear();
                }
                foreach (var p in Present) await Damage(p, hit, now);
            }
            if (now < ready) return;
            var target = Present.FirstOrDefault(p => p.PlayerLife > 0 && !p.Paused && Awake(p)
                && Distance(p.Walk.Position(now), signAt) < ArenaRadius);
            if (target is null || InGracePeriod(target)) return;
            var aim = target.Walk.Position(now);
            int effect;
            if (stage == 3 && now >= nextDark) effect = portals++ % 2 == 0 ? 6619 : 6622;
            else if (stage == 3 && now >= nextSpecial) effect = 6586;
            else if (now >= nextDebris && Distance(aim, (anchor.X, anchor.Y)) >= 70) effect = throws++ % 2 == 0 ? 6636 : 6638;
            else if (now >= nextSwipe && slams > swipes && portal is null) effect = swipes++ % 2 == 0 ? 6590 : 6594;
            else
            {
                slams++;
                // Fists land at fixed sockets, even if the player dodges after the windup.
                effect = 6598;
                double nearest = double.MaxValue;
                for (int e = 6598; e <= 6604; e++)
                {
                    if (Game.SkillsFor(c).MonsterContact(body.Variety!.Id, Animation(e), 0)?.Point is not { } point) continue;
                    double distance = Distance(aim, ModelCell(point.X, point.Y));
                    if (distance < nearest) { effect = e; nearest = distance; }
                }
            }
            var skills = Game.SkillsFor(c);
            double cooldown = skills.CooldownMs(effect, skills.MaxLevelAt(effect, body.Level)) / 1000d;
            if (effect == 6586) nextSpecial = now + cooldown;
            if (effect is 6619 or 6622) nextDark = now + cooldown;
            if (effect is 6636 or 6638) nextDebris = now + cooldown;
            if (effect is 6590 or 6594) nextSwipe = now + cooldown;
            await Cast(target, effect, now);
        }
        async Task Interrupt()
        {
            body.EntranceGrace = true;
            hits.Clear();
            patches.Clear();
            portal = null;
            foreach (var p in Present) await Leaving(p);
            foreach (var fx in visuals.Where(f => f.Id != signId).ToArray())
            {
                visuals.Remove(fx);
                await AllRemoval(fx.Id);
            }
            await ShowBar();
        }
        async Task BeginEnrage(Player c, double now)
        {
            stage = 11;
            await Interrupt();
            await StartSignBeam(c, now);
            await Basic(c, 9115, now, 9.333);
            deadline = now + 9.333;
        }
        async Task StartSignBeam(Player c, double now)
        {
            beamUntil = now + 5;
            await All(signId, InstanceProtocol.AnimationUpdate(signId, 0, 0));
            var beam = new BeamEffectObject(anchor.X, anchor.Y, id, signAt.X * BeamEffectObject.WorldPerCell,
                signAt.Y * BeamEffectObject.WorldPerCell, signId, SignBeam, StartBone: "chest_jntBnd");
            beamId = c.TakeObjectId();
            await SendWorldCreate(c, beamId, () => InstanceEntities.CreateObject(beamId,
                InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()), wake: true);
        }
        async Task EndSignBeam()
        {
            await AllRemoval(beamId);
            beamId = 0;
            await All(signId, InstanceProtocol.AnimationUpdate(signId, 0, 3));
        }
        async Task<bool> EnsureHeart(Player c)
        {
            if (heart is not null && heartId != 0 && c.Area.Monsters.TryGetValue(heartId, out var current)
                && ReferenceEquals(current, heart) && !current.Dead && current.Life > 0)
            {
                heart.LifePhases ??= Phases(heart.Variety!);
                return true;
            }
            var v = Monsters.Find(Heart);
            if (v is not { Supported: true } || !v.Id.Equals(Heart, StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("[Kitava A5] missing Kitava's Heart variety");
                return false;
            }
            uint hid = await SpawnMonster(c, v, body.Level, MonsterRarity.Unique,
                heartAt.X, heartAt.Y, rotation: anchor.Angle, scripted: true, placement: MonsterPlacement.Established,
                owned: (_, m) => { m.Aggro = true; });
            if (hid == 0 || !c.Area.Monsters.TryGetValue(hid, out var spawned))
            {
                Console.WriteLine("[Kitava A5] could not create Kitava's Heart");
                return false;
            }
            heartId = hid; heart = spawned;
            heart.EntranceGrace = true;
            heart.LifePhases ??= Phases(heart.Variety!);
            if (body.LifePhases!.Completed > 0)
            {
                heart.Life = heart.MaxLife / 2;
                heart.LifePhases!.Begin(heart.Life, heart.MaxLife); heart.LifePhases.Finish();
                await All(heartId, InstanceProtocol.LifeUpdate(heartId, heart.Life));
            }
            return true;
        }
        async Task Expose(Player c, double now)
        {
            stage = 4;
            championSpawned = false;
            await Interrupt();
            if (!await EnsureHeart(c)) { deadline = now + 2; return; }
            // Kitava2 and KitavaHeart share the same phase2_beamhit clock. Land before accepting hits.
            heart!.EntranceGrace = true;
            heart.LifePhases ??= Phases(heart.Variety!);
            await StartSignBeam(c, now);
            await Basic(c, 5828, now, 5);
            await All(heartId, [InstanceProtocol.ActionStarted(heartId, heartAt.X, heartAt.Y, heartAt.X, heartAt.Y,
                Emerge, heart.NextSequence(), 0x0800, heartId), InstanceProtocol.ActionEnded(heartId)]);
            deadline = now + 5;
        }
        async Task SpawnWave(Player c, double now)
        {
            // The heart's guards are real monsters: their attacks and deaths use the ordinary monster rules.
            string[] types = ["Metadata/Monsters/RaisedSkeletons/KitavaSkeleton", "Metadata/Monster/KitavaDemon/KitavaDemon"];
            int remaining = 10 - adds.Count(a => c.Area.Monsters.TryGetValue(a, out var m) && !m.Dead && m.Rarity != MonsterRarity.Unique);
            bool second = body.LifePhases!.Completed == 1;
            bool summonGuards = !championSpawned;
            for (int i = 0; i < 6; i++)
            {
                bool champion = summonGuards && (i == 0 || second && i == 1);
                if (!champion && remaining <= 0) break;
                string type = champion ? Root + (i == 0 ? "KitavaMinionBoss1" : "KitavaMinionBoss2") : types[i % 2];
                double angle = i * Math.PI / 3;
                var at = (heartAt.X + (int)(Math.Cos(angle) * 22), heartAt.Y + (int)(Math.Sin(angle) * 22));
                if (await CampaignBossHelpers.SpawnAdd(c, type, body.Level, at, id, adds,
                    rarity: champion ? MonsterRarity.Unique : MonsterRarity.Normal) != 0)
                {
                    if (champion) championSpawned = true; else remaining--;
                }
            }
            nextAdds = now + 12;
        }
        async Task RetireAdds(Player c)
        {
            CampaignBossHelpers.IncludeGuardSummons(c.Area, adds);
            await CampaignBossHelpers.RetireMonsters(c, adds);
            adds.Clear();
        }
        async Task Finish(Player runner, Player p, double now)
        {
            if (!rescued.Add(p)) return;
            await Leaving(p);
            await SetQuestFlags(p, [Complete]);
            await ClearDock(p);
            var point = p.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == "Metadata/Terrain/Act5/Area8/Objects/LandingZone");
            if (point is null) return;
            var to = p.Layout.Near((point.X, point.Y));
            var targetArea = p.Area;
            var (fadeAt, lockDuration) = PickupTiming(p);
            bool Current() => !stopped && CurrentGameWork && !p.Closed && !p.LeavingArea && p.PlayerLife > 0 && ReferenceEquals(p.Area, targetArea);
            ushort channelSeq = 0;
            (int X, int Y)? dashLanding = null;
            if (p.ChannelSkill != 0)
            {
                channelSeq = p.ChannelSkillSequence;
                dashLanding = EndChannel(p, Math.Max(now, ProjectileWorldTime(p)));
            }
            (int X, int Y) at;
            using (ProjectileMutation(p))
            {
                now = Math.Max(now, ProjectileWorldTime(p));
                Interlocked.Increment(ref p.ActionCount);
                p.HeldMove = null;
                p.LockstepCastWindow = null;
                p.LockstepHold.Clear();
                p.LockstepSkill.Clear();
                p.LockstepChannelAimPending = false;
                p.LockstepUse = null;
                at = p.Walk.Cancel(now);
                p.Walk.BlockMovementUntil(now + lockDuration, now);
                p.LockstepBusyUntil = Math.Max(p.LockstepBusyUntil, now + lockDuration);
            }
            if (channelSeq != 0 && p.Connection.LockstepClient)
                await SendWorldRecord(p, p.Id, ChannelFinishedRecord(p, channelSeq, dashLanding),
                    $"[Kitava A5] 0x01ae channel 0x{channelSeq:x4} ended before SinPickup", still: Current);
            ushort sequence = p.Connection.LockstepClient ? NextLockstepSequence(p) : p.NextActionSequence();
            // SinPickup belongs to the player actor (Character.ot), including each party member in the arena.
            await SendWorldRecords(p, p.Id, () => [
                InstanceProtocol.ActionStarted(p.Id, at.X, at.Y, at.X, at.Y, SinPickup, sequence, SinPickupFlags),
                InstanceProtocol.ActionEnded(p.Id)], "[Kitava A5] SinPickup", still: Current);
            _ = AreaFrames.Start(async () =>
            {
                // Rebind output guard and update state to the rescued player so a departing runner cannot abort or freeze them.
                var sender = runner;
                if (!ContinueMonsterAction(ref sender, p)) return;
                try
                {
                    await AreaDelay(p, fadeAt);
                    if (!Current()) return;
                    lock (frozen)
                    {
                        if (stopped) return;
                        frozen.Add(p);
                    }
                    try
                    {
                        await Send(p, InstanceProtocol.FreezeActions(true), "0x00bb freeze actions for Kitava A5 Sin rescue");
                        await Send(p, InstanceProtocol.FadeMove(p.Id, to.X, to.Y, RescueFadeSeconds, fade: true, altClear: true),
                            $"0x00cb fade through Kitava A5 Sin rescue to ({to.X}, {to.Y}), {RescueFadeSeconds} s (altClear)");
                        await AreaDelay(p, RescueTeleportDelay);
                        if (!Current()) return;
                        using (ProjectileMutation(p))
                            p.Walk.Teleport(to.X, to.Y, ProjectileWorldTime(p));
                        await SendWorldRecord(p, p.Id, () => InstanceProtocol.Teleport(p.Id, to.X, to.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                            $"0x01b7 player through Kitava A5 Sin rescue to ({to.X}, {to.Y})", still: Current);
                        await AreaDelay(p, 0.05);
                    }
                    finally
                    {
                        try
                        {
                            Program.ProjectileOutputGuard.Value = null;
                            if (!p.Closed && !p.LeavingArea && ReferenceEquals(p.Area, targetArea))
                                await PlayerOf(p).Send(InstanceProtocol.FreezeActions(false),
                                    "0x00bb unfreeze actions after Kitava A5 Sin rescue");
                        }
                        finally
                        {
                            lock (frozen) frozen.Remove(p);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
            });
        }
        async Task Cast(Player c, int effect, double now)
        {
            var aim = c.Walk.Position(now);
            var attack = Attack(c, body.Variety!, body.Level, effect);
            ushort seq = body.NextSequence();
            var clip = Game.SkillsFor(c).MonsterContact(body.Variety!.Id, Animation(effect), seq);
            struckPlayers.Clear(); struckMinions.Clear();
            nextPulse = 0;
            int generation = ++body.ActionGeneration;
            body.SwingGeneration = null;
            body.BusyUntil = ready = now + attack.Seconds + .3;
            if (ServerTrace.Combat) Console.WriteLine($"[Kitava A5] {effect} {clip?.Animation} at {aim}, duration {attack.Seconds:F3}");
            await All(id, [InstanceProtocol.ActionStarted(id, anchor.X, anchor.Y, aim.X, aim.Y, attack.SkillId, seq, CampaignBossHelpers.ActionActor(c).MonsterOrderFlags),
                InstanceProtocol.ActionEnded(id)], true);
            if (clip is not { LengthMs: > 0, ContactFraction: double fraction }) return;
            double contact = now + attack.Seconds * fraction;
            if (effect == 6586)
            {
                // The native action draws the converging rings. Its contact marks the ground, not the final hit.
                // Three inward steps along both diagonals, then the larger centre. Timing and spacing
                // after contact are measured from the client effect, not additional action contacts.
                for (int wave = 0; wave < 3; wave++)
                {
                    int d = 25 - 5 * wave;
                    for (int dx = -d; dx <= d; dx += 2 * d)
                        for (int dy = -d; dy <= d; dy += 2 * d)
                            hits.Add(new(contact + wave * .5, generation, effect, (aim.X + dx, aim.Y + dy), 8));
                }
                const double convergence = 1.6;
                hits.Add(new(contact + convergence, generation, effect, aim, 22));
                body.BusyUntil = ready = Math.Max(ready, contact + convergence + .3);
                return;
            }
            if (clip.Point is not { } point) return;
            var impact = ModelCell(point.X, point.Y);
            if (effect is 6619 or 6622)
            {
                double duration = Stat(c, effect, body.Level, global::Stat.BaseSkillEffectDuration) / 1000d;
                double trail = Stat(c, effect, body.Level, global::Stat.BaseSecondarySkillEffectDuration) / 1000d;
                portal = new(impact, c.TakeObjectId(), contact, duration, trail, effect);
                return;
            }
            if (effect is 6636 or 6638 && attack.Projectile is { } projectile)
            {
                var shot = projectile with { Count = 1 };
                int index = 0;
                foreach (var (ms, position) in clip.Contacts ?? [])
                {
                    if (position is not { } hand) continue;
                    double release = (double)ms / clip.LengthMs;
                    var origin = ModelCell(hand.X, hand.Y);
                    var to = MonsterCombos.ComboMortarTarget((anchor.X, anchor.Y), origin, aim, 0, projectile.SpreadRadius, seq, id, index++);
                    var rock = attack with { Release = new(clip.Animation, release, hand, false) };
                    var party = new PartyShot();
                    foreach (var p in Present.Where(Awake))
                        LaunchPartyMonsterProjectile(p, id, body, rock, shot, generation, to, now + attack.Seconds * release,
                            seq, releasedFrom: origin, hideVisual: p != c, party: party);
                }
                return;
            }
            if (effect is 6590 or 6594)
            {
                foreach (var (ms, position) in clip.Contacts ?? [])
                    if (position is { } hand)
                        hits.Add(new(now + attack.Seconds * ms / clip.LengthMs, generation, effect, ModelCell(hand.X, hand.Y), 12));
                return;
            }
            hits.Add(new(contact, generation, effect, impact, 17));
            if (effect is 6603 or 6604) return; // The two outer slams have no shockwave.
            for (int i = 1; i <= 5; i++)
            {
                double scale = 1 + i * 8 / Math.Sqrt(point.X * point.X + point.Y * point.Y) * WorldUnits.PerCell;
                hits.Add(new(contact + i * .14, generation, effect, ModelCell(point.X * scale, point.Y * scale), 12 + i * 2));
            }
        }
        async Task Darkness(Player c, Portal g, double now)
        {
            if (now < g.Start) return;
            if (g.Emitted == 0)
            {
                var fx = new Visual(g.Id, g.At, DarkArt + "devourer_portal/devourer_portal_rig.ao", 2, g.Start + g.Duration + 1);
                visuals.Add(fx);
                await CreateFx(c, fx);
                patches.Add(new(g.At, g.Start, g.Start + g.Duration, 18, g.Effect));
                g.Emitted++;
            }
            if (now >= g.Start + g.Duration)
            {
                await All(g.Id, InstanceProtocol.AnimationUpdate(g.Id, 0, 0));
                portal = null;
                return;
            }
            if (now < g.Start + g.Emitted - .5) return;
            if (g.Emitted == 1) await All(g.Id, InstanceProtocol.AnimationUpdate(g.Id, 0, 1));
            // Fan out across the rooftop independently of player movement. Each segment expires behind the head.
            double angle = anchor.Angle + (g.Effect == 6619 ? 1 : -1) * ((g.Emitted * 3 % 7) * .35 - .65);
            g.Emitted++;
            const int steps = 10;
            const double travel = 1.5;
            (int X, int Y) to = g.At;
            for (int i = 1; i <= steps; i++)
            {
                to = (g.At.X + (int)Math.Round(Math.Sin(angle) * 7 * i), g.At.Y - (int)Math.Round(Math.Cos(angle) * 7 * i));
                double start = now + travel * i / steps;
                patches.Add(new(to, start, start + g.Trail, 6, g.Effect));
            }
            var head = new Visual(c.TakeObjectId(), g.At, DarkArt + "devourer/rig.ao", 1, now + travel);
            visuals.Add(head);
            await CreateFx(c, head);
            await All(head.Id, InstanceProtocol.MoveTo(head.Id, to.X, to.Y, (float)travel, InstanceProtocol.FollowTerrain));
        }
        (int X, int Y) ModelCell(double x, double y)
        {
            double cos = Math.Cos(anchor.Angle), sin = Math.Sin(anchor.Angle);
            return (anchor.X + (int)Math.Round((x * cos - y * sin) / WorldUnits.PerCell),
                anchor.Y + (int)Math.Round((x * sin + y * cos) / WorldUnits.PerCell));
        }
        async Task Damage(Player p, Hit hit, double now)
        {
            MonsterHitOutcome? outcome = null; var attack = Attack(p, body.Variety!, body.Level, hit.Effect);
            bool Inside((int X, int Y) at) => Distance(at, hit.Aim) <= hit.Radius;
            await SendWorldRecord(p, id, [], null, atGate: () =>
            {
                now = Math.Max(AreaTime(p), ProjectileWorldTime(p));
                if (stopped || !CurrentGameWork || stage is not (1 or 3) || p.Closed || p.LeavingArea || p.Paused || InGracePeriod(p)) return null;
                var ma = attack with { Damage = attack.Damage.Scale(Math.Max(0, 1 + Stat(p, hit.Effect, body.Level, global::Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions) / 100d)) };
                foreach (var g in p.Golems.All.Values.Concat(p.Reservations.Fighters.Values).Concat(p.Summons.Fighters.Values).ToArray())
                    if (!g.Monster.Dead && Inside(g.Monster.Walk.Position(now)) && struckMinions.Add((p, g.Id))) GolemTakeHitLocked(p, g, id, body, ma, now, area: true);
                if (p.PlayerLife == 0 || !Inside(p.Walk.Position(now)) || !struckPlayers.Add(p)) return null;
                outcome = CommitMonsterHitLocked(p, id, body, attack, now, p.Walk.Position(now), (anchor.X, anchor.Y), false, p.NextActionSequence(), areaHit: true);
                return outcome?.HitPacket;
            });
            if (outcome is not null) await PresentMonsterHit(p, id, outcome);
        }
        async Task Ground(Player c, double now)
        {
            if (now < lastGround + .25) return;
            double seconds = Math.Clamp(now - lastGround, 0, 1);
            lastGround = now;
            foreach (var p in Present)
            {
                var e = Exposures.GetValue(p, _ => new());
                var patch = p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p) && stage is 1 or 3
                    ? patches.FirstOrDefault(g => now >= g.From && Distance(g.At, p.Walk.Position(now)) <= g.Radius) : null;
                double dps = patch is null || p.Immune || PlayerImmunities(p).Contains(DamageType.Physical) ? 0
                    : Stat(c, patch.Effect, body.Level, global::Stat.BasePhysicalDamageToDealPerMinute) / 60d;
                p.Degens.Set(e, DamageType.Physical, dps); e.Dps = dps;
                if (stage is 1 or 3)
                    ApplyCampaignMinionGroundLocked(p, now, seconds, DamageType.Physical, RateAt, carry,
                        "Kitava devouring darkness damages minion");

                double RateAt((int X, int Y) at)
                {
                    var ground = patches.FirstOrDefault(h => now >= h.From && Distance(h.At, at) <= h.Radius);
                    if (ground is null) return 0;
                    double rate = Stat(c, ground.Effect, body.Level, global::Stat.BasePhysicalDamageToDealPerMinute) / 60d;
                    return rate * Math.Max(0, 1 + Stat(c, ground.Effect, body.Level,
                        global::Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions) / 100d);
                }
            }
            await Task.CompletedTask;
        }
        async Task Fx(Player c, (int X, int Y) at, string model, uint clip, double until)
        {
            var fx = new Visual(c.TakeObjectId(), at, model, clip, until); visuals.Add(fx);
            if (Present.FirstOrDefault() is { } p) await CreateFx(p, fx);
        }
        static async Task CreateFx(Player p, Visual fx)
        {
            var obj = new EffectObject(fx.At.X, fx.At.Y, fx.Model);
            await SendWorldCreate(p, fx.Id, () => InstanceEntities.CreateObject(fx.Id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), obj.Blob()));
            await SendWorldRecord(p, fx.Id, () => InstanceProtocol.EnterWakeZone(fx.Id));
            await SendWorldRecord(p, fx.Id, () => InstanceProtocol.AnimationUpdate(fx.Id, 0, fx.Clip, 1));
        }
        public void Stop()
        {
            Player[] stillFrozen;
            lock (frozen)
            {
                stopped = true;
                stillFrozen = frozen.Count > 0 ? [.. frozen] : [];
                frozen.Clear();
            }
            if (stillFrozen.Length > 0)
            {
                void ReleaseFrozen(GameArea unloadArea)
                {
                    var previousGuard = Program.ProjectileOutputGuard.Value;
                    Program.ProjectileOutputGuard.Value = null;
                    try
                    {
                        foreach (var member in stillFrozen)
                            if (!member.Closed && !member.LeavingArea && ReferenceEquals(member.Area, unloadArea))
                                _ = PlayerOf(member).Send(InstanceProtocol.FreezeActions(false),
                                    "0x00bb unfreeze actions on Kitava A5 unload");
                    }
                    finally { Program.ProjectileOutputGuard.Value = previousGuard; }
                }
                if (area.Driven && !area.Owned) area.Defer(ReleaseFrozen);
                else ReleaseFrozen(area);
            }
            foreach (var p in Present.ToArray()) _ = Leaving(p);
            // The effects go once, for every client (the area's records).
            if (Present.FirstOrDefault() is { } any)
            {
                CampaignBossHelpers.ClearInvulnerableOnUnload(any.Area, id, body, BossForms.CannotBeDamagedBuff);
                SetProtectionStats(any.Area, id, false);
                CampaignBossHelpers.ClearBossBarProtection(any.Area, id);
                if (heart is not null)
                {
                    CampaignBossHelpers.ClearInvulnerableOnUnload(any.Area, heartId, heart, BossForms.CannotBeDamagedBuff);
                    SetProtectionStats(any.Area, heartId, false);
                }
                if (beamId != 0) _ = SendWorldRemoval(any, beamId);
                foreach (var fx in visuals) _ = SendWorldRemoval(any, fx.Id);
            }
        }
        static double Distance((int X, int Y) a, (int X, int Y) b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
        internal static double LineDistance((int X, int Y) p, (int X, int Y) a, (int X, int Y) b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, length = dx * dx + dy * dy;
            double t = length == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / length, 0, 1);
            return Math.Sqrt(Math.Pow(p.X - a.X - t * dx, 2) + Math.Pow(p.Y - a.Y - t * dy, 2));
        }
    }
}
