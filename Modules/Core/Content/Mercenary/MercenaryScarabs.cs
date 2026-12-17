using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace GameServer.Modules.Mercenary;

public sealed partial class MercenaryModule
{
    public sealed class Wild
    {
        public uint Body { get; set; }
        public int Class { get; set; }
        public int Build { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public bool Paid { get; set; }
        public List<MercenaryEquipment.Worn> Equipment { get; set; } = [];
        /// <summary>One of the Trarthan Scarab of Infamy's two companions: it stands idle beside the main Mercenary, as that one
        /// does, and only joins the fight when the duel starts (<see cref="StartDuel"/>); a Rogue Exile's wild one fights at once.</summary>
        public bool Escort { get; set; }
        public string Name { get; set; } = "";
        public List<MercenaryTables.RolledSkill> Skills { get; set; } = [];
        public int Difficulty { get; set; }
        /// <summary>An escort that has joined the duel as a fighter (<see cref="JoinEscorts"/>).</summary>
        public bool Joined { get; set; }
    }

    /// <summary>Mercenary blueprint encoded onto a <c>MercenaryWarrant</c> rematch item.</summary>
    public sealed record WarrantBlueprint(int ClassRow, int BuildRow, byte Level, uint FirstNameHash32, uint SecondNameHash32,
        ushort FlavourHash16, List<MercenaryTables.RolledSkill> Skills);

    const string WarrantContentKey = "mercenary.warrant";

    static bool AcceptsMapDeviceItem(Player? player, uint typeHash, string itemClass) =>
        MercenaryTables.WarrantTypeHash != 0 && typeHash == MercenaryTables.WarrantTypeHash;

    public static Item? CreateWarrantItem(Run run, MercenaryTables.Build build)
    {
        if (Program.Items.Find("Metadata/Items/MapFragments/MercenaryWarrant") is not { Supported: true } bt)
            return null;
        var baseRec = MercenaryWire.BaseRecord(build.Hash16, run.Level, run.FirstNameHash32, run.SecondNameHash32,
            run.FlavourHash16, run.Skills);
        return ItemCatalog.Create(bt) with
        {
            ItemLevel = run.Level,
            Identified = true,
            MercenaryContract = new MercenaryContractData(baseRec),
        };
    }

    public static WarrantBlueprint? TryParseWarrant(Item item)
    {
        if (item.TypeHash != MercenaryTables.WarrantTypeHash
            || item.MercenaryContract is not { Mercenary: { Level: > 0 } rec })
            return null;
        if (MercenaryTables.BuildByHash(rec.BuildHash16) is not { } build)
            return null;
        var skills = MercenaryTables.RolledSkillsFromWire(rec.Skills);
        if (skills.Count == 0)
            skills = MercenaryTables.RollSkills(build, rec.Level,
                new Random(unchecked((int)(rec.FirstNameHash32 ^ rec.SecondNameHash32 ^ rec.FlavourHash16))));
        return new WarrantBlueprint(build.ClassRow, build.Row, rec.Level,
            rec.FirstNameHash32, rec.SecondNameHash32, rec.FlavourHash16, skills);
    }

    static WarrantBlueprint? MapWarrant(MapDevice.Run? map) =>
        map?.ContentData?.GetValueOrDefault(WarrantContentKey) is { } json
            ? JsonSerializer.Deserialize<WarrantBlueprint>(json, CharacterSaves.Opts) : null;

    public static void Opening(MapOpening request)
    {
        if (!request.Campaign && request.Opening is { } opening && MapDevices.IsMapArea(opening.Area.Hash16)
            && MercenaryTables.EncounterRulesRow is not null && MercenaryTables.Eligible().Count > 0 && MercenaryTables.Eligible(true).Count > 0)
        {
            request.HandledContent.Add("Mercenaries");
            foreach (var slot in request.Slots)
            {
                if (slot.SourceItem is not { } item || TryParseWarrant(item) is not { } bp) continue;
                var content = opening.ContentData is null ? new Dictionary<string, string>(StringComparer.Ordinal)
                    : new Dictionary<string, string>(opening.ContentData, StringComparer.Ordinal);
                content[WarrantContentKey] = JsonSerializer.Serialize(bp, CharacterSaves.Opts);
                request.Opening = opening with { ContentData = content };
                break;
            }
        }
    }

