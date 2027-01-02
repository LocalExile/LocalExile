using System.Globalization;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using static CampaignBossHelpers;
using static Game;
using static Program;

/// <summary>
/// Act 4 — King Kaom (<c>1_4_4_3</c> Kaom's Stronghold), Daresso's Dream (<c>1_4_5_1</c> Pit enclosures), and The Grand
/// Arena (<c>1_4_5_2</c> Gladiator Trio + Daresso, King of Swords) encounter controllers.
/// </summary>
public static class DaressoKaomEncounters
{
    public const string KaomsStronghold = "1_4_4_3";
    public const string DaressosDream = "1_4_5_1";
    public const string GrandArena = "1_4_5_2";
    internal const string Colosseum = "MapWorldsColosseum";
    internal const string AtlasColosseum = "MapAtlasColosseum";
    const string MapDaresso = "Metadata/Monsters/Daresso/DaressoMapBoss";
    const string Part2 = "Metadata/Monsters/Daresso/Daresso_Part2.ao";
    const string Part3 = "Metadata/Monsters/Daresso/Daresso_Part3.ao";

    public const string KaomBoss = "Metadata/Monsters/Kaom/KaomBoss";
    public const string KaomSkull = "Metadata/Monsters/SummonedSkull/SummonedSkullKaom";
    public const string KaomArcher = "Metadata/Monsters/KaomWarrior/KaomArcher";
    public const string KaomFireAdd = "Metadata/Monsters/KaomWarrior/KaomArcherEmerge";
    public const string KaomVolcanoDaemon = "Metadata/Monsters/Daemon/KaomVolcanoMortar";

    public const string DaressoBoss = "Metadata/Monsters/Daresso/DaressoBoss";
    public const string DaressoClone = "Metadata/Monsters/Daresso/DaressoClone";
    public const string GladiatorSword = "Metadata/Monsters/Gladiator/GladiatorSword";
    public const string GladiatorShield = "Metadata/Monsters/Gladiator/GladiatorSwordShield";
    public const string GladiatorLion = "Metadata/Monsters/Lion/LionColosseum";
    const string Cassius = "Metadata/Monsters/GladiatorBosses/GladiatorBossElite";
    const int CassiusSharedEnduranceMod = 10494; // GladiatorBossEliteSharingEnduranceCharges

    public static readonly string[] GladiatorTrio =
    [
        "Metadata/Monsters/GladiatorBosses/GladiatorBossSupport",
        "Metadata/Monsters/GladiatorBosses/GladiatorBossLeader",
        Cassius,
    ];

    internal static IReadOnlyList<int> SelectGladiatorMods(string areaId, MonsterCatalog.Variety variety, IReadOnlyList<int> active)
    {
        if (areaId == GrandArena && variety.Id == Cassius && variety.AlternateSpeciesMods.Contains(CassiusSharedEnduranceMod)
            && !active.Contains(CassiusSharedEnduranceMod))
            return [.. active, CassiusSharedEnduranceMod];
        return active;
    }

    const ushort DaressoEnrageBuff = 376; // daresso_enrage
    const string EnrageStatsKey = "daresso_enrage_cycle";
    const string IcePrisonType = "Metadata/Effects/Spells/monsters_effects/act4/daresso/clone/ice/IcePrison";
    const string DaressoSwordTrapType = "Metadata/Monsters/Daemon/DaressoSwordTrap";

    const string VolcanoChargeArt = "Metadata/Effects/Spells/monsters_effects/act4/Kaom/volcano/chargeup.ao";
    const string VolcanoImpactArt = "Metadata/Effects/Spells/monsters_effects/act4/Kaom/volcano/volcanicimpact.ao";
    const string LavaPoolArt = "Metadata/Effects/Spells/monsters_effects/act4/Kaom/volcano/loop_lavapool.ao";
    internal const string SwordTornadoArt = "Metadata/Effects/Spells/monsters_effects/act4/Daresso/sword_ground/swordtornado_02/swordtornado.ao";
    const string DaressoReaveArt = "Metadata/Effects/Spells/monsters_effects/act4/Daresso/reave/daressoreave.ao";

    const string KaomWavesKey = "DaressoKaom/KaomWaves";
    const string GladiatorTrioStateKey = "DaressoKaom/GladiatorTrio";
    const string DaressoDefeatedStateKey = "DaressoKaom/DaressoDefeated";
    const string PitGateType = "Metadata/Terrain/Mountain/Arena/Pit/Objects/PitGate";
    const string PitGateTransitionType = "Metadata/Terrain/Mountain/Arena/Pit/Objects/PitGateTransition";
    const string PitSpawnerType = "Metadata/Terrain/Mountain/Arena/Pit/Objects/PitSpawner";
    const string ColosseumDoorsType = "Metadata/Terrain/Mountain/Arena/Colosseum/Objects/ColosseumDoubleDoors";
    const string ColosseumDaressoDoorType = "Metadata/Terrain/Mountain/Arena/Colosseum/Objects/ColosseumDoubleDoorsDaresso";

    // Verified from game-files.zip .ot definitions:
    // PitGate.ot: state 1 = open, state 2 = closed (on_transition closes, on_untransition opens).
    // PitGateTransition.ot: state 1 = hidden/untargetable, state 2 = the clickable "Arena" portal outside the gate.
    // ColosseumDoubleDoors*.ot: state 1 = closed, state 2 = open.
    const byte PitGateLockedState = 2, PitGateUnlockedState = 1, PitGateFinalLockedState = 0x82;
    const byte ColosseumDoorLockedState = 1, ColosseumDoorUnlockedState = 2;

    static readonly IReadOnlyDictionary<uint, int> DaressoEnrageStats = new Dictionary<uint, int>
    {
        [Stat.AttackSpeedPlusPct] = 45,
        [Stat.BaseMovementVelocityPlusPct] = 35,
        [Stat.PhysicalDamagePlusPct] = 25,
    };

    static readonly RuleTable<InstanceState, KaomFight> KaomFights = new();
    static readonly RuleTable<InstanceState, DreamPits> Pits = new();
    static readonly RuleTable<InstanceState, GrandArenaFight> ArenaFights = new();
    static readonly RuleTable<Player, ArenaHazards.Exposure> GroundExposures = new();

    static bool TraceEnabled => Environment.GetEnvironmentVariable("CAMPAIGN_TRACE") == "1";

    // daresso_mapboss.ot preloads both models. The swap order is known, the life thirds are provisional.
    // Keep the latest model in the shared create so a returning viewer sees it without replaying earlier swaps.
    internal static async Task TickColosseum(Player player)
    {
        if (!CurrentGameWork || !player.Connection.PlayerSent || player.Closed || player.LeavingArea || player.Paused
            || !IsMonsterRunner(player)) return;
        var origins = player.Instance.World.MonsterOrigins;
        List<(uint Id, string Model)>? swaps = null;
        foreach (var (id, boss) in player.Area.Monsters)
        {
            if (boss.Variety?.Id != MapDaresso || boss.Dead || boss.Asleep || boss.Life == 0
                || !origins.TryGetValue(id, out var origin)) continue;
            ulong life = 3UL * boss.Life;
            string? model = origin.Object.AnimatedObject switch
            {
                Part3 => null,
                Part2 => life <= boss.MaxLife ? Part3 : null,
                _ => life <= boss.MaxLife ? Part3 : life <= 2UL * boss.MaxLife ? Part2 : null,
            };
            if (model is null) continue;
            origins[id] = origin with { Object = origin.Object with { AnimatedObject = model } };
            (swaps ??= []).Add((id, model));
        }
        if (swaps is null) return;
        foreach (var (id, model) in swaps)
            await SendWorldRecord(player, id, InstanceProtocol.AnimatedSwapPath(id, model), null);
    }


    static string ArenaPropSceneKey(string type, int x, int y) => $"DaressoKaomProp/{type}:{x},{y}";