    async Task PlaceWilds(Player player, Run run, AreaPopulated area, IReadOnlyDictionary<uint, int> stats, Random rng)
    {
        lock (run) { if (run.WildsPlanned) return; run.WildsPlanned = true; }
        var points = new List<(int X, int Y)>();
        if (run.Stage != Stage.None && stats.GetValueOrDefault(Stat.MapMercanaryAccompaniedByParty) > 0)
        {
            // Retail stands the two on the camp room's party markers: the level's own when it holds the room (turned with
            // it), else the class room's offsets from the Mercenary (15-26 cells off); 20 either side without them.
            var markers = (player.Layout.Level?.RoomObjects ?? []).Where(o => o.Type == MercenaryTables.PartyMarker).Select(o => (o.X, o.Y)).ToList();
            if (markers.Count >= 2) points.AddRange(markers.Take(2));
            else
            {
                var offsets = MercenaryTables.PartyOffsets(run.Class) is { Count: >= 2 } camp ? camp : [(20, 0), (-20, 0)];
                points.AddRange(offsets.Take(2).Select(o => (run.X + o.Dx, run.Y + o.Dy)));
            }
        }
        int chance = stats.GetValueOrDefault(Stat.MapExileAccompaniedByWildMercenaryChancePct);
        if (chance > 0)
            foreach (var monster in player.Area.Monsters.Values.Where(m => !m.Dead && m.IsWildRogueExile).ToArray())
                if (rng.Next(100) < chance)
                {
                    var at = monster.Walk.Position(AreaTime(player)); points.Add((at.X + 8, at.Y));
                }
        int difficulty = Math.Max(0, stats.GetValueOrDefault(Stat.MapWildMercenaryRewardAndDifficultyPerWildMercenary)) * points.Count;
        // The first points are the main Mercenary's two escorts (the Trarthan Scarab of Infamy): idle until the duel.
        int escorts = run.Stage != Stage.None && stats.GetValueOrDefault(Stat.MapMercanaryAccompaniedByParty) > 0 ? 2 : 0;
        for (int index = 0; index < points.Count; index++)
        {
            var aim = points[index];
            bool escort = index < escorts;
            // The wiki (Trarthan Scarab of Infamy): only the main Mercenary is made Infamous; the wild ones are "random
            // mercenaries" with the rewards of regular ones, so they roll Infamous at the ordinary chance.
            bool infamous = rng.Next(10000) < InfamousChanceBasisPoints(MapRunOf(player)?.Area.Tier ?? 0,
                stats.GetValueOrDefault(Stat.MapMercenaryInfamousChancePlusPct));
            if (MercenaryTables.Pick(rng, infamous, stats) is not { } pick
                || Monsters.Find(pick.Kind.Path) is not { Supported: true } variety) continue;
            var at = player.Layout.Near(aim);
            var equipment = MercenaryEquipment.WithInfamousModifier(MercenaryEquipment.Roll(pick.Kind, pick.Build, area.Level, rng,
                stats.GetValueOrDefault(Stat.MapMercenaryAllUniqueItems) > 0, UniquesFor(player),
                stats.GetValueOrDefault(Stat.MapMercenaryUniqueItemChancePlusPct)), pick.Build, area.Level, rng);
            var fallback = MercenaryGear.Of(pick.Kind, pick.Build, area.Level, new Random(unchecked(area.Seed * 397 ^ pick.Build.Row)));
            var wildIdentity = MercenaryTables.RollIdentity(pick.Build, area.Level, rng);
            string wildName = MercenaryTables.FormatName(wildIdentity.FirstNameHash32, wildIdentity.SecondNameHash32) ?? pick.Build.Name;
            // An escort is created as the main Mercenary is (its team, scripted, no AI, full DuelEffects + rolled kit)
            // in Mercenary.ot's encounter_state 8 ("Party Member idle"), and activates in place in state 2 (JoinEscorts).
            // Already-hostile wild mercenaries start in DuelStates without the idle encounter marker.
            var effects = MercenaryEquipment.EncounterShrine(player, stats, run.Wilds.Count + 1,
                escort
                    ? MercenaryEquipment.DuelEffects(pick.Build, area.Level, AreaLevelOf(player), equipment, difficulty, stats)
                    : MercenaryEquipment.Effects(equipment, difficulty, stats, area.Level));
            var kit = MercenaryActorSkills.RemapKit(
                KitOf(player, variety, pick.Build, area.Level, area.Seed, equipment, wildIdentity.Skills, stats) ?? [],
                wildIdentity.Skills, encounter: true);
            var actorSkills = MercenaryActorSkills.Build(player, variety, area.Level, wildIdentity.Skills, encounter: true,
                kit, effects.Effects);
            uint id = escort
                ? await SpawnMonster(player, variety, area.Level, MonsterRarity.Unique, at.X, at.Y, animationSeedFromId: true,
                    friendly: true, instanceOwned: true, scripted: true, ownedLooks: MercenaryEquipment.Looks(equipment, fallback),
                    extraMods: effects, extraStats: [(Stat.IsEncounterMercenary, 1)],
                    ownedSkills: WithPortalOut(player, variety, area.Level, actorSkills), shape: o => o with
                    {
                        Name = wildName, Team = MercenaryWire.MercenaryTeam, MercenaryBuild = pick.Build.Hash16,
                        StateMachine = States(variety, MercenaryWire.PartyIdleStates), HasDialogue = false, NpcFlags = 0, InteractionFlags = 0,
                        // An escort is no encounter of its own: without this the client draws Mercenary.ot's default map icon.
                        HideMinimapIcon = true,
                    })
                : await SpawnMonster(player, variety, area.Level, MonsterRarity.Unique, at.X, at.Y, animationSeedFromId: true,
                    instanceOwned: true, ownedLooks: MercenaryEquipment.Looks(equipment, fallback), extraMods: effects,
                    owned: kit.Count > 0
                        ? (_, body) =>
                        {
                            if (body.Mods.Effects.Ids.Count > 0)
                                body.SetKit(BossKits.ScaleOwnedKit(kit, body.Mods.Effects, area.Level));
                            BindRallyingWeapon(player, body, kit, equipment, area.Level);
                            ClearMonsterKitState(body);
                        }
                        : null,
                    ownedSkills: WithPortalOut(player, variety, area.Level, actorSkills), ownedKit: kit.Count > 0 ? kit : null,
                    shape: o => o with
                    {
                        Name = wildName, MercenaryBuild = pick.Build.Hash16, StateMachine = States(variety, MercenaryWire.DuelStates), HasDialogue = false, NpcFlags = 0,
                    });
            if (id == 0) continue;
            if (player.Area.Monsters.TryGetValue(id, out var spawned)) BindArmamentWeapon(spawned, equipment);
            if (escort && player.Area.Monsters.TryGetValue(id, out var idle))
            {
                if (States(variety, MercenaryWire.PartyIdleStates) is { } waiting) idle.States = waiting;
                if (kit.Count > 0)
                {
                    idle.SetKit(kit, ownedEffects: [.. kit.Select(k => k.Effect)]);
                    ClearMonsterKitState(idle);
                }
            }
            lock (run) run.Wilds.Add(new Wild { Body = id, Class = pick.Kind.Row, Build = pick.Build.Row, X = at.X, Y = at.Y, Equipment = equipment,
                Escort = escort, Name = wildName, Skills = wildIdentity.Skills, Difficulty = difficulty });
        }
        context.Log($"{player.Layout.Id}: {run.Wilds.Count}/{points.Count} wild mercenaries, {difficulty}% increased difficulty");
    }

    async Task RebindWilds(Player player, Run run)
    {
        var used = run.Wilds.Where(w => player.Area.Monsters.ContainsKey(w.Body)).Select(w => w.Body).ToHashSet();
        if (run.Stage == Stage.Duel && !player.Area.Monsters.ContainsKey(run.Body)
            && MercenaryTables.ClassOf(run.Class) is { } duelClass && MercenaryTables.BuildOf(run.Build) is { } duelBuild)
        {
            var restored = player.Area.Monsters.FirstOrDefault(p => !p.Value.Dead && p.Value.Hostile && !used.Contains(p.Key)
                && p.Value.Variety?.Id == duelClass.Path
                && player.Instance.World.MonsterOrigins.TryGetValue(p.Key, out var origin) && origin.Object.MercenaryBuild == duelBuild.Hash16);
            if (restored.Value is not null) run.Body = restored.Key;
        }
        if (run.Stage == Stage.Duel && player.Area.Monsters.ContainsKey(run.Body)) used.Add(run.Body);
        foreach (var wild in run.Wilds.Where(w => !w.Paid && !player.Area.Monsters.ContainsKey(w.Body)))
        {
            if (MercenaryTables.ClassOf(wild.Class) is not { } kind) continue;
            ushort buildHash = MercenaryTables.BuildOf(wild.Build)?.Hash16 ?? 0;
            bool Matches(KeyValuePair<uint, SpawnedMonster> p, bool matchBuild) =>
                !used.Contains(p.Key) && !p.Value.Dead && p.Value.Variety?.Id == kind.Path && (p.Value.Hostile || wild.Escort) && p.Key != run.Body
                && (!matchBuild || buildHash != 0 && player.Instance.World.MonsterOrigins.TryGetValue(p.Key, out var origin) && origin.Object.MercenaryBuild == buildHash);
            var found = player.Area.Monsters.FirstOrDefault(p => Matches(p, true));
            if (found.Value is null) found = player.Area.Monsters.FirstOrDefault(p => Matches(p, false));
            if (found.Value is null) continue;
            wild.Body = found.Key; used.Add(found.Key);
        }

        // RestoreMonster rebuilds generic 0x4000+ kit records and a hashed seed from SavedMonster; re-apply the persisted
        // rolled actor records (0x8080+ slots, inline support stats, PortalOut, id & 0xffff seed) after area vacate/re-entry.
        if (run.Body != 0 && player.Area.Monsters.TryGetValue(run.Body, out var mainBody) && !mainBody.Dead
            && MercenaryTables.ClassOf(run.Class) is { } mainClass && MercenaryTables.BuildOf(run.Build) is { } mainBuild)
            await RestoreRolledActorSkills(player, run.Body, mainBody, mainClass, mainBuild, run.Level, run.Seed, run.Equipment, run.Skills);
        foreach (var wild in run.Wilds)
        {
            if (wild.Paid || wild.Body == 0 || !player.Area.Monsters.TryGetValue(wild.Body, out var wildBody) || wildBody.Dead) continue;
            if (MercenaryTables.ClassOf(wild.Class) is not { } wKind || MercenaryTables.BuildOf(wild.Build) is not { } wBuild) continue;
            await RestoreRolledActorSkills(player, wild.Body, wildBody, wKind, wBuild, run.Level, run.Seed, wild.Equipment, wild.Skills);
        }
        Save(player, run);
    }