    static async Task<uint> SpawnArenaQuestObject(Player runner, string type, GlyphQuest.Placement at, byte state, byte interactionFlags = 0)
    {
        if (QuestObjectTypes.Find(type) is not { } info || !QuestObject.CanSerialize(info.Components)) return 0;
        string key = ArenaPropSceneKey(type, at.X, at.Y);
        var scenes = runner.Instance.World.SceneObjects;
        if (scenes.TryGetValue(key, out var existing) && existing.Id != 0
            && string.Equals(existing.Type, type, StringComparison.Ordinal))
        {
            if (existing.Object.TransitionState != state)
                await SetArenaQuestObject(runner, existing.Id, type, state, "reload sync");
            return existing.Id;
        }
        string? model = info.OwnModel ? null : (string.IsNullOrEmpty(at.Model) ? info.Model : at.Model);
        uint id = runner.Instance.World.TakeObjectId();
        var obj = new QuestObject(at.X, at.Y, info.Components, at.Rotation, at.Z, model, TransitionState: state)
        {
            InteractionFlags = interactionFlags,
        };
        var blob = obj.Blob();
        if (!await SendWorldCreate(runner, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), blob),
            $"0x02bb {type.Split('/')[^1]} 0x{id:x} state={state} at ({at.X}, {at.Y})", wake: true, awaitBirth: false))
            return 0;
        scenes[key] = (id, type, obj);
        return id;
    }

    static async Task<uint> SpawnArenaQuestObjectAt(Player runner, string type, int x, int y, byte state, float rotation = 0)
    {
        if (QuestObjectTypes.Find(type) is not { } info || !QuestObject.CanSerialize(info.Components)) return 0;
        string? model = info.OwnModel ? null : info.Model;
        uint id = runner.Instance.World.TakeObjectId();
        var blob = new QuestObject(x, y, info.Components, rotation, null, model, TransitionState: state).Blob();
        return await SendWorldCreate(runner, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(type), blob),
            $"0x02bb {type.Split('/')[^1]} 0x{id:x} state={state} at ({x}, {y})", wake: true, awaitBirth: false) ? id : 0;
    }

    static async Task<bool> SetArenaQuestObject(Player runner, uint id, string type, byte state, string? why = null)
    {
        if (id == 0 || QuestObjectTypes.Find(type) is not { } info) return false;
        int idx = QuestObject.TransitionableIndex(info.Components);
        if (idx < 0) return false;
        var bytes = InstanceEntities.TransitionableUpdate(id, (byte)idx, state);
        // The runner may be in another instance by the time the send returns.
        var scenes = runner.Instance.World.SceneObjects;
        if (!await SendWorldRecord(runner, id, () => bytes,
            $"0x02bc {type.Split('/')[^1]} 0x{id:x} Transitionable → {state} ({why})"))
            return false;
        foreach (var (key, entry) in scenes)
        {
            if (entry.Id != id) continue;
            scenes[key] = (entry.Id, entry.Type, entry.Object with { TransitionState = state });
            break;
        }
        return true;
    }

    public static async Task Tick(Player player)
    {
        if (!CurrentGameWork || !player.Connection.PlayerSent || player.Closed || player.LeavingArea || player.Paused)
            return;
        string area = player.Layout.Id;
        if (area == KaomsStronghold) await TickKaom(player);
        else if (area == DaressosDream) await TickPits(player);
        else if (area == GrandArena) await TickGrandArena(player);
    }

    public static void OnKill(KillContext kill)
    {
        if (kill.Player.Layout.Id != GrandArena || kill.Player.Instance is not { } instance) return;
        if (string.Equals(kill.VarietyId, DaressoBoss, StringComparison.Ordinal))
        {
            var daressoFight = ArenaFights.GetValue(instance, _ => new GrandArenaFight(instance, kill.Player.Area, kill.Player.Seed));
            daressoFight.RecordDaressoKill();
            return;
        }
        if (!GladiatorTrio.Contains(kill.VarietyId)) return;
        var fight = ArenaFights.GetValue(instance, _ => new GrandArenaFight(instance, kill.Player.Area, kill.Player.Seed));
        fight.RecordTrioKill(kill.VarietyId, kill.Monster);
    }

    public static Task Leaving(Player player)
    {
        if (GroundExposures.TryGetValue(player, out var exp))
            exp.Last = double.NaN;
        if (player.Layout.Id == DaressosDream && Pits.TryGetValue(player.Instance, out var pit))
            ReleaseGatesForPlayer(player, pit.AllGates);
        if (player.Layout.Id == GrandArena && ArenaFights.TryGetValue(player.Instance, out var arena))
            ReleaseGatesForPlayer(player, arena.AllGates);
        return Task.CompletedTask;
    }

    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var p in KaomFights) p.Value.StopAndClear();
            foreach (var p in Pits) p.Value.Stop();
            foreach (var p in ArenaFights) p.Value.StopAndClear(p.Key);
            foreach (var p in GroundExposures) p.Value.Last = double.NaN;
            ReleaseAllGatesOnUnload();
        }
    }

    static void ResetGroundExposures(Player runner)
    {
        foreach (var p in ActivePlayers(runner))
            if (GroundExposures.TryGetValue(p, out var exp))
                exp.Last = double.NaN;
    }

    // ---- King Kaom (1_4_4_3) ----

    static async Task TickKaom(Player player)
    {
        if (!KaomFights.TryGetValue(player.Instance, out var fight))
        {
            bool hasKaom = player.Area.Monsters.Values.Any(m => m.Hostile && m.Variety?.Id == KaomBoss);
            if (!hasKaom) return;
            fight = KaomFights.GetValue(player.Instance, _ => new KaomFight(player.Area, player.Seed));
        }
        await fight.Gate.WaitAsync();
        try
        {
            if (IsMonsterRunner(player))
                await fight.Step(player, AreaTime(player));
        }
        finally { fight.Gate.Release(); }
    }

    sealed record LavaZone((int X, int Y) At, double Ends, double Radius);
    sealed record EruptionImpact(double At, (int X, int Y) Spot, double Radius);

    sealed class KaomFight
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        readonly GameArea area;
        readonly List<TimedEffect> effects = [];
        readonly List<LavaZone> lava = [];
        readonly List<EruptionImpact> impacts = [];
        readonly HashSet<uint> adds = [];
        static readonly int[] WaveThresholds = [75, 50, 25];
        // The data gives 10, 13 or 16; this only bounds a broken row, where no spawner count limits the wave.
        const int MaxSkullsPerWave = 32;

        readonly List<(int X, int Y)> volcanoes;
        readonly List<(int X, int Y)> archerSpawners;
        readonly List<GlyphQuest.Placement> volcanoPlacements = [];
        readonly List<GlyphQuest.Placement> skullSpawnerPlacements = [];
        readonly List<uint> volcanoObjects = [];
        readonly List<(uint Id, string Type, (int X, int Y) At)> skullSpawnerObjects = [];
        readonly List<(uint Id, string Type, double At)> closingScriptObjects = [];
        // Arena props still to be made; Index is the prop's place in its object list.
        readonly List<(bool Volcano, int Index, string Type, GlyphQuest.Placement At)> unraised = [];
        bool introTransitioned;

        bool initialized, cleaned, stopped;
        int wavesTriggered;
        double nextEruptionAt;

        public KaomFight(GameArea area, uint seed)
        {
            this.area = area;
            var placements = LoadAreaPlacements(KaomsStronghold, seed);
            volcanoPlacements.AddRange(placements.Of("Metadata/Monsters/Kaom/Volcano/kaom_volcano"));
            volcanoes = [.. volcanoPlacements.Select(p => (p.X, p.Y))];
            archerSpawners = [.. placements.Of("Metadata/Terrain/Mountain/Plateau/Objects/KaomBossArcherSpawner").Select(p => (p.X, p.Y))];
            skullSpawnerPlacements.AddRange(placements.Of("Metadata/Terrain/Mountain/Plateau/Objects/KaomBossSkullSpawnerLow"));
            skullSpawnerPlacements.AddRange(placements.Of("Metadata/Terrain/Mountain/Plateau/Objects/KaomBossSkullSpawnerMedium"));
            skullSpawnerPlacements.AddRange(placements.Of("Metadata/Terrain/Mountain/Plateau/Objects/KaomBossSkullSpawnerHigh"));
        }

        public void StopAndClear()
        {
            stopped = true;
            foreach (var fx in effects)
                area.Delta.RemoveSharedObject(fx.Id, InstanceProtocol.RemoveObject(fx.Id));
            effects.Clear();
        }

        // Whether this runner may still act for the fight: Step and the waves ask again after an await, before the
        // runner drives more. Cleanup does not: it latches `cleaned` first and runs once, so it goes to its end.
        bool Drives(Player runner) => !stopped && CurrentGameWork && !runner.Closed && !runner.LeavingArea
            && !runner.RageRetired && ReferenceEquals(runner.Area, area);

        // One closing time per object: opening it again moves that time.
        void CloseLater(uint id, string type, double at)
        {
            int k = closingScriptObjects.FindIndex(c => c.Id == id);
            if (k < 0) closingScriptObjects.Add((id, type, at));
            else closingScriptObjects[k] = (id, type, at);
        }

        // One member's throw must not cost the rest of a list their turn: logged, and false.
        static async Task<bool> Isolate(string what, Func<Task> send)
        {
            try
            {
                await send();
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[gateway] Kaom {what} failed: {ex}");
                return false;
            }
        }

        public async Task Step(Player runner, double now)
        {
            // A runner who left while waiting for the gate would find no Kaom in their new area and clean up.
            if (!Drives(runner) || runner.Paused) return;
            var instance = runner.Instance;
            await ExpireEffects(runner, effects, now);
            for (int i = closingScriptObjects.Count - 1; i >= 0; i--)
            {
                var (oid, otype, closeAt) = closingScriptObjects[i];
                if (now < closeAt || !Drives(runner)) continue;
                // An accepted close is done and one whose send threw is dropped, not retried. A refused one stays, so
                // the next runner still closes it.
                bool sent = await Isolate($"close of 0x{oid:x}", async () =>
                {
                    if (await SetArenaQuestObject(runner, oid, otype, 1, "volcano/skull spawner idle"))
                        closingScriptObjects.RemoveAt(i);
                });
                if (!sent) closingScriptObjects.RemoveAt(i);
            }
            lava.RemoveAll(z => now >= z.Ends);
            if (!Drives(runner)) return;

            var entry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == KaomBoss);
            if (entry.Value is not { } boss || !Alive(boss))
            {
                if (initialized && !cleaned) await Cleanup(runner);
                return;
            }
            uint bossId = entry.Key;

            var pos = boss.Walk.Position(now);
            if (!initialized)
            {
                nextEruptionAt = 0;
                // The waves already sent stay sent when a reload starts the fight's state over.
                if (instance.ContentState.TryGetValue(KaomWavesKey, out string? sent)
                    && int.TryParse(sent, NumberStyles.Integer, CultureInfo.InvariantCulture, out int waves))
                    wavesTriggered = Math.Clamp(waves, 0, WaveThresholds.Length);
                if (volcanoes.Count == 0)
                    for (int i = 0; i < 3; i++) volcanoes.Add(RingSpot(runner, pos, i * (Math.Tau / 3.0), 26));
                // Every prop has its entry from the start, at id 0 until made: a spawner without an object still gives
                // its skull, at its place.
                for (int i = 0; i < volcanoPlacements.Count; i++)
                {
                    volcanoObjects.Add(0);
                    unraised.Add((true, i, "Metadata/Monsters/Kaom/Volcano/kaom_volcano", volcanoPlacements[i]));
                }
                foreach (var sp in skullSpawnerPlacements)
                {
                    unraised.Add((false, skullSpawnerObjects.Count, sp.Type, sp));
                    skullSpawnerObjects.Add((0, sp.Type, (sp.X, sp.Y)));
                }
                initialized = true;
                // The boss's living adds from before a reload leave with it too.
                foreach (var (id, monster) in area.Monsters)
                    if (monster.SummonerId == bossId) adds.Add(id);
                if (TraceEnabled)
                    Console.WriteLine($"[gateway] Kaom controller active for 0x{bossId:x} ({volcanoes.Count} volcanoes, {skullSpawnerObjects.Count} skull spawners)");
            }
            // Only a prop cut off by its runner leaving is tried again. One refused, or whose send threw, stays at 0:
            // no retry, so no log every tick and no second copy.
            foreach (var prop in unraised.ToArray())
            {
                bool sent = await Isolate($"prop {prop.Type} at ({prop.At.X}, {prop.At.Y})", async () =>
                {
                    uint oid = await SpawnArenaQuestObject(runner, prop.Type, prop.At, 1);
                    if (oid == 0 && !Drives(runner)) return;
                    if (prop.Volcano) volcanoObjects[prop.Index] = oid;
                    else skullSpawnerObjects[prop.Index] = (oid, prop.Type, skullSpawnerObjects[prop.Index].At);
                    unraised.Remove(prop);
                });
                if (!sent) unraised.Remove(prop);
                if (!Drives(runner)) return;
            }
            // Prefight dialogue plays on aggro/approach, not at area entry.
            bool playerNear = ActivePlayers(runner).Any(p => p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p)
                && Distance(p.Walk.Position(now), pos) <= 125);
            if (!introTransitioned && Alive(boss) && (boss.Aggro || playerNear))
            {
                if (await SetMonsterTransition(runner, bossId, boss, 2, "[Kaom] KaomBoss Transitionable → 2 (aggro)"))
                    introTransitioned = true;
            }

            while (wavesTriggered < WaveThresholds.Length && Alive(boss) && Drives(runner)
                && (ulong)boss.Life * 100 <= (ulong)Math.Max(1u, boss.MaxLife) * (ulong)WaveThresholds[wavesTriggered])
                if (!await SpawnKaomWave(runner, instance, bossId, boss, pos)) break;
            // A runner who left during a wave drives nothing more here.
            if (!Drives(runner)) return;

            for (int i = impacts.Count - 1; i >= 0; i--)
            {
                var imp = impacts[i];
                if (now < imp.At) continue;
                // One not yet taken waits for the next runner.
                if (!Drives(runner)) return;
                impacts.RemoveAt(i);
                // A taken impact hits whoever stayed, even if its runner leaves during the sends.
                // A throw from the art costs nobody the hit.
                await Isolate("impact art", () =>
                    SpawnTimedEffect(runner, effects, imp.Spot, VolcanoImpactArt, now + 1.1, scale: 1.1f));
                // No burn without its pool drawn.
                if (Drives(runner))
                    await Isolate("lava pool", async () =>
                    {
                        if (await SpawnTimedEffect(runner, effects, imp.Spot, LavaPoolArt, now + 7.0, scale: 1.0f) != 0)
                            lava.Add(new(imp.Spot, now + 7.0, 9.5));
                    });
                var atk = ElementalSpellAttack(boss, DamageType.Fire, 1.35, imp.Radius);
                foreach (var p in instance.PlayersSnapshot)
                {
                    if (!ReferenceEquals(p.Instance, instance) || p.Closed || p.LeavingArea
                        || !p.Connection.PlayerSent || p.PlayerLife == 0 || p.Paused || InGracePeriod(p)) continue;
                    await Isolate($"impact on {p.Id}", () => ArenaHazards.Hit(p, bossId, boss, atk,
                        at => Distance(at, imp.Spot) <= imp.Radius, () => !stopped && Alive(boss)));
                }
                if (!Drives(runner)) return;
            }

            if (lava.Count > 0)
            {
                var (min, max) = Monsters.BaseDamage(boss.Variety!, boss.Level) ?? (25, 35);
                double burnDps = (min + max) * 0.45;
                foreach (var p in instance.PlayersSnapshot)
                {
                    if (!ReferenceEquals(p.Instance, instance) || p.Closed || p.LeavingArea
                        || !p.Connection.PlayerSent || p.PlayerLife == 0 || p.Paused || InGracePeriod(p)) continue;
                    var exp = GroundExposures.GetValue(p, _ => new());
                    // Isolate's handling, inline: this runs for every player on every tick.
                    try
                    {
                        await ArenaHazards.Ground(p, exp, now, (at, _) =>
                            lava.Any(z => Distance(at, z.At) <= z.Radius)
                                ? DamagePacket.Of(DamageType.Fire, burnDps, burnDps)
                                : DamagePacket.Empty,
                            () => !stopped && Alive(boss));
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"[gateway] Kaom lava burn on {p.Id} failed: {ex}");
                    }
                }
            }
            else
            {
                ResetGroundExposures(runner);
            }

            if (!Drives(runner)) return;
            var target = NearestLivingTarget(runner, pos, now, maxRange: 125, awakeId: bossId);
            if (target is null)
            {
                ResetGroundExposures(runner);
                return;
            }

            if (nextEruptionAt == 0) nextEruptionAt = now + 6;
            if (now >= nextEruptionAt)
            {
                nextEruptionAt = now + 10;
                var rng = AreaRng(runner);
                int vIdx = rng.Next(volcanoes.Count);
                var vSpot = volcanoes[vIdx];
                // Scheduled before the sends: a runner who leaves during one does not cancel the eruption.
                // The scripted impacts/lava own the eruption damage and visuals; spawning KaomVolcanoMortar as
                // well duplicated its granted-effect 5039 mortar/lava.
                var aim = target.Walk.Position(now);
                for (int i = 0; i < 3; i++)
                {
                    var drop = RingSpot(runner, aim, rng.NextDouble() * Math.Tau, 4 + i * 7);
                    impacts.Add(new(now + 1.5 + i * 0.35, drop, 11));
                }
                if (vIdx < volcanoObjects.Count && volcanoObjects[vIdx] != 0)
                {
                    uint vid = volcanoObjects[vIdx];
                    // Scheduled first: a send that throws may still have opened the volcano.
                    CloseLater(vid, "Metadata/Monsters/Kaom/Volcano/kaom_volcano", now + 3.0);
                    await Isolate("eruption", () => SetArenaQuestObject(runner, vid,
                        "Metadata/Monsters/Kaom/Volcano/kaom_volcano", 2, "eruption"));
                    if (!Drives(runner)) return;
                }
                await Isolate("charge art", () =>
                    SpawnTimedEffect(runner, effects, vSpot, VolcanoChargeArt, now + 2.0, scale: 1.2f));
            }
        }

        /// <summary>Sends the next wave; false when no monster got in because its runner left, the fight ended or a
        /// spawn threw, so it is still to be sent.</summary>
        async Task<bool> SpawnKaomWave(Player runner, InstanceState instance, uint bossId, SpawnedMonster boss,
            (int X, int Y) center)
        {
            // A wave stops where its runner leaves or the fight ends.
            bool WaveOwned() => !cleaned && Drives(runner) && Alive(boss);
            if (!WaveOwned()) return false;
            // Counted with its first monster: a wave cut short after that is not topped up, so none spawns twice. One
            // that ran to its end with no monster and no throw counts too, or it would be tried again every tick.
            bool counted = false, threw = false;
            void Count()
            {
                if (counted) return;
                counted = true;
                wavesTriggered++;
                instance.ContentState[KaomWavesKey] = wavesTriggered.ToString(CultureInfo.InvariantCulture);
            }
            async Task Add(string variety, (int X, int Y) at)
            {
                // Counted on admission: a send that throws afterwards still leaves the monster in the area.
                if (!await Isolate($"wave spawn of {variety}", () => SpawnAdd(runner, variety, boss.Level, at, bossId,
                    adds, friendly: false, entranceGrace: false, MonsterRarity.Normal, WaveOwned, unrisen: null,
                    scripted: false, onAdmitted: _ => Count())))
                    threw = true;
            }
            bool Cut()
            {
                if (WaveOwned()) return false;
                if (TraceEnabled)
                    Console.WriteLine($"[gateway] Kaom wave cut short, {wavesTriggered}/3 sent");
                return true;
            }
            var rng = AreaRng(runner);
            // TriggerKaomSkullSpawners: kaom_number_of_spawners_triggered (by the skill's level) of the arena's skull
            // spawners let their skull out of the wall. A spawner object (KaomBossSkullSpawner*.ot) is one wall skull,
            // hidden on its transition, so each gives one monster. The life thresholds are unchanged.
            var catalog = global::Game.SkillsFor(runner);
            int effect = catalog.EffectRow("TriggerKaomSkullSpawners");
            int count = effect < 0 ? 0 : Math.Clamp(global::Game.GolemData.Skill(catalog, effect, boss.Level).Stats
                .GetValueOrDefault(Stat.KaomNumberOfSpawnersTriggered), 0, MaxSkullsPerWave);
            // Spawners still open (an earlier wave's) come last: they are picked again only when no shut one is left.
            bool[] open = [.. skullSpawnerObjects.Select(s => closingScriptObjects.Any(c => c.Id == s.Id))];
            foreach (int i in PickSpawners(open, count, rng))
            {
                if (Cut()) return counted;
                var (oid, otype, spot) = skullSpawnerObjects[i];
                // Read before the send: an opened spawner must still close when the runner leaves during it.
                double closeAt = AreaTime(runner) + 2.0;
                // A spawner that cannot be opened still gives its skull.
                bool refused = false;
                await Isolate($"open of 0x{oid:x}", async () =>
                    refused = !await SetArenaQuestObject(runner, oid, otype, 2, "summoning skull"));
                // Closed later also after a throw: the send may still have opened it.
                if (!refused) CloseLater(oid, otype, closeAt);
                if (Cut()) return counted;
                await Add(KaomSkull, spot);
            }
            if (skullSpawnerObjects.Count == 0)
                for (int i = 0; i < count; i++)
                {
                    if (Cut()) return counted;
                    await Add(KaomSkull, RingSpot(runner, center, rng.NextDouble() * Math.Tau, 24));
                }
            // Each wave also brings an archer and a fire add.
            if (Cut()) return counted;
            var aSpot = archerSpawners.Count > 0
                ? archerSpawners[rng.Next(archerSpawners.Count)]
                : RingSpot(runner, center, rng.NextDouble() * Math.Tau, 28);
            await Add(KaomArcher, aSpot);
            if (Cut()) return counted;
            await Add(KaomFireAdd, RingSpot(runner, center, rng.NextDouble() * Math.Tau, 20));
            if (WaveOwned() && !threw) Count();
            if (TraceEnabled)
                Console.WriteLine($"[gateway] Kaom wave {wavesTriggered}/3 spawned");
            return counted;
        }

        /// <summary><paramref name="count"/> different spawners, the shut ones before the open ones, each as likely as
        /// the others of its kind.</summary>
        static IEnumerable<int> PickSpawners(bool[] open, int count, Random rng) =>
            Enumerable.Range(0, open.Length).OrderBy(i => open[i]).ThenBy(_ => rng.Next()).Take(count);

        async Task Cleanup(Player runner)
        {
            cleaned = true;
            lava.Clear();
            impacts.Clear();
            ResetGroundExposures(runner);
            // This runs once, so each step is on its own: a throw costs only its own step.
            await Isolate("retire of the adds", () => RetireMonsters(runner, adds.ToArray()));
            adds.Clear();
            foreach (var (oid, otype, _) in skullSpawnerObjects)
                if (oid != 0)
                    await Isolate($"last close of 0x{oid:x}", () =>
                        SetArenaQuestObject(runner, oid, otype, 1, "Kaom defeated"));
            foreach (uint oid in volcanoObjects)
                if (oid != 0)
                    await Isolate($"last close of 0x{oid:x}", () => SetArenaQuestObject(runner, oid,
                        "Metadata/Monsters/Kaom/Volcano/kaom_volcano", 1, "Kaom defeated"));
            closingScriptObjects.Clear();
            var shown = effects.ToArray();
            effects.Clear();
            foreach (var fx in shown)
                await Isolate($"removal of 0x{fx.Id:x}", () => SendWorldRemoval(runner, fx.Id, null));
        }
    }

    // ---- Daresso's Dream Pit Enclosures (1_4_5_1) ----

    const int PitWaves = 3, PitLink = 130, MaxPitSpawnRetries = 5, PitGateReach = 40;

    /// <summary>Whether a way through a pit gate (PitGateTransition) is shut: its pit's fight is on.</summary>
    public static bool PitGateLocked(Player player, AreaTransitionObject transition) =>
        player.Layout.Id == DaressosDream && Pits.TryGetValue(player.Instance, out var pits)
        && pits.LockedNear((transition.GridX, transition.GridY));

    static async Task TickPits(Player player)
    {
        var pits = Pits.GetValue(player.Instance, _ => new DreamPits(player.Seed));
        await pits.Gate.WaitAsync();
        try
        {
            await PresentGatesForPlayer(player, pits.AllGates);
            if (IsMonsterRunner(player))
                await pits.Step(player, AreaTime(player));
        }
        finally { pits.Gate.Release(); }
    }

    /// <summary>A pit's clickable Arena portal: clicking it walks to the portal and fades into the active pit.</summary>
    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Layout.Id != DaressosDream || player.Instance is not { } instance || use.TargetId == 0
            || !Pits.TryGetValue(instance, out var pits)) return false;
        PitEnclosure owner;
        (int X, int Y) at;
        await pits.Gate.WaitAsync();
        try
        {
            if (!pits.TryPortal(use.TargetId, out owner, out at)) return false;
            if (!pits.PortalActive(use.TargetId, owner) || player.PlayerLife == 0 || player.Closed || player.LeavingArea
                || !ReferenceEquals(player.Instance, instance)) return true;
        }
        finally { pits.Gate.Release(); }

        int reach = Math.Max(6, QuestObjectTypes.Find(PitGateTransitionType)?.Size ?? 0);
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, reach, out var walk)) return true;
        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, at.X, at.Y, use.SkillId, use.Sequence, use.Flags,
                    targetObjectId: use.TargetId), null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return true;
        await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null,
            still: () => PlayerActionCurrent(player, action));
        bool Current() => !player.Closed && !player.LeavingArea && player.PlayerLife > 0
            && ReferenceEquals(player.Instance, instance) && owner.Wave is > 0 and <= PitWaves;
        if (!Current() || !PlayerWalk.InReach(stop, (at.X, at.Y), reach, player.Layout.Walkable)) return true;
        var landing = WalkableNear(player, owner.Center);
        if (TraceEnabled)
            Console.WriteLine($"[gateway] {player.Connection.Remote} Daresso's Dream pit portal 0x{use.TargetId:x}: {owner.Center} -> ({landing.X}, {landing.Y})");
        await FadeTeleportPlayer(player, landing, $"Daresso's Dream arena portal 0x{use.TargetId:x}", Current);
        return true;
    }

    sealed class PitEnclosure((int X, int Y) center, List<(int X, int Y)> spawners, List<GlyphQuest.Placement> gatePlacements)
    {
        public readonly (int X, int Y) Center = center;
        // The pit's floor: the box its corner cages stand at (a pit has a cage of three spawners at each corner).
        public readonly int MinX = spawners.Min(p => p.X), MaxX = spawners.Max(p => p.X),
            MinY = spawners.Min(p => p.Y), MaxY = spawners.Max(p => p.Y);
        /// <summary>Whether a point is inside the box, grown by <paramref name="margin"/> cells.</summary>
        public bool Holds((int X, int Y) p, int margin = 0) =>
            p.X >= MinX - margin && p.X <= MaxX + margin && p.Y >= MinY - margin && p.Y <= MaxY + margin;
        public int Distance((int X, int Y) p) =>
            Math.Max(Math.Max(MinX - p.X, p.X - MaxX), Math.Max(Math.Max(MinY - p.Y, p.Y - MaxY), 0));
        public readonly List<(int X, int Y)> Spawners = spawners;
        public readonly List<GlyphQuest.Placement> GatePlacements = gatePlacements;
        public readonly List<ArenaGate> Gates = [];
        public readonly List<(uint Id, string Type)> ScriptObjects = [];
        public readonly List<GlyphQuest.Placement> ScriptPlacements = [];
        public readonly List<(uint Id, string Type)> TransitionObjects = [];
        public readonly List<GlyphQuest.Placement> TransitionPlacements = [];
        public readonly Dictionary<uint, bool> TransitionObjectLocked = [];
        public readonly HashSet<uint> WaveMonsters = [];
        public bool IsFinal;
        public bool WaveSpawned;
        public bool? GatesLocked;
        public bool PendingUnlockReconcile;
        public int SpawnRetries;
        public double GateCloseAt, NextSpawnAttemptAt;
        public int Wave; // 0 = idle, 1..PitWaves = active waves, PitWaves + 1 = cleared
    }

    sealed class DreamPits
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        readonly List<PitEnclosure> enclosures = [];
        readonly List<GlyphQuest.Placement> introPlacements = [];
        readonly List<GlyphQuest.Placement> spawnerGatePlacements = [];
        uint introId;
        bool pitIntroStarted;
        bool initialized, stopped;

        public IEnumerable<ArenaGate> AllGates => enclosures.SelectMany(e => e.Gates);

        public bool TryPortal(uint id, out PitEnclosure owner, out (int X, int Y) At)
        {
            foreach (var e in enclosures)
                for (int i = 0; i < e.TransitionObjects.Count; i++)
                    if (e.TransitionObjects[i].Id == id && i < e.TransitionPlacements.Count)
                    {
                        owner = e;
                        At = (e.TransitionPlacements[i].X, e.TransitionPlacements[i].Y);
                        return true;
                    }
            owner = null!;
            At = default;
            return false;
        }

        public bool PortalActive(uint id, PitEnclosure owner) =>
            owner.Wave is > 0 and <= PitWaves
            && owner.TransitionObjectLocked.TryGetValue(id, out bool locked) && locked;

        public DreamPits(uint seed)
        {
            var placements = LoadAreaPlacements(DaressosDream, seed);
            var spawners = placements.Of(PitSpawnerType);
            var gates = placements.Of(PitGateType);
            introPlacements.AddRange(placements.Of("Metadata/Terrain/Mountain/Arena/Pit/Objects/DaressoPitIntro1"));
            spawnerGatePlacements.AddRange(placements.Of("Metadata/Terrain/Mountain/Arena/Pit/Objects/PitSpawnerGate"));
            if (spawners.Count == 0) return;

            // A pit's cages stand at its four corners, 80-120 cells apart, and the pits themselves hundreds of cells
            // apart: spawners closer than PitLink belong to one pit (linked in a chain). Grouping by 55 cells around one
            // spawner made every corner its own "pit" whose middle was inside a wall, so the pits almost never started.
            var groups = new List<List<(int X, int Y)>>();
            foreach (var sp in spawners.Select(p => (p.X, p.Y)))
            {
                var joined = groups.Where(g => g.Any(q => Distance(q, sp) <= PitLink)).ToList();
                var into = joined.FirstOrDefault() ?? [];
                if (joined.Count == 0) groups.Add(into);
                foreach (var other in joined.Skip(1)) { into.AddRange(other); groups.Remove(other); }
                into.Add(sp);
            }
            foreach (var cluster in groups)
            {
                var center = ((int)Math.Round(cluster.Average(p => p.X)), (int)Math.Round(cluster.Average(p => p.Y)));
                enclosures.Add(new(center, cluster, []));
            }
            // Each gate closes the pit whose floor it borders; larger arena rooms put their gates well beyond the
            // corner cages, so use the same pit-link distance as the cage clustering. The Arena portal beside a gate
            // belongs to the same pit.
            foreach (var g in gates)
                if (enclosures.OrderBy(e => e.Distance((g.X, g.Y))).FirstOrDefault() is { } nearest && nearest.Distance((g.X, g.Y)) <= PitLink)
                    nearest.GatePlacements.Add(g);
            foreach (var sg in spawnerGatePlacements)
                if (enclosures.OrderBy(e => e.Distance((sg.X, sg.Y))).FirstOrDefault() is { } nearest && nearest.Distance((sg.X, sg.Y)) <= 45)
                {
                    nearest.ScriptPlacements.Add(sg);
                    nearest.ScriptObjects.Add((0, "Metadata/Terrain/Mountain/Arena/Pit/Objects/PitSpawnerGate"));
                }
            foreach (var gt in placements.Of(PitGateTransitionType))
                if (enclosures.OrderBy(e => e.Distance((gt.X, gt.Y))).FirstOrDefault() is { } nearest && nearest.Distance((gt.X, gt.Y)) <= PitLink)
                {
                    nearest.TransitionPlacements.Add(gt);
                    nearest.TransitionObjects.Add((0, PitGateTransitionType));
                }
            if (enclosures.Count > 0) enclosures[^1].IsFinal = true;
            foreach (var e in enclosures)
                if (e.TransitionPlacements.Count == 0)
                    foreach (var gp in e.GatePlacements)
                    {
                        e.TransitionPlacements.Add(gp);
                        e.TransitionObjects.Add((0, PitGateTransitionType));
                    }
            if (TraceEnabled)
                foreach (var e in enclosures)
                    Console.WriteLine($"[gateway] Daresso's Dream pit at {e.Center}: {e.Spawners.Count} spawners, {e.GatePlacements.Count} gate(s), {e.TransitionPlacements.Count} portal(s), floor ({e.MinX}, {e.MinY})-({e.MaxX}, {e.MaxY})");
        }

        /// <summary>Whether a pit gate near this point is closed (its way through, PitGateTransition, stays shut).</summary>
        public bool LockedNear((int X, int Y) at) =>
            enclosures.Any(e => e.Wave is > 0 and <= PitWaves && e.Gates.Any(g => g.Locked && Distance((g.X, g.Y), at) <= 25));

        public void Stop() => stopped = true;

        async Task<bool> SetPitGates(Player runner, PitEnclosure pit, bool locked)
        {
            bool allDelivered = true;
            foreach (var g in pit.Gates)
            {
                if (g.Locked == locked) continue;
                if (!await TrySetGateLocked(runner, g, locked))
                    allDelivered = false;
            }
            foreach (var (oid, otype) in pit.TransitionObjects)
            {
                if (oid == 0) continue;
                if (pit.TransitionObjectLocked.TryGetValue(oid, out bool currentLocked) && currentLocked == locked)
                    continue;
                if (await SetArenaQuestObject(runner, oid, otype, locked ? (byte)2 : (byte)1,
                    locked ? "pit gate transition shown" : "pit gate transition hidden"))
                    pit.TransitionObjectLocked[oid] = locked;
                else
                    allDelivered = false;
            }
            if (allDelivered)
            {
                pit.GatesLocked = locked;
                if (!locked) pit.PendingUnlockReconcile = false;
            }
            else if (!locked)
            {
                pit.GatesLocked = null;
                pit.PendingUnlockReconcile = true;
            }
            else
            {
                pit.GatesLocked = null;
            }
            return allDelivered;
        }

        public async Task Step(Player runner, double now)
        {
            if (stopped || !CurrentGameWork || runner.Paused) return;
            if (!initialized)
            {
                initialized = true;
                if (introPlacements.Count > 0)
                    introId = await SpawnArenaQuestObject(runner, "Metadata/Terrain/Mountain/Arena/Pit/Objects/DaressoPitIntro1", introPlacements[0], 1);
                foreach (var pit in enclosures)
                {
                    byte lockedState = pit.IsFinal ? PitGateFinalLockedState : PitGateLockedState;
                    foreach (var gp in pit.GatePlacements)
                        if (await CreateOrAdoptGate(runner, PitGateType, gp, startLocked: pit.IsFinal, lockedState, PitGateUnlockedState) is { } g)
                            pit.Gates.Add(g);
                    for (int i = 0; i < pit.ScriptPlacements.Count; i++)
                    {
                        var sp = pit.ScriptPlacements[i];
                        uint oid = await SpawnArenaQuestObject(runner, sp.Type, sp, 1);
                        if (oid != 0) pit.ScriptObjects[i] = (oid, sp.Type);
                    }
                    bool pitStartsLocked = pit.Gates.Count > 0 ? pit.Gates.Any(g => g.Locked) : pit.IsFinal;
                    for (int i = 0; i < pit.TransitionPlacements.Count; i++)
                    {
                        var tp = pit.TransitionPlacements[i];
                        uint oid = await SpawnArenaQuestObject(runner, PitGateTransitionType, tp, PitGateUnlockedState,
                            interactionFlags: 1);
                        if (oid != 0)
                        {
                            pit.TransitionObjects[i] = (oid, PitGateTransitionType);
                            pit.TransitionObjectLocked[oid] = false;
                        }
                    }
                    pit.GatesLocked = pitStartsLocked;
                }
            }
            if (enclosures.Count == 0) return;

            var livingPlayers = ActivePlayers(runner).Where(p => p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p)).ToArray();
            byte level = (byte)Math.Clamp(Packs.For(DaressosDream)?.AreaLevel ?? 37, 1, 100);

            static bool HasLockedGate(List<ArenaGate> gates)
            {
                foreach (var g in gates)
                    if (g.Locked) return true;
                return false;
            }

            foreach (var pit in enclosures)
            {
                if (pit.GateCloseAt > 0 && now >= pit.GateCloseAt)
                {
                    pit.GateCloseAt = 0;
                    foreach (var (oid, otype) in pit.ScriptObjects)
                        if (oid != 0) await SetArenaQuestObject(runner, oid, otype, 1, "pit spawner gate closes");
                }
                if (pit.Wave > PitWaves)
                {
                    if (pit.PendingUnlockReconcile || HasLockedGate(pit.Gates))
                        await SetPitGates(runner, pit, false);
                    continue;
                }

                bool playerInside = false;
                foreach (var p in livingPlayers)
                {
                    if (!pit.Holds(p.Walk.Position(now), margin: -8)) continue;
                    playerInside = true;
                    if (!ClientHasQuestFlag(p, "a4q4-EnterPit"))
                        await SetQuestFlags(p, ["a4q4-EnterPit"]);
                }
                if (pit.Wave == 0)
                {
                    // A gate can stand 70 cells or more from the centre, so a player outside it may not get within 70.
                    // With a player already inside, the wave starts now and the gates stay shut.
                    if (pit.IsFinal && !playerInside && HasLockedGate(pit.Gates))
                    {
                        foreach (var p in livingPlayers)
                        {
                            var at = p.Walk.Position(now);
                            bool near = Distance(at, pit.Center) <= 70;
                            if (!near)
                            {
                                foreach (var g in pit.Gates)
                                    if (Distance(at, (g.X, g.Y)) <= PitGateReach) { near = true; break; }
                            }
                            if (!near) continue;
                            if (await SetPitGates(runner, pit, false) && TraceEnabled)
                                Console.WriteLine(
                                    $"[gateway] Daresso's Dream final pit at {pit.Center}: gates unlocked on approach");
                            break;
                        }
                    }
                    if (!playerInside) continue;
                    if (!pitIntroStarted && introId != 0)
                    {
                        pitIntroStarted = true;
                        await SetArenaQuestObject(runner, introId, "Metadata/Terrain/Mountain/Arena/Pit/Objects/DaressoPitIntro1", 2, "a4q4-EnterPit");
                    }
                    pit.Wave = 1;
                    pit.WaveSpawned = false;
                    pit.SpawnRetries = 0;
                    await SetPitGates(runner, pit, true);
                    int spawned = await SpawnPitWave(runner, pit, level, wave: 1);
                    pit.WaveSpawned = spawned > 0;
                    pit.NextSpawnAttemptAt = now + 1.0;
                    if (pit.WaveSpawned)
                    {
                        foreach (var (oid, otype) in pit.ScriptObjects)
                            if (oid != 0) await SetArenaQuestObject(runner, oid, otype, 2, "pit wave spawn");
                        pit.GateCloseAt = now + 1.0;
                        if (TraceEnabled)
                            Console.WriteLine($"[gateway] Daresso's Dream pit at {pit.Center}: gates locked, wave 1 spawned ({spawned})");
                    }
                    else
                    {
                        pit.SpawnRetries = 1;
                    }
                    continue;
                }

                if (!livingPlayers.Any(p => pit.Holds(p.Walk.Position(now), margin: 30)))
                {
                    await SetPitGates(runner, pit, false);
                    continue;
                }

                // After a wipe the gates reopen for entry. Close them again once a player is back inside.
                if (playerInside)
                    await SetPitGates(runner, pit, true);

                // A wave advances only after at least one monster was admitted to the instance; bound retries if no pit
                // member can spawn so the player is never softlocked behind closed gates.
                if (!pit.WaveSpawned)
                {
                    if (now < pit.NextSpawnAttemptAt) continue;
                    int retry = await SpawnPitWave(runner, pit, level, pit.Wave);
                    pit.NextSpawnAttemptAt = now + 1.0;
                    pit.WaveSpawned = retry > 0;
                    if (pit.WaveSpawned)
                    {
                        pit.SpawnRetries = 0;
                        foreach (var (oid, otype) in pit.ScriptObjects)
                            if (oid != 0) await SetArenaQuestObject(runner, oid, otype, 2, "pit wave spawn");
                        pit.GateCloseAt = now + 1.0;
                        if (TraceEnabled)
                            Console.WriteLine($"[gateway] Daresso's Dream pit at {pit.Center}: wave {pit.Wave} spawned ({retry})");
                    }
                    else if (++pit.SpawnRetries >= MaxPitSpawnRetries)
                    {
                        pit.Wave = PitWaves + 1;
                        await SetPitGates(runner, pit, false);
                        if (TraceEnabled)
                            Console.WriteLine($"[gateway] Daresso's Dream pit at {pit.Center}: aborted after {pit.SpawnRetries} failed spawn attempts, gates unlocked");
                    }
                    continue;
                }

                bool anyAlive = pit.WaveMonsters.Any(id => runner.Area.Monsters.TryGetValue(id, out var m) && Alive(m));
                if (anyAlive) continue;

                pit.WaveMonsters.Clear();
                pit.WaveSpawned = false;
                pit.SpawnRetries = 0;
                if (pit.Wave < PitWaves)
                {
                    pit.Wave++;
                    int spawned = await SpawnPitWave(runner, pit, level, wave: pit.Wave);
                    pit.WaveSpawned = spawned > 0;
                    pit.NextSpawnAttemptAt = now + 1.0;
                    if (pit.WaveSpawned)
                    {
                        foreach (var (oid, otype) in pit.ScriptObjects)
                            if (oid != 0) await SetArenaQuestObject(runner, oid, otype, 2, "pit wave spawn");
                        pit.GateCloseAt = now + 1.0;
                        if (TraceEnabled)
                            Console.WriteLine($"[gateway] Daresso's Dream pit at {pit.Center}: wave {pit.Wave} spawned ({spawned})");
                    }
                    else
                    {
                        pit.SpawnRetries = 1;
                    }
                }
                else
                {
                    pit.Wave = PitWaves + 1;
                    await SetPitGates(runner, pit, false);
                    if (TraceEnabled)
                        Console.WriteLine($"[gateway] Daresso's Dream pit at {pit.Center}: cleared, gates unlocked");
                }
            }
        }

        async Task<int> SpawnPitWave(Player runner, PitEnclosure pit, byte level, int wave)
        {
            if (pit.Spawners.Count == 0) return 0;
            var rng = AreaRng(runner);
            // More fighters each wave (a pit has twelve spawners: three in each corner cage).
            int count = Math.Clamp(pit.Spawners.Count / 2 + 2 * wave, 4, 14);
            int admitted = 0;
            string[] waveVarieties =
            [
                "Metadata/Monsters/Cockerel/CockerelEmergePitEncounter",
                "Metadata/Monsters/Cockerel/CockerelBowEmergePitEncounter",
                "Metadata/Monsters/Pitbull/PitbullEmergePitEncounter",
                "Metadata/Monsters/ZombieDismember/ArenaZombieEmerge2",
                "Metadata/Monsters/ZombieDismember/ArenaZombieEmerge3",
            ];
            for (int i = 0; i < count; i++)
            {
                var spot = pit.Spawners[rng.Next(pit.Spawners.Count)];
                string variety = waveVarieties[i % waveVarieties.Length];
                // The wave releases every cage at once. A buried gladiator waits for proximity
                // and misses the ownership callback that tracks the fight and suppresses loot.
                uint id = await SpawnAdd(runner, variety, level, spot, 0, pit.WaveMonsters,
                    ownedCurrent: () => !stopped && pit.Wave == wave, unrisen: false);
                if (id != 0) admitted++;
            }
            return admitted;
        }
    }

    // ---- The Grand Arena: Gladiator Trio + Daresso (1_4_5_2) ----

    public static bool? GateShown(Player player, AreaTransitionObject transition)
    {
        if (player.Layout.Id != GrandArena || !ArenaFights.TryGetValue(player.Instance, out var fight))
            return null;
        return fight.TransitionShown(transition);
    }

    static async Task TickGrandArena(Player player)
    {
        var fight = ArenaFights.GetValue(player.Instance, _ => new GrandArenaFight(player.Instance, player.Area, player.Seed));
        await fight.Gate.WaitAsync();
        try
        {
            await PresentGatesForPlayer(player, fight.AllGates);
            if (IsMonsterRunner(player))
                await fight.Step(player, AreaTime(player));
        }
        finally { fight.Gate.Release(); }
        await fight.SyncProgress(player);
    }

    sealed record SwordVortex((int X, int Y) At, double Ends, double Radius);
    sealed record ActiveSwordTrap(uint Id, double Ends);
    sealed record PersistedGladiatorTrioState(string[] ConfirmedDead, bool Completed);

    sealed class GrandArenaFight
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        readonly InstanceState instance;
        readonly GameArea area;
        readonly List<TimedEffect> effects = [];
        readonly List<SwordVortex> vortexes = [];
        readonly List<GlyphQuest.Placement> trioDoorPlacements;
        readonly List<GlyphQuest.Placement> daressoDoorPlacements;
        readonly List<(int X0, int Y0, int X1, int Y1)> daressoArenaBounds = [];
        readonly List<(int X, int Y)> trioBossPoints = [];
        readonly HashSet<string> recoveredTrioVarieties = new(StringComparer.Ordinal);
        readonly List<ArenaGate> trioDoors = [];
        readonly List<ArenaGate> daressoDoors = [];
        readonly List<(uint Id, string Type)> arenaScriptObjects = [];
        readonly List<(uint Id, double At)> icePrisons = [];
        readonly List<uint> pendingPrisonRemovals = [];
        readonly HashSet<uint> clones = [];
        readonly List<ActiveSwordTrap> swordTraps = [];
        readonly Lock swordTrapsLock = new();
        readonly Dictionary<uint, (string VarietyId, SpawnedMonster Monster)> trackedTrio = [];
        readonly HashSet<string> confirmedDeadTrioVarieties = new(StringComparer.Ordinal);
        readonly Lock trioKillLock = new();
        volatile bool arenaTalk1, arenaTalk2, arenaTalk3, trioCompleted, daressoDefeated;

        public void RecordDaressoKill()
        {
            if (daressoDefeated) return;
            daressoDefeated = true;
            instance.ContentState[DaressoDefeatedStateKey] = "1";
        }

        void RestoreDaressoState()
        {
            if (instance.ContentState.TryGetValue(DaressoDefeatedStateKey, out string? raw)
                && string.Equals(raw, "1", StringComparison.Ordinal))
            {
                daressoDefeated = true;
                daressoCleaned = true;
            }
        }

        public void RecordTrioKill(string varietyId, SpawnedMonster monster)
        {
            bool changed;
            lock (trioKillLock)
            {
                changed = confirmedDeadTrioVarieties.Add(varietyId);
                if (monster.ObjectId != 0)
                    trackedTrio[monster.ObjectId] = (varietyId, monster);
            }
            if (changed) PersistGladiatorTrioState();
        }

        void RestoreGladiatorTrioState()
        {
            if (!instance.ContentState.TryGetValue(GladiatorTrioStateKey, out string? raw)) return;
            PersistedGladiatorTrioState? saved;
            try { saved = JsonSerializer.Deserialize<PersistedGladiatorTrioState>(raw); }
            catch { return; }
            if (saved is null) return;
            lock (trioKillLock)
            {
                if (saved.ConfirmedDead is not null)
                {
                    foreach (string varietyId in saved.ConfirmedDead)
                        if (GladiatorTrio.Contains(varietyId))
                            confirmedDeadTrioVarieties.Add(varietyId);
                }
                trioCompleted = saved.Completed && GladiatorTrio.All(v => confirmedDeadTrioVarieties.Contains(v));
                if (trioCompleted) arenaTalk3 = true;
            }
        }

        void PersistGladiatorTrioState()
        {
            PersistedGladiatorTrioState snapshot;
            lock (trioKillLock)
                snapshot = new([.. confirmedDeadTrioVarieties], trioCompleted);
            instance.ContentState[GladiatorTrioStateKey] = JsonSerializer.Serialize(snapshot);
        }
        int reaveState = 1;
        static readonly int[] EnrageThresholds = [75, 50, 25];

        uint daressoBossId;
        (int X, int Y)? daressoLastPos;
        bool doorsInitialized, trioLocked, daressoInitialized, daressoCleaned, stopped;
        bool daressoPart2, daressoPart3;
        volatile bool daressoLocked;
        int enrageCount;
        double enrageEndsAt, nextVortexAt, nextReaveAt;

        public IEnumerable<ArenaGate> AllGates => trioDoors.Concat(daressoDoors);

        static bool InAnyBox(List<(int X0, int Y0, int X1, int Y1)> boxes, int x, int y, int margin)
        {
            foreach (var (x0, y0, x1, y1) in boxes)
                if (x >= x0 - margin && x <= x1 + margin && y >= y0 - margin && y <= y1 + margin)
                    return true;
            return false;
        }

        public bool? TransitionShown(AreaTransitionObject transition)
        {
            if (!daressoLocked) return null;
            if (daressoArenaBounds.Count > 0)
                return InAnyBox(daressoArenaBounds, transition.GridX, transition.GridY, margin: 23) ? false : null;
            if (daressoLastPos is { } dp && Distance((transition.GridX, transition.GridY), dp) <= 140)
                return false;
            return null;
        }

        public GrandArenaFight(InstanceState instance, GameArea area, uint seed)
        {
            this.instance = instance;
            this.area = area;
            RestoreGladiatorTrioState();
            RestoreDaressoState();
            var placements = LoadAreaPlacements(GrandArena, seed);
            var allColosseumDoors = placements.Of(ColosseumDoorsType);
            List<(int X0, int Y0, int X1, int Y1)> trioBounds = [];
            if (ServerLevels.For(GrandArena, seed) is { } level)
            {
                var seenRooms = new HashSet<(string, int, int, int)>();
                foreach (var record in level.Records)
                    foreach (var room in record.Rooms)
                    {
                        if (room.Orientation is < 0 or > 7) continue;
                        string path = room.Room.Path ?? "";
                        if (!seenRooms.Add((path.ToLowerInvariant(), room.X, room.Y, room.Orientation))) continue;
                        var (w, h) = Orientation.Size(room.Orientation, room.Room.Width * 23, room.Room.Height * 23);
                        var box = (room.X * 23, room.Y * 23, room.X * 23 + w, room.Y * 23 + h);
                        if (path.EndsWith("/gladiators.arm", StringComparison.OrdinalIgnoreCase))
                        {
                            trioBounds.Add(box);
                            foreach (var pt in room.Room.Points)
                                if (pt.Name is "mapboss2" or "mapboss3" or "mapboss4")
                                {
                                    var (px, py, _) = AreaObjects.Place(room, pt.X, pt.Y, pt.Angle);
                                    trioBossPoints.Add((px, py));
                                }
                        }
                        else if (path.EndsWith("/boss_1.arm", StringComparison.OrdinalIgnoreCase))
                        {
                            daressoArenaBounds.Add(box);
                            foreach (var pt in room.Room.Points)
                                if (pt.Name == "mapboss1")
                                {
                                    var (px, py, _) = AreaObjects.Place(room, pt.X, pt.Y, pt.Angle);
                                    daressoLastPos ??= (px, py);
                                }
                        }
                    }
            }
            if (trioBounds.Count > 0)
            {
                var scoped = allColosseumDoors.Where(p => InAnyBox(trioBounds, p.X, p.Y, margin: 23)).ToList();
                if (scoped.Count == 0 && trioBossPoints.Count > 0)
                    scoped = allColosseumDoors.Where(p => trioBossPoints.Any(b => Distance((p.X, p.Y), b) <= 260)).ToList();
                trioDoorPlacements = scoped;
            }
            else
            {
                trioDoorPlacements = allColosseumDoors;
            }
            daressoDoorPlacements = placements.Of(ColosseumDaressoDoorType);
        }

        public void StopAndClear(InstanceState instance)
        {
            stopped = true;
            daressoLocked = false;
            if (daressoBossId != 0 && area.Monsters.TryGetValue(daressoBossId, out var b))
            {
                b.RemoveTemporaryStats(EnrageStatsKey);
                b.RebuildStats();
                area.Buffs.Clear(daressoBossId, DaressoEnrageBuff, daressoBossId);
            }
            foreach (var (prisonId, _) in icePrisons)
                area.Delta.RemoveSharedObject(prisonId, InstanceProtocol.RemoveObject(prisonId));
            foreach (uint prisonId in pendingPrisonRemovals)
                area.Delta.RemoveSharedObject(prisonId, InstanceProtocol.RemoveObject(prisonId));
            foreach (var fx in effects)
                area.Delta.RemoveSharedObject(fx.Id, InstanceProtocol.RemoveObject(fx.Id));
            uint[] toRetire;
            lock (swordTrapsLock)
            {
                toRetire = [.. clones, .. swordTraps.Select(t => t.Id)];
                clones.Clear();
                swordTraps.Clear();
            }
            if (toRetire.Length > 0)
                RetireMonsters(area, instance.World, toRetire);
            icePrisons.Clear();
            pendingPrisonRemovals.Clear();
            vortexes.Clear();
            effects.Clear();
        }

        async Task SetTrioLocked(Player runner, bool locked)
        {
            bool anyMismatch = trioDoors.Any(g => g.Locked != locked);
            if (trioLocked == locked && !anyMismatch) return;
            for (int i = 0; i < trioDoors.Count; i++)
                trioDoors[i] = await SetOneWayGateLocked(runner, trioDoors[i], locked);
            trioLocked = trioDoors.Count > 0 ? trioDoors.Any(g => g.Locked) : locked;
        }

        async Task SetDaressoLocked(Player runner, bool locked)
        {
            bool anyMismatch = daressoDoors.Any(g => g.Locked != locked);
            if (daressoLocked == locked && !anyMismatch) return;
            for (int i = 0; i < daressoDoors.Count; i++)
                daressoDoors[i] = await SetOneWayGateLocked(runner, daressoDoors[i], locked);
            daressoLocked = daressoDoors.Count > 0 ? daressoDoors.Any(g => g.Locked) : locked;
            foreach (var p in ActivePlayers(runner))
                await UpdateShownTransitions(p, daressoLocked ? "Daresso arena locked" : "Daresso arena unlocked");
        }

        public async Task Step(Player runner, double now)
        {
            if (stopped || !CurrentGameWork || runner.Paused) return;
            await ExpireEffects(runner, effects, now);
            await ExpireSwordTraps(runner, now);
            await DrainPendingPrisonRemovals(runner);
            vortexes.RemoveAll(v => now >= v.Ends);

            if (!doorsInitialized)
            {
                doorsInitialized = true;
                bool startTrioLocked = !trioCompleted;
                foreach (var p in trioDoorPlacements)
                    if (await CreateOrAdoptGate(runner, ColosseumDoorsType, p, startLocked: startTrioLocked, ColosseumDoorLockedState, ColosseumDoorUnlockedState, oneWay: true) is { } g)
                        trioDoors.Add(g);
                bool hasDaressoPending = runner.Area.Monsters.Values.Any(m => m.Hostile && m.Variety?.Id == DaressoBoss && Alive(m))
                    || runner.Area.DormantRoster.Values.Any(m => m.Variety?.Id == DaressoBoss && Alive(m))
                    || (runner.Instance.World.HeldBackMonsters is { Count: > 0 } heldDaresso
                        && heldDaresso.Any(h => h.Life > 0 && Monsters.Find(h.Variety.ToString())?.Id == DaressoBoss));
                bool startDaressoLocked = !daressoDefeated && hasDaressoPending;
                foreach (var p in daressoDoorPlacements)
                    if (await CreateOrAdoptGate(runner, ColosseumDaressoDoorType, p, startLocked: startDaressoLocked, ColosseumDoorLockedState, ColosseumDoorUnlockedState, oneWay: true) is { } g)
                        daressoDoors.Add(g);
                trioLocked = trioDoors.Count > 0 ? trioDoors.Any(g => g.Locked) : startTrioLocked;
                daressoLocked = daressoDoors.Count > 0 ? daressoDoors.Any(g => g.Locked) : startDaressoLocked;
                if (daressoDefeated)
                    foreach (var p in ActivePlayers(runner))
                        await UpdateShownTransitions(p, "Daresso arena unlocked (restored)");
                string[] scriptTypes =
                [
                    "Metadata/Terrain/Mountain/Arena/Colosseum/Objects/DaressoArenaTalk1",
                    "Metadata/Terrain/Mountain/Arena/Colosseum/Objects/DaressoArenaTalk2",
                    "Metadata/Terrain/Mountain/Arena/Colosseum/Objects/DaressoArenaTalk3",
                    "Metadata/Terrain/Mountain/Arena/Colosseum/Objects/MerveilsImage",
                    "Metadata/Terrain/Mountain/Arena/Colosseum/Objects/MerveilGladiator",
                    "Metadata/Terrain/Mountain/Arena/Colosseum/Objects/ColosseumDoubleDoorsSpawner",
                    "Metadata/Terrain/Mountain/Arena/Colosseum/Objects/ColosseumTrapDoorSpawnerSand",
                    "Metadata/Terrain/Mountain/Arena/Colosseum/Objects/ColosseumGladiatorTrapdoor",
                ];
                var areaPlacements = AreaPlacements(runner);
                foreach (string type in scriptTypes)
                    foreach (var at in areaPlacements.Of(type))
                    {
                        uint oid = await SpawnArenaQuestObject(runner, type, at, 1);
                        if (oid != 0) arenaScriptObjects.Add((oid, type));
                    }
            }

            if (!arenaTalk1 && ActivePlayers(runner).Any(p => p.PlayerLife > 0 && !p.Paused))
            {
                arenaTalk1 = true;
                await TriggerArenaObjects(runner, "Metadata/Terrain/Mountain/Arena/Colosseum/Objects/DaressoArenaTalk1", 2, "enter arena");
                await TriggerArenaObjects(runner, "Metadata/Terrain/Mountain/Arena/Colosseum/Objects/MerveilsImage", 2, "arena approach");
                await TriggerArenaObjects(runner, "Metadata/Terrain/Mountain/Arena/Colosseum/Objects/ColosseumTrapDoorSpawnerSand", 2, "enter arena");
                await SyncProgressAll(runner);
            }
            await StepGladiatorTrio(runner, now);

            var dEntry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == DaressoBoss);
            if (dEntry.Value is { } daresso)
            {
                daressoBossId = dEntry.Key;
                if (Alive(daresso))
                    await StepDaresso(runner, dEntry.Key, daresso, now);
                else if (!daressoCleaned)
                    await CleanupDaresso(runner, dEntry.Key, daresso);
            }
            else if (daressoDefeated)
            {
                if (!daressoCleaned || daressoLocked || daressoDoors.Any(g => g.Locked))
                    await CleanupDaressoWithoutBody(runner);
            }
            else if (daressoInitialized && !daressoCleaned)
            {
                await CleanupDaressoWithoutBody(runner);
            }
        }

        async Task ExpireSwordTraps(Player runner, double now)
        {
            List<uint>? expired = null;
            lock (swordTrapsLock)
            {
                for (int i = swordTraps.Count - 1; i >= 0; i--)
                {
                    if (swordTraps[i].Ends > now) continue;
                    (expired ??= []).Add(swordTraps[i].Id);
                    swordTraps.RemoveAt(i);
                }
            }
            if (expired is not null)
                await RetireMonsters(runner, expired);
        }

        async Task DrainPendingPrisonRemovals(Player runner)
        {
            for (int i = pendingPrisonRemovals.Count - 1; i >= 0; i--)
            {
                uint prisonId = pendingPrisonRemovals[i];
                if (await TrySendWorldRemoval(runner, prisonId, "Daresso: ice prison removed"))
                    pendingPrisonRemovals.RemoveAt(i);
            }
        }


        async Task TriggerArenaObjects(Player runner, string type, byte state, string why)
        {
            foreach (var (id, otype) in arenaScriptObjects)
                if (otype == type) await SetArenaQuestObject(runner, id, otype, state, why);
        }

        static bool ConfirmedDead(SpawnedMonster m) => m.Dead || m.Life == 0;

        async Task StepGladiatorTrio(Player runner, double now)
        {
            List<(uint Id, SpawnedMonster Monster)> livingTrio = [];
            bool confirmedChanged = false;
            foreach (var (id, m) in runner.Area.Monsters)
            {
                if (m.Variety is not { } v || !GladiatorTrio.Contains(v.Id)) continue;
                lock (trioKillLock) trackedTrio[id] = (v.Id, m);
                if (Alive(m)) livingTrio.Add((id, m));
                else lock (trioKillLock) confirmedChanged |= confirmedDeadTrioVarieties.Add(v.Id);
            }
            bool hasPendingDormantOrHeld = false;
            foreach (var m in runner.Area.DormantRoster.Values)
            {
                if (m.Variety is { } v && GladiatorTrio.Contains(v.Id) && Alive(m))
                {
                    hasPendingDormantOrHeld = true;
                    break;
                }
            }
            if (!hasPendingDormantOrHeld && runner.Instance.World.HeldBackMonsters is { Count: > 0 } held)
            {
                for (int i = 0; i < held.Count; i++)
                {
                    var h = held[i];
                    if (h.Life > 0 && Monsters.Find(h.Variety.ToString()) is { } v && GladiatorTrio.Contains(v.Id))
                    {
                        hasPendingDormantOrHeld = true;
                        break;
                    }
                }
            }
            if (runner.Instance.World.Populated && !trioCompleted && !hasPendingDormantOrHeld
                && trioBossPoints.Count > 0)
            {
                // Recover genuinely missing required trio varieties once without bypassing kills or duplicating
                // living, dormant, held, or already tracked members.
                byte trioLevel = (byte)Math.Clamp(Packs.For(GrandArena)?.AreaLevel ?? 40, 1, 100);
                for (int i = 0; i < GladiatorTrio.Length; i++)
                {
                    string varietyId = GladiatorTrio[i];
                    bool accountedFor;
                    lock (trioKillLock)
                        accountedFor = confirmedDeadTrioVarieties.Contains(varietyId)
                            || recoveredTrioVarieties.Contains(varietyId)
                            || trackedTrio.Values.Any(e => e.VarietyId == varietyId);
                    if (accountedFor) continue;
                    var spot = trioBossPoints[i % trioBossPoints.Count];
                    SpawnedMonster? spawnedMonster = null;
                    uint recoveredId = await SpawnAdd(runner, varietyId, trioLevel, spot, 0, null,
                        friendly: false, entranceGrace: false, MonsterRarity.Unique,
                        ownedCurrent: () => !stopped && !trioCompleted, unrisen: false, scripted: false,
                        onAdmitted: mid =>
                        {
                            lock (trioKillLock)
                            {
                                recoveredTrioVarieties.Add(varietyId);
                                if (runner.Area.Monsters.TryGetValue(mid, out var sm))
                                {
                                    sm.NoRewards = false;
                                    sm.Aggro = false;
                                    spawnedMonster = sm;
                                    trackedTrio[mid] = (varietyId, sm);
                                }
                            }
                        });
                    if (recoveredId != 0)
                    {
                        if (spawnedMonster is null && runner.Area.Monsters.TryGetValue(recoveredId, out var sm))
                        {
                            sm.NoRewards = false;
                            sm.Aggro = false;
                            spawnedMonster = sm;
                            lock (trioKillLock) trackedTrio[recoveredId] = (varietyId, sm);
                        }
                        if (spawnedMonster is not null && Alive(spawnedMonster))
                            livingTrio.Add((recoveredId, spawnedMonster));
                        if (TraceEnabled)
                            Console.WriteLine(
                                $"[gateway] Grand Arena: recovered missing trio boss {varietyId} "
                                + $"as 0x{recoveredId:x} at {spot}");
                    }
                }
            }
            if (livingTrio.Count == 0)
            {
                // Require confirmed deaths of all required trio participants (including shattered/consumed corpses
                // recorded via OnKill, retained SpawnedMonster references, or ContentState across reload) and no
                // living dormant/held members.
                bool allConfirmedDead;
                bool completedNow = false;
                lock (trioKillLock)
                {
                    foreach (var (_, (varietyId, m)) in trackedTrio)
                        if (ConfirmedDead(m)) confirmedChanged |= confirmedDeadTrioVarieties.Add(varietyId);
                    allConfirmedDead = !hasPendingDormantOrHeld
                        && GladiatorTrio.All(v => confirmedDeadTrioVarieties.Contains(v))
                        && trackedTrio.Values.All(entry => ConfirmedDead(entry.Monster));
                    if (allConfirmedDead && !trioCompleted)
                    {
                        trioCompleted = true;
                        completedNow = true;
                    }
                }
                if (confirmedChanged || completedNow)
                    PersistGladiatorTrioState();
                if (!allConfirmedDead) return;
                await SetTrioLocked(runner, false);
                if (!arenaTalk3)
                {
                    arenaTalk3 = true;
                    await TriggerArenaObjects(runner, "Metadata/Terrain/Mountain/Arena/Colosseum/Objects/DaressoArenaTalk3", 2, "arenas finished");
                    await TriggerArenaObjects(runner, "Metadata/Terrain/Mountain/Arena/Colosseum/Objects/ColosseumDoubleDoorsSpawner", 2, "arenas finished");
                    await SyncProgressAll(runner);
                }
                return;
            }
            if (confirmedChanged)
                PersistGladiatorTrioState();
            bool engaged = false;
            foreach (var (gid, gladiator) in livingTrio)
            {
                if (NearestLivingTarget(runner, gladiator.Walk.Position(now), now, maxRange: 65, awakeId: gid) is not null)
                {
                    engaged = true;
                    break;
                }
            }
            await SetTrioLocked(runner, engaged);
            if (engaged && !arenaTalk2)
            {
                arenaTalk2 = true;
                await TriggerArenaObjects(runner, "Metadata/Terrain/Mountain/Arena/Colosseum/Objects/DaressoArenaTalk2", 2, "gladiators engaged");
                await TriggerArenaObjects(runner, "Metadata/Terrain/Mountain/Arena/Colosseum/Objects/MerveilGladiator", 2, "gladiators engaged");
                await TriggerArenaObjects(runner, "Metadata/Terrain/Mountain/Arena/Colosseum/Objects/ColosseumGladiatorTrapdoor", 2, "gladiators engaged");
                await SyncProgressAll(runner);
            }
        }

        // Progress flags follow each character; the arenaTalk transitions and gate state stay instance-wide.
        async Task SyncPlayerProgress(Player player)
        {
            if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
            if (arenaTalk1 && !ClientHasQuestFlag(player, "a4q4-EnterArena")) await SetQuestFlags(player, ["a4q4-EnterArena"]);
            if (arenaTalk2 && !ClientHasQuestFlag(player, "a4q4-StartArena")) await SetQuestFlags(player, ["a4q4-StartArena"]);
            if (arenaTalk3 && !ClientHasQuestFlag(player, "a4q4-FinishedArenas")) await SetQuestFlags(player, ["a4q4-FinishedArenas"]);
        }

        async Task SyncProgressAll(Player runner)
        {
            foreach (var p in ActivePlayers(runner))
                if (!p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, runner.Instance))
                    await SyncPlayerProgress(p);
        }

        public Task SyncProgress(Player player) => SyncPlayerProgress(player);

        async Task StepDaresso(Player runner, uint bossId, SpawnedMonster boss, double now)
        {
            var pos = boss.Walk.Position(now);
            daressoLastPos = pos;

            for (int i = icePrisons.Count - 1; i >= 0; i--)
            {
                var (pid, at) = icePrisons[i];
                if (now < at) continue;
                if (!await SetArenaQuestObject(runner, pid, IcePrisonType, 2, "clone ice prison shatters"))
                    continue;
                icePrisons.RemoveAt(i);
                if (!pendingPrisonRemovals.Contains(pid))
                    pendingPrisonRemovals.Add(pid);
            }

            if (enrageEndsAt > 0 && now >= enrageEndsAt)
            {
                enrageEndsAt = 0;
                boss.RemoveTemporaryStats(EnrageStatsKey);
                boss.RebuildStats();
                runner.Area.Buffs.Clear(bossId, DaressoEnrageBuff, bossId);
            }

            while (enrageCount < EnrageThresholds.Length
                && (ulong)boss.Life * 100 <= (ulong)Math.Max(1u, boss.MaxLife) * (ulong)EnrageThresholds[enrageCount])
            {
                enrageCount++;
                int durationMs = GolemData.Skill(SkillsFor(runner), 4652, boss.Level).Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration);
                double enrageSeconds = durationMs > 0 ? durationMs / 1000d : 6;
                enrageEndsAt = now + enrageSeconds;
                boss.SetTemporaryStats(EnrageStatsKey, DaressoEnrageStats);
                boss.RebuildStats();
                runner.Area.Buffs.Set(bossId, new(DaressoEnrageBuff, bossId, U68: Buff.Seconds(enrageSeconds)));
                var rng = AreaRng(runner);
                uint[] cloneSnapshot;
                lock (swordTrapsLock) cloneSnapshot = [.. clones];
                int livingClones = cloneSnapshot.Count(
                    id => runner.Area.Monsters.TryGetValue(id, out var c) && Alive(c));
                for (int i = 0; i < 2 && livingClones + i < 4; i++)
                {
                    var cSpot = RingSpot(runner, pos, rng.NextDouble() * Math.Tau, 14);
                    await SpawnAdd(runner, DaressoClone, boss.Level, cSpot, bossId, null,
                        friendly: false, entranceGrace: false, MonsterRarity.Normal,
                        ownedCurrent: () => !stopped && !daressoCleaned && Alive(boss),
                        unrisen: null, scripted: false,
                        onAdmitted: mid => { lock (swordTrapsLock) clones.Add(mid); });
                    uint prison = await SpawnArenaQuestObjectAt(runner, IcePrisonType, cSpot.X, cSpot.Y, 1);
                    if (prison != 0) icePrisons.Add((prison, now + 0.8));
                }
                if (enrageCount == 2 && !daressoPart2)
                {
                    daressoPart2 = true;
                    await SwapDaressoModel(runner, bossId, Part2);
                }
                // Provisional: third-enrage timing triggers the Part3 swap before death.
                if (enrageCount == 3 && !daressoPart3)
                {
                    daressoPart3 = true;
                    await SwapDaressoModel(runner, bossId, Part3);
                }
                if (TraceEnabled)
                    Console.WriteLine($"[gateway] Daresso 0x{bossId:x}: enrage cycle {enrageCount}/3 + sword clones");
            }

            bool InDaressoArena((int X, int Y) at) => daressoArenaBounds.Count > 0
                ? InAnyBox(daressoArenaBounds, at.X, at.Y, margin: 0)
                : Distance(at, pos) <= 120;
            var target = MonsterPerception.NearestLiving(runner, runner.Frames.Players(), pos, now, maxRange: 240,
                p => MonsterShown(p, bossId) && !MonsterAsleep(p, bossId) && InDaressoArena(p.Walk.Position(now)));
            if (target is null)
            {
                await SetDaressoLocked(runner, false);
                ResetGroundExposures(runner);
                return;
            }

            if (!daressoInitialized)
            {
                if (await SetMonsterTransition(runner, bossId, boss, 2, "[Daresso] DaressoBoss Transitionable → 2 (intro)"))
                {
                    daressoInitialized = true;
                    nextVortexAt = now + 5;
                    nextReaveAt = now + 9;
                    if (TraceEnabled)
                        Console.WriteLine($"[gateway] Daresso controller active for 0x{bossId:x}");
                }
            }
            await SetDaressoLocked(runner, true);

            if (now >= nextVortexAt)
            {
                nextVortexAt = now + 7.5;
                var aim = target.Walk.Position(now);
                var rng = AreaRng(runner);
                double ends = now + 8.0;
                for (int i = 0; i < 2; i++)
                {
                    var spot = RingSpot(runner, aim, rng.NextDouble() * Math.Tau, 6 + i * 8);
                    await SpawnTimedEffect(runner, effects, spot, SwordTornadoArt, ends, scale: 1.0f);
                    await SpawnAdd(runner, DaressoSwordTrapType, boss.Level, spot, bossId, null,
                        friendly: false, entranceGrace: false, MonsterRarity.Normal,
                        ownedCurrent: () => !stopped && !daressoCleaned && Alive(boss),
                        unrisen: null, scripted: true,
                        onAdmitted: mid => { lock (swordTrapsLock) swordTraps.Add(new(mid, ends)); });
                    vortexes.Add(new(spot, ends, 9.0));
                }
            }

            var players = ActivePlayers(runner).Where(p => p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p)).ToArray();

            if (now >= nextReaveAt)
            {
                nextReaveAt = now + (enrageEndsAt > now ? 5.5 : 8.5);
                int smIdx = boss.Variety?.ComponentsOrBase.ToList().IndexOf("StateMachine") ?? -1;
                if (smIdx >= 0 && boss.States is { } states)
                {
                    reaveState = reaveState == 4 ? 1 : reaveState + 1;
                    var nextStates = states.Set("reave", reaveState);
                    boss.States = nextStates;
                    await SendWorldRecord(runner, bossId, InstanceEntities.StateMachineUpdate(bossId, (byte)smIdx, nextStates),
                        $"[Daresso] StateMachine reave → {reaveState}");
                }
                var aim = target.Walk.Position(now);
                await SpawnTimedEffect(runner, effects, aim, DaressoReaveArt, now + 1.1, scale: 1.15f);
                var atk = PhysicalAttack(boss, enrageEndsAt > now ? 1.45 : 1.15, radius: 14);
                const int reaveEffect = 5075;
                int physicalToCold = GolemData.Skill(SkillsFor(runner), reaveEffect, boss.Level)
                    .Stats.GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToCold);
                atk = atk with
                {
                    Effect = reaveEffect,
                    Damage = MonsterModEffects.ConvertHit(atk.Damage, new DamageConversion()
                        .AddSkill(DamageType.Physical, DamageType.Cold, physicalToCold)),
                };
                foreach (var p in players)
                    await ArenaHazards.Hit(p, bossId, boss, atk, at => Distance(at, aim) <= 14, () => !stopped && Alive(boss));
            }

            if (vortexes.Count > 0)
            {
                var (min, max) = Monsters.BaseDamage(boss.Variety!, boss.Level) ?? (25, 35);
                double bladeDps = (min + max) * 0.5;
                foreach (var p in players)
                {
                    var exp = GroundExposures.GetValue(p, _ => new());
                    await ArenaHazards.Ground(p, exp, now, (at, _) =>
                        vortexes.Any(v => Distance(at, v.At) <= v.Radius)
                            ? DamagePacket.Of(DamageType.Physical, bladeDps, bladeDps)
                            : DamagePacket.Empty,
                        () => !stopped && Alive(boss));
                }
            }
            else
            {
                ResetGroundExposures(runner);
            }
        }


        async Task SwapDaressoModel(Player runner, uint bossId, string model)
        {
            if (runner.Instance.World.MonsterOrigins.TryGetValue(bossId, out var origin))
                runner.Instance.World.MonsterOrigins[bossId] = origin with { Object = origin.Object with { AnimatedObject = model } };
            await SendWorldRecord(runner, bossId, InstanceProtocol.AnimatedSwapPath(bossId, model),
                $"[Daresso] AnimatedSwapPath → {model.Split('/')[^1]}");
        }

        async Task CleanupDaresso(Player runner, uint bossId, SpawnedMonster boss)
        {
            if (!daressoPart3)
            {
                await SwapDaressoModel(runner, bossId, Part3);
                daressoPart3 = true;
            }
            boss.RemoveTemporaryStats(EnrageStatsKey);
            boss.RebuildStats();
            runner.Area.Buffs.Clear(bossId, DaressoEnrageBuff, bossId);
            await CleanupDaressoEntities(runner);
        }

        async Task CleanupDaressoWithoutBody(Player runner)
        {
            if (daressoBossId != 0)
            {
                runner.Area.Buffs.Clear(daressoBossId, DaressoEnrageBuff, daressoBossId);
            }
            await CleanupDaressoEntities(runner);
        }

        async Task CleanupDaressoEntities(Player runner)
        {
            RecordDaressoKill();
            await SetDaressoLocked(runner, false);
            uint[]? trapIds = null;
            lock (swordTrapsLock)
            {
                if (swordTraps.Count > 0)
                {
                    trapIds = swordTraps.Select(t => t.Id).ToArray();
                    swordTraps.Clear();
                }
            }
            if (trapIds is not null)
                await RetireMonsters(runner, trapIds);
            foreach (var (prisonId, _) in icePrisons)
                if (!pendingPrisonRemovals.Contains(prisonId))
                    pendingPrisonRemovals.Add(prisonId);
            icePrisons.Clear();
            await DrainPendingPrisonRemovals(runner);
            uint[]? cloneIds = null;
            lock (swordTrapsLock)
            {
                if (clones.Count > 0)
                {
                    cloneIds = [.. clones];
                    clones.Clear();
                }
            }
            if (cloneIds is not null)
                await RetireMonsters(runner, cloneIds);
            vortexes.Clear();
            ResetGroundExposures(runner);
            await ClearAllEffects(runner, effects);
            daressoCleaned = true;
        }
    }
}