    static async Task RestoreRolledActorSkills(Player player, uint id, SpawnedMonster body, MercenaryTables.Class kind,
        MercenaryTables.Build build, byte level, int seed, IReadOnlyList<MercenaryEquipment.Worn>? equipment, IReadOnlyList<MercenaryTables.RolledSkill> rolledSkills)
    {
        equipment ??= [];
        if (body.Variety is not { } variety) return;
        BindArmamentWeapon(body, equipment);
        if (rolledSkills.Count == 0) return;
        var world = player.Instance.World;
        bool hasOrigin = world.MonsterOrigins.TryGetValue(id, out var origin);
        ushort expectedSeed = (ushort)(id & 0xffff);
        bool originRolled = hasOrigin
            && origin!.Object.AnimationSeed == expectedSeed
            && origin.Object.Skills is { Count: > 0 } existingSkills
            && existingSkills.Any(static s => s.Id >= MercenaryActorSkills.FirstRolledSkillId);
        bool kitRolled = body.Kit.Count == 0 || body.Kit.Any(static k => k.Attack.SkillId >= MercenaryActorSkills.FirstRolledSkillId);
        if (originRolled && kitRolled)
        {
            BindRallyingWeapon(player, body, body.Kit, equipment, level);
            return;
        }

        var mapStats = MercenaryEquipment.MapStatsOf(player);
        var kit = MercenaryActorSkills.RemapKit(
            KitOf(player, variety, build, level, seed, equipment, rolledSkills, mapStats, body.Mods.Effects) ?? [], rolledSkills, encounter: true);
        BindRallyingWeapon(player, body, kit, equipment, level);
        var actorSkills = WithPortalOut(player, variety, level,
            MercenaryActorSkills.Build(player, variety, level, rolledSkills, encounter: true, kit, body.Mods.Effects)) ?? [];
        if (actorSkills.Count == 0) return;

        var catalog = SkillsFor(player);
        IReadOnlyList<(int Effect, ushort Id)> skillIds =
        [
            .. actorSkills.Select(s => catalog.EffectsPerLevel((int)s.EffectsPerLevelRow) is { } ge ? (ge.Effect, s.Id) : (-1, (ushort)0))
                .Where(static x => x.Item1 >= 0),
        ];
        var nextIds = actorSkills.Select(static s => s.Id).ToHashSet();
        ushort[] removedIds = hasOrigin && origin!.Object.Skills is { Count: > 0 } oldSkills
            ? [.. oldSkills.Select(static s => s.Id).Where(oldId => !nextIds.Contains(oldId)).Distinct()]
            : [];

        if (kit.Count > 0)
        {
            body.SetKit(kit, ownedEffects: [.. kit.Select(k => k.Effect)]);
            ClearMonsterKitState(body);
        }
        body.SkillIds = skillIds;
        if (hasOrigin)
        {
            world.MonsterOrigins[id] = origin! with
            {
                Object = origin.Object with { Skills = actorSkills, AnimationSeed = expectedSeed },
            };
        }
        await SendWorldRecord(player, id, InstanceEntities.PlayerSkillsChange(id, actorSkills, removedIds),
            $"0x02bc mercenary 0x{id:x} restore rolled skills ({actorSkills.Count} skills)");
    }

    static int GearRewardCount(int available, IReadOnlyDictionary<uint, int> stats, Random rng) =>
        rng.Next(100) < stats.GetValueOrDefault(Stat.MapMercenaryDropAllItemsChancePct) ? available
            : Math.Min(available, 1 + Math.Max(0, stats.GetValueOrDefault(Stat.MapMercenaryDropAdditionalItems)));

    void WildKilled(KillContext kill)
    {
        var player = kill.Player;
        if (Peek(player) is not { } run) return;
        Wild? wild;
        lock (run)
        {
            wild = run.Wilds.FirstOrDefault(w => w.Body == kill.Monster.ObjectId && !w.Paid);
            if (wild is null || MercenaryTables.ClassOf(wild.Class)?.Path != kill.VarietyId) return;
            wild.Paid = true;
        }
        ClearEncounterShrines(player, kill.Monster);
        Save(player, run);
        if (!GameEvents.AllowsLoot(player) || Environment.GetEnvironmentVariable("Game_DROPS") == "0" || wild.Equipment.Count == 0) return;
        var stats = MercenaryEquipment.MapStatsOf(player);
        var rng = AreaRng(player);
        var pool = wild.Equipment.ToList();
        int count = GearRewardCount(pool.Count, stats, rng);
        var won = new List<Item>();
        for (int i = 0; i < count; i++)
        {
            int at = rng.Next(pool.Count); won.Add(pool[at].Item with { Identified = false }); pool.RemoveAt(at);
        }
        kill.Later(async () =>
        {
            foreach (var item in won)
            {
                var at = ScatterDropPosition(player, kill.At, rng);
                var ground = new WorldItemObject(at.X, at.Y, item);
                uint id = player.Instance.Ground.Add(ground, player);
                await SendGroundItem(player, id, ground, "Wild Mercenary carried equipment", justDropped: true);
            }
        });
    }
}
