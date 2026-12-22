using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.World;
using GameServer.Modding;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Heist;

static partial class HeistWingGuards
{
    // Gianna adds the same zero-byte component the regular NPC serializer accepts.
    static HeistWingGuards() =>
        MonsterObject.AllowExtraFor("Brackets", "Metadata/Monsters/LeagueHeist/NPCAllies/NPCAlliesBase");

    // These are the ground payloads of the oil vase and roll, and the
    // captain's beam. They lack standalone SpellAreaOfEffect (torch and
    // clockwork golem) or SpellProjectileLightning (polearm) clips in .act.
    static bool AllowEffect(MonsterCatalog.Variety type, int _, string? effect) => effect switch
    {
        "CGEHeistThugTarGround" => !type.Id.StartsWith("Metadata/Monsters/LeagueHeist/Thug/ThugTorch1", StringComparison.Ordinal),
        "CGEHeistRobotGolemBurningGround" => !type.Id.StartsWith("Metadata/Monsters/LeagueHeist/Robot/RobotClockworkGolem", StringComparison.Ordinal),
        "HeistPolearmMinibossBeam" => !type.Id.StartsWith("Metadata/Monsters/LeagueHeist/Military/MilitaryMelee4Miniboss", StringComparison.Ordinal),
        _ => true,
    };

    public static void Register(IModuleContext module)
    {
        module.Lifetime.Own(MonsterKitHooks.AddEffectFilter(AllowEffect));
        GameEvents.MapOpening.Add(module.Manifest.Id, PrepareSoldier);
        GameEvents.AreaTick.Add(module.Manifest.Id, SoldierTick);
        GameEvents.Experience.Add(module.Manifest.Id, gain =>
        {
            if (!HeistTables.MissionAreaHashes.Contains(gain.Player.Layout.Hash)
                || HeistTrip.WingAt(gain.Player) is not { } plan) return;
            int bonus = HeistCrew.Bonus(gain.Player, plan, Stat.HeistPlayerExperienceGainPlusPct);
            gain.Experience = (uint)Math.Clamp(Math.Round(gain.Experience * (1 + bonus / 100d)), 0, uint.MaxValue);
        });
    }

    sealed record Guard(string Slot, MonsterCatalog.Variety Type, int X, int Y, MonsterRarity Rarity,
        MonsterModSet Mods, int Room, int Icon = 0, bool Patrol = false);

    // The room points name groups, but MonsterGroupEntries only carries the group row.
    // Repeated varieties are intentional (e.g. two each of the common Templar guards).
    static MonsterCatalog.Variety? Post(string marker, Random random)
    {
        int group = marker switch
        {
            "monstergroup::HeistTemplarRegularGuards" => 107,
            "monstergroup::HeistScienceHighValueGuards" => 108,
            "monstergroup::HeistScienceRegularGuards" => 109,
            "monstergroup::HeistThugHighValueGuards" => 110,
            "monstergroup::HeistThugRegularGuards" => 111,
            "monstergroup::HeistScienceHighValueGuardsBench" => 112,
            "monstergroup::HeistScienceRegularGuardsBench" => 113,
            "monstergroup::HeistRobotClockworkGolems" => 114,
            "monstergroup::HeistRobotTotems" => 115,
            "monstergroup::HeistRobotEliteGuards" => 116,
            _ => -1
        };
        if (group < 0)
            // Direct room posts only. Bosses, drones summoned by skills and
            // alternate-area variants share this folder but are not guard posts.
            return marker is "Metadata/Monsters/LeagueHeist/Robot/RobotClockworkGolem"
                    or "Metadata/Monsters/LeagueHeist/Robot/RobotClockworkGolemCold"
                    or "Metadata/Monsters/LeagueHeist/Robot/RobotDrone"
                    or "Metadata/Monsters/LeagueHeist/Robot/RobotForgeHoundElite"
                    or "Metadata/Monsters/LeagueHeist/Robot/RobotMannequin"
                    or "Metadata/Monsters/LeagueHeist/Robot/RobotSkitterbot"
                    or "Metadata/Monsters/LeagueHeist/Robot/RobotStormcallerGolemElite"
                    or "Metadata/Monsters/LeagueHeist/Robot/RobotTotem"
                    or "Metadata/Monsters/LeagueHeist/Robot/RobotTotemCold"
                    or "Metadata/Monsters/LeagueHeist/Military/MilitaryCaster1EliteGuard"
                    or "Metadata/Monsters/LeagueHeist/Military/MilitaryMelee4EliteGuard" ? Monsters.Find(marker) : null;
        var entries = ClientTables.Table("MonsterGroupEntries").By("MonsterGroupNamesId")[group];
        int count = entries.Count();
        return count == 0 ? null : Monsters.Find(entries.ElementAt(random.Next(count)).Int("MonsterVarietiesKey").ToString());
    }

    static string Faction(HeistContractPlan plan) => ClientTables.Table("HeistAreas")[plan.Biome].Text("Id") switch
    {
        "Bunker" or "Courts" or "Mansion" => "Military",
        "Mines" or "Sewers" => "Thug",
        "Dungeon" or "Library" => "Science",
        "Reliquary" or "RobotTunnels" => "Robot",
        _ => ""
    };

    static List<PackCatalog.Pack> Patrols(HeistContractPlan plan)
    {
        string prefix = $"heist-patrol-{Faction(plan).ToLowerInvariant()}-";
        var packs = ClientTables.Table("MonsterPacks");
        var patrols = new List<PackCatalog.Pack>();
        foreach (var row in ClientTables.Table("HeistPatrolPacks"))
        {
            var pack = packs[row.Int("MonsterPacksKey")];
            if (plan.AreaLevel >= pack.Int("MinLevel") && plan.AreaLevel <= pack.Int("MaxLevel")
                && pack.Text("Id") is { } id && id.StartsWith(prefix, StringComparison.Ordinal)
                && Packs.Find(id) is { } patrol) patrols.Add(patrol);
        }
        return patrols;
    }

    // The client assigns each chokepoint monster one or more formation roles.
    // Exclude variants reserved for placed posts, summons and named patrols.
    static IEnumerable<(MonsterCatalog.Variety Type, int[] Roles)> Formation(HeistContractPlan plan)
    {
        string prefix = $"Metadata/Monsters/LeagueHeist/{Faction(plan)}/";
        foreach (var row in ClientTables.Table("HeistChokepointFormation"))
        {
            if (row.Int("__col1") != 0 || Monsters.Find(row.Int("__col0").ToString()) is not { Supported: true } type
                || !type.Id.StartsWith(prefix, StringComparison.Ordinal) || type.Id.Contains("Guard")
                || type.Id.Contains("Summon") || IsBoss(type)) continue;
            yield return (type, row.Ints("__col2"));
        }
    }

    static bool IsBoss(MonsterCatalog.Variety type) => type.Id.Contains("Miniboss", StringComparison.OrdinalIgnoreCase);

    static IEnumerable<(int X, int Y)> Spawners(PlacedRoom room)
    {
        foreach (var tile in room.Room.Slots)
        {
            if (tile?.Tag is not ("HeistEmergeOnAlarm" or "EmergeOnAlarm" or "EmergeOnAlarmSide"
                or "LibraryEmergeOnAlarmSide" or "ThaumaturgyBotSpawner" or "ReliquarySpawner"
                or "ReliquarySideSpawner" or "RobotTunnelsFloorSpawner" or "RobotTunnelsTowerSpawner"
                or "RobotTunnelsFloorSpawnerSide")) continue;
            var (x, y, _) = AreaObjects.Place(room, tile.Column * 23 + 11, tile.Row * 23 + 11, 0);
            yield return (x, y);
        }
    }

    // Antagonist's and of Bloodlines still increase pack counts. They don't grant
    // the modern extra-modifier stats. Heist areas are non-map WorldAreas, so use
    // the ordinary non-map pack rates as an estimate. Roll from opposite ends
    // so increasing one rarity promotes normal packs without displacing the other.
    static MonsterRarity PatrolRarity(Random rng, int rareIncrease, int magicIncrease)
    {
        int roll = rng.Next(10_000);
        var settings = SystemSettings.Default;
        if (roll < settings.CampaignPackRareChancePct * Math.Max(0L, 100L + rareIncrease)) return MonsterRarity.Rare;
        if (roll >= 10_000 - settings.CampaignPackMagicChancePct * Math.Max(0L, 100L + magicIncrease)) return MonsterRarity.Magic;
        return MonsterRarity.Normal;
    }

    static IEnumerable<Guard> Guards(Player player, HeistContractPlan plan, bool lockdown)
    {
        if (MapRunOf(player)?.Mods.Get(Stat.MapMonstrousTreasureNoMonsters) > 0) yield break;
        var rooms = HeistTrip.Rooms(player, plan);
        int seed = unchecked((int)plan.Seed) ^ (plan.WingIndex << 8) ^ (lockdown ? 1 : 0);
        var random = new Random(seed);
        var rolls = new Random(seed ^ 0x5126);
        var patrols = Patrols(plan);
        var formation = Formation(plan).ToArray();
        var ranks = ClientTables.Table("HeistAreaFormationLayout").By("HeistAreasKey")[plan.Biome]
            .OrderBy(r => r.Int("__col1")).Select(r => (Size: r.Int("__col5"), Spacing: r.Int("__col3"),
                Types: formation.Where(x => x.Roles.Contains(r.Int("__col2"))).Select(x => x.Type).ToArray())).ToArray();
        // A patrol modifier changes the chance of replacing the entire pack.
        // Robot and science patrols use only miniboss packs for the elite role.
        var elite = patrols.Where(pack => pack.Id.Contains("-elite") || pack.Id.Contains("-miniboss")).ToArray();
        int Bonus(uint stat) => HeistCrew.Bonus(player, plan, stat);
        int eliteChance = Bonus(Stat.HeistContractPatrolAdditionalEliteChancePlusPct);
        int size = Bonus(Stat.MapPackSizePlusPct);
        int sideSize = Bonus(Stat.HeistSideRewardRoomMonstersPlusPct);
        int alarmSize = Bonus(Stat.HeistMonsterSpawnerAliveLimitPlusPct);
        bool scout = Bonus(Stat.HeistNenetScoutsNearbyPatrolsAndMiniBosses) > 0;
        int Icon(string name) => scout ? ClientTables.Table("MinimapIcons").First(r => r.Text("Id") == name).Index + 1 : 0;
        int patrolIcon = Icon("HeistSpottedPatrol"), bossIcon = Icon("HeistSpottedMiniBoss");
        int rare = Bonus(Stat.HeistGuardsAreRare), magic = Bonus(Stat.HeistGuardsAreMagic);
        int patrolRare = Bonus(Stat.HeistPatrolsAreRare), patrolMagic = Bonus(Stat.HeistPatrolsAreMagic);
        var packRolls = new Random(seed ^ 0x52414e4b);
        int rarePacks = Bonus(Stat.MapNumberOfRarePacksPlusPct), magicPacks = Bonus(Stat.MapNumberOfMagicPacksPlusPct);
        MonsterRarity Rarity(int r, int m) => r > 0 && rolls.Next(100) < r ? MonsterRarity.Rare
            : m > 0 && rolls.Next(100) < m ? MonsterRarity.Magic : MonsterRarity.Normal;
        int Copies(int extra)
        {
            int pct = Math.Max(0, 100 + extra);
            return pct / 100 + (rolls.Next(100) < pct % 100 ? 1 : 0);
        }
        MonsterModSet Mods(bool side, bool patrol = false)
        {
            var stats = new Dictionary<uint, int>();
            void Add(uint key, int delta)
            {
                if (delta != 0) stats[key] = stats.GetValueOrDefault(key) + delta;
            }
            if (!lockdown)
            {
                Add(Stat.DamagePlusPct, Bonus(patrol ? Stat.HeistContractPatrolDamagePlusPct : Stat.HeistContractGuardingMonstersDamagePlusPct));
                Add(Stat.BaseDamageTakenPlusPct, Bonus(patrol ? Stat.HeistContractPatrolTakeDamagePlusPct : Stat.HeistContractGuardingMonstersTakeDamagePlusPct));
            }
            else
            {
                Add(Stat.BaseMovementVelocityPlusPct, Bonus(Stat.HeistReinforcementsMovementsSpeedPlusPct));
                Add(Stat.AttackSpeedPlusPct, Bonus(Stat.HeistReinforcementsAttackSpeedPlusPct));
                Add(Stat.BaseCastSpeedPlusPct, Bonus(Stat.HeistReinforcementsCastSpeedPlusPct));
            }
            if (side)
            {
                Add(Stat.DamagePlusPct, Bonus(Stat.HeistContractSideAreaMonstersDamagePlusPct));
                Add(Stat.BaseDamageTakenPlusPct, Bonus(Stat.HeistContractSideAreaMonstersTakeDamagePlusPct));
            }
            return stats.Count == 0 ? MonsterModSet.None : new([], [], new(stats));
        }
        var guards = Mods(false);
        var branches = Mods(true);
        var patrol = Mods(false, patrol: true);
        for (int i = 1; i < rooms.Count; i++)
        {
            var room = rooms[i];
            bool side = plan.Route.Rooms[i].Reward >= 0;
            var mods = side ? branches : guards;
            int cx = (room.X * 2 + room.Width) * 23 / 2, cy = (room.Y * 2 + room.Height) * 23 / 2;
            int member = 0;
            string NextSlot() => $"Heist.patrol.{plan.WingIndex}.{lockdown}.{i}.{member++}";
            if (lockdown)
            {
                var points = Spawners(room).ToList();
                if (points.Count == 0)
                {
                    if (side || HeistTrip.Door(player, plan, i) is not { } door) continue;
                    points.Add((door.X + Math.Clamp(cx - door.X, -14, 14), door.Y + Math.Clamp(cy - door.Y, -14, 14)));
                }
                // One finite wave per room. Formation sizes and spacing use the
                // layout rows. Distribution among the alarm tiles is estimated.
                int anchor = random.Next(points.Count);
                foreach (var rank in ranks)
                {
                    if (rank.Types.Length == 0) continue;
                    var (x, y) = points[anchor++ % points.Count];
                    int count = 0;
                    for (int j = 0; j < rank.Size; j++) count += Copies(alarmSize + (side ? sideSize : 0));
                    for (int j = 0; j < count; j++)
                    {
                        int offset = (2 * j + 1 - count) * rank.Spacing / 2;
                        var type = rank.Types[random.Next(rank.Types.Length)];
                        bool horizontal = Math.Abs(cx - x) < Math.Abs(cy - y);
                        yield return new(NextSlot(), type, horizontal ? x + offset : x, horizontal ? y : y + offset,
                            MonsterRarity.Normal, mods, i);
                    }
                }
                continue;
            }
            int n = 0;
            foreach (var point in room.Room.Points)
            {
                if (Post(point.Name, random) is not { Supported: true } type) continue;
                var (x, y, _) = AreaObjects.Place(room, point.X, point.Y, point.Angle);
                string slot = $"Heist.post.{plan.WingIndex}.{i}.{n++}";
                int count = Copies(size + (side ? sideSize : 0));
                for (int j = 0; j < count; j++)
                    yield return new(j == 0 ? slot : $"{slot}.{j}", type, x + 6 * j, y, Rarity(rare, magic), mods, i);
            }

            // No pack selection weights in HeistPatrolPacks. Use one uniform
            // eligible draw per main room and the fixed MonsterPackEntries counts.
            if (patrols.Count == 0 || side) continue;
            var pack = patrols[random.Next(patrols.Count)];
            if (eliteChance > 0 && elite.Length < patrols.Count && !elite.Contains(pack)
                && rolls.Next(100 * (patrols.Count - elite.Length)) < eliteChance * elite.Length)
                pack = elite[rolls.Next(elite.Length)];
            Guard At(MonsterCatalog.Variety type, MonsterRarity rank, bool boss = false)
            {
                int slot = member;
                int x = cx + (slot % 3 - 1) * 7, y = cy + (slot / 3 - 1) * 7;
                return new(NextSlot(), type, x, y, rank, patrol, i, boss ? bossIcon : slot == 0 ? patrolIcon : 0, true);
            }
            // As in AreaPopulation, one rare leads a pack while a magic pack
            // upgrades every ordinary member. Leave a guaranteed rare leader alone.
            var packRarity = pack is { UniqueBossPack: false, BossCount: > 0, BossChance: 100, BossVarieties.Count: > 0 }
                ? MonsterRarity.Normal : PatrolRarity(packRolls, rarePacks, magicPacks);
            foreach (var (row, count) in pack.FixedEntries)
                if (Monsters.Find(row.ToString()) is { Supported: true } type)
                {
                    if (IsBoss(type)) { yield return At(type, MonsterRarity.Unique, true); continue; }
                    for (int j = 0; j < count; j++)
                    {
                        int copies = Copies(size);
                        for (int k = 0; k < copies; k++)
                        {
                            var rolled = Rarity(patrolRare, patrolMagic);
                            yield return At(type, rolled == MonsterRarity.Normal ? packRarity : rolled);
                            if (packRarity == MonsterRarity.Rare) packRarity = MonsterRarity.Normal;
                        }
                    }
                }
            if (pack.BossVarieties.Count == 0 || random.Next(100) >= pack.BossChance) continue;
            for (int j = 0; j < pack.BossCount; j++)
                if (Monsters.Find(pack.BossVarieties[random.Next(pack.BossVarieties.Count)].ToString()) is { Supported: true } boss)
                    yield return At(boss, pack.UniqueBossPack ? MonsterRarity.Unique : MonsterRarity.Rare, true);
        }
    }

    static string CompanionSlot(HeistContractPlan plan, byte hired) => $"Heist.rogue.{plan.WingIndex}.{hired}";
    static string CompanionReservedSlot(HeistContractPlan plan, byte hired) => $"Heist.rogue.reserved.{plan.WingIndex}.{hired}";
    const string DriverSlot = "Heist.driver";
    const string DriverType = "Metadata/Monsters/LeagueHeist/NPCAllies/HeistDriverWild";

    internal static async Task Wayfinder(Player p, HeistContractPlan plan)
    {
        if (p.Closed || p.LeavingArea || p.Instance.HasState(DriverSlot) || p.Layout.Level?.Start is not { } start
            || Monsters.Find(DriverType) is not { Supported: true } driver) return;
        await SpawnRogue(p, DriverSlot, driver, plan.AreaLevel, [], [], (start.X, start.Y + 5));
    }

    internal static uint DriverId(Player p) =>
        uint.TryParse(p.Instance.ContentState.GetValueOrDefault(DriverSlot), out uint id)
        && p.Area.Monsters.TryGetValue(id, out var actor) && !actor.Dead && actor.Variety?.Id == DriverType ? id : 0;

    public static uint CompanionId(Player p, HeistContractPlan plan, byte hired) =>
        p.Instance.ContentState.TryGetValue(CompanionSlot(plan, hired), out var value) && uint.TryParse(value, out uint id)
            ? id : 0;

    /// <summary>Returns the live companion entity ID or atomically reserves its future ID so
    /// HeistContractRules mode 0 (crew) can precede companion creates on area entry.</summary>
    internal static uint ReserveCompanionId(Player p, HeistContractPlan plan, byte hired)
    {
        uint existing = CompanionId(p, plan, hired);
        if (existing != 0)
            return p.Area.Monsters.TryGetValue(existing, out var ally) && !ally.Dead ? existing : 0;
        if (p.Instance.HasState(CompanionSlot(plan, hired))) return 0;
        int row = ClientTables.Table("HeistNPCs")[hired].Int("MonsterVarietiesKey");
        if (Monsters.Find(row.ToString()) is not { Supported: true }) return 0;
        var reserved = p.Instance.ContentState.GetOrAdd(CompanionReservedSlot(plan, hired),
            _ => p.Instance.World.NewMonsterId().ToString());
        return uint.TryParse(reserved, out uint id) ? id : 0;
    }

    internal static async Task EntranceCrew(Player p, HeistContractPlan plan)
    {
        var instance = p.Instance;
        foreach (byte hired in plan.Wing.Crew.Distinct())
        {
            if (p.Instance != instance || p.Closed || p.LeavingArea) return;
            await Companion(p, plan, hired);
            // Do not recall a shared rogue while another member is still inside.
            if (p.Instance == instance && !p.Frames.Players().Any(peer => peer != p && peer.Instance == instance
                && !peer.Closed && !peer.LeavingArea && HeistTrip.WingAt(peer) is not null))
                await FollowRogue(p, p, CompanionId(p, plan, hired), recover: false);
        }
    }

    // Some door animations and objective-only effects have nonzero damage.
    // Keep only the rogue attacks, with their own client cooldowns. As for
    // Einhar, minimum range is measured to the player by the kit selector.
    const string VinderiExplosionArt = "Metadata/Effects/Spells/monsters_effects/league_heist/vinderi/explosion.ao";
    static readonly ConcurrentDictionary<int, byte> RegisteredContactEffects = new();

    static MonsterKitSkill[] CombatKit(Player p, MonsterCatalog.Variety type, byte level, Dictionary<uint, int> gear)
    {
        var skills = SkillsFor(p);
        var added = DamagePacket.Empty;
        void Add(DamageType damage, uint min, uint max)
        {
            if (gear.GetValueOrDefault(max) > 0) added = added.Add(damage, new(gear.GetValueOrDefault(min), gear[max]));
        }
        Add(DamageType.Physical, Stat.GlobalMinimumAddedPhysicalDamage, Stat.GlobalMaximumAddedPhysicalDamage);
        Add(DamageType.Fire, Stat.GlobalMinimumAddedFireDamage, Stat.GlobalMaximumAddedFireDamage);
        Add(DamageType.Cold, Stat.GlobalMinimumAddedColdDamage, Stat.GlobalMaximumAddedColdDamage);
        Add(DamageType.Lightning, Stat.GlobalMinimumAddedLightningDamage, Stat.GlobalMaximumAddedLightningDamage);

        // Vinderi's swing deals no damage (base_deal_no_damage); each contact sets off
        // GAHeistVinderiTriggeredExplosion, which carries the hit. Keep the swing and
        // give it the explosion's damage: its own multiplier and final modifier
        // against the same base damage, then its physical-to-fire conversion.
        int explosion = skills.EffectRow("GAHeistVinderiTriggeredExplosion");
        MonsterAttack Attack(MonsterKitSkill k, int index)
        {
            var attack = k.Attack with { SkillId = (ushort)(0x4000 + index) };
            int damageEffect = k.Effect;
            MonsterAttack? payload = null;
            if (explosion >= 0 && skills.EffectId(k.Effect) == "HeistVinderiMelee")
            {
                var swing = BossKits.AttackFor(p, type, level, k.Effect, 0);
                payload = BossKits.AttackFor(p, type, level, explosion, 0);
                double share = swing.Damage.MaxTotal > 0 ? payload.Damage.MaxTotal / swing.Damage.MaxTotal : 0;
                attack = attack with { Damage = attack.Damage.Scale(share) };
                damageEffect = explosion;
                // The explosion's own art (its row names none; the effect file sits by Vinderi's).
                MinionContactArt[k.Effect] = VinderiExplosionArt;
                RegisteredContactEffects[k.Effect] = 0;
            }
            if (!added.IsZero)
            {
                int rank = skills.MonsterEffectLevel(damageEffect, level);
                double effectiveness = skills.DamageCoefficients(damageEffect, rank).Added / 10000d;
                attack = attack with { Damage = attack.Damage.Add(added.Scale(effectiveness)) };
            }
            return payload is null ? attack : BossKits.ApplyNativeConversion(attack with
            {
                SkillPhysicalToFire = payload.SkillPhysicalToFire,
                SkillPhysicalToCold = payload.SkillPhysicalToCold,
                SkillPhysicalToLightning = payload.SkillPhysicalToLightning,
            }) with { SkillPhysicalToFire = 0, SkillPhysicalToCold = 0, SkillPhysicalToLightning = 0 };
        }

        return [.. BossKits.KitFromEffects(p, type, level, type.GrantedEffects ?? [])
            .Where(k => !k.Attack.Damage.IsZero && skills.EffectId(k.Effect) is
                "MPWHeistLockpickerDaggerToss" or "MPWHeistLockpickerDaggerTossFan"
                or "MPSHeistNilesSpellProjectile" or "GSHeistNilesPulse" or "HeistHuckMelee"
                or "HeistTibbsMelee1" or "HeistTibbsMelee2" or "HeistTibbsMelee3" or "HeistTibbsMelee4" or "GAHeistTibbsSlam"
                or "HeistNenetMeleeArrow" or "HeistNenetMeleeArrowFan" or "HeistVinderiMelee"
                or "HeistTullinaMelee" or "Melee2HeistTullina"
                or "MPSHeistGiannaSpellProjectile" or "MPSHeistGiannaSpellProjectile2" or "MMSHeistIslaMortar"
                or "HeistSpecialCharMelee")
            .Select((k, i) => k with { MinRange = 0, Attack = Attack(k, i) })];
    }

    static async Task Companion(Player player, HeistContractPlan plan, byte hired, (int X, int Y)? spawnAt = null)
    {
        var instance = player.Instance;
        string slot = CompanionSlot(plan, hired);
        if (instance.HasState(slot)) return;
        // A rogue on more than one wing of a Grand Heist is one rogue: the one
        // already out (it came along from the entrance) takes this wing's slot.
        foreach (var other in HeistTrip.Current(player)?.Wings ?? [])
            if (other.WingIndex != plan.WingIndex && CompanionId(player, other, hired) is uint shared && shared != 0
                && player.Area.Monsters.TryGetValue(shared, out var rogue) && !rogue.Dead)
            {
                instance.SetState(slot);
                instance.ContentState[slot] = shared.ToString();
                return;
            }
        int row = ClientTables.Table("HeistNPCs")[hired].Int("MonsterVarietiesKey");
        if (Monsters.Find(row.ToString()) is not { Supported: true } type) return;
        byte level = (byte)Math.Clamp(plan.AreaLevel + HeistCrew.Bonus(player, plan, Stat.HeistContractNpcLevelPlus, hired), 1, 100);
        Dictionary<uint, int> gear = plan.Wing.Crew.Contains(hired)
            ? HeistCrew.Combat(player, plan, escaping: false, hired) : [];
        var kit = CombatKit(player, type, level, gear);
        // Kurai's finale, the job actions, Huck's warcry and Vinderi's triggered explosion are Actor skills, never
        // selectable attacks. The job actions are the client's HeistLockPick channel (it times and draws the job bar
        // and takes the 2 s hit setback) and the ram through a strength door (HeistJobs.IsJobSkill).
        var skills = SkillsFor(player);
        List<GrantedSkill> actor = [.. BossKits.SkillsOf(player, type, level, kit)];
        int added = 0;
        void Grant(int effect)
        {
            if (skills.FindByRow((ushort)(0x4000 + kit.Length + added), effect, skills.MonsterEffectLevel(effect, level)) is { } granted)
            {
                actor.Add(granted);
                added++;
            }
        }
        if (plan.Quest?.Index == 33 && hired == 10 && type.Row == 8776) Grant(HeistQuest.KuraiExecute);
        foreach (int effect in type.GrantedEffects ?? [])
            if (HeistJobs.IsJobSkill(effect) || IsHuckCry(player, effect)) Grant(effect);
        // Vinderi's swing sets off his triggered explosion where it lands: the
        // client draws it only as that granted skill's triggered action.
        int explosion = skills.EffectRow("GAHeistVinderiTriggeredExplosion");
        if (explosion >= 0 && (type.GrantedEffects ?? []).Contains(explosion))
        {
            ushort explosionSkill = (ushort)(0x4000 + kit.Length + added);
            Grant(explosion);
            if (actor.Count > 0 && actor[^1].Id == explosionSkill)
                foreach (var k in kit)
                    if (skills.EffectId(k.Effect) == "HeistVinderiMelee")
                    {
                        MinionContactSkill[k.Effect] = explosionSkill;
                        RegisteredContactEffects[k.Effect] = 0;
                    }
        }
        uint presetId = ReserveCompanionId(player, plan, hired);
        await SpawnRogue(player, slot, type, level, gear, kit, spawnAt ?? player.Walk.Position(AreaTime(player)), added > 0 ? actor : null, presetId);
    }

    static Task<uint> SpawnRogue(Player player, string slot, MonsterCatalog.Variety type, byte level,
        Dictionary<uint, int> gear, MonsterKitSkill[] kit, (int X, int Y) site, IReadOnlyList<GrantedSkill>? actor = null,
        uint presetId = 0)
    {
        var instance = player.Instance;
        var at = player.Layout.Near(site);
        return SpawnMonster(presetId, player, type, level, MonsterRarity.Normal, at.X, at.Y, friendly: true, unrisen: false,
            instanceOwned: true, nonBlocking: true, ownedCurrent: () => ReferenceEquals(instance, player.Instance),
            ownedAdmission: () => instance.SetState(slot),
            owned: (id, m) =>
            {
                m.AlliedFighter = kit.Length > 0;
                // Keep the rogue hit path (including base critical chance)
                // even when no equipment bonuses apply.
                m.SetTemporaryStats(AllyEquipment, gear);
                m.Aggro = true;
                m.DamageImmune = true;
                m.NoRewards = true;
                instance.ContentState[slot] = id.ToString();
            },
            ownedKit: kit, ownedSkills: actor);
    }

    // The introduction and the wing are disconnected. Use the same follow limits
    // as Einhar. Only the instance runner moves the rogue, even if the signer leaves.
    public static async Task Follow(Player player, double dt)
    {
        if (player.Closed || player.LeavingArea || player.Paused || !IsMonsterRunner(player)
            || HeistTrip.Current(player) is not { } run) return;
        await HeistJobs.Tick(player);
        if (player.Frames.MemberCount == 1)
        {
            if (player.PlayerLife == 0) return;
            if (HeistTrip.WingAt(player) is { } wing)
            {
                ObserveWing(player, wing.WingIndex);
                await FollowCrew(player, player, wing, dt);
            }
            else if (LastWing(player, run) is { } left)
            {
                // The escape route leads out of the wing into the entrance (or a
                // Grand Heist's bypass hall). The crew of the last wing comes
                // along: a rogue far away is put beside the player, then follows.
                int place = 0;
                foreach (byte hired in Watch(player, left).Following)
                    await FollowRogue(player, player, CompanionId(player, left, hired), false, place++);
            }
            else await Muster(player, player, run);
            return;
        }
        var party = player.Frames.Players();
        bool anyWing = false;
        int activeWing = -1;
        foreach (var plan in run.Wings)
        {
            Player? leader = null;
            foreach (var member in party)
            {
                if (member.PlayerLife == 0 || member.LeavingArea || member.Closed
                    || HeistTrip.WingAt(member)?.WingIndex != plan.WingIndex) continue;
                leader ??= member;
                if (HeistTrip.IsOwner(member)) { leader = member; break; }
            }
            if (leader is not null)
            {
                anyWing = true;
                activeWing = plan.WingIndex;
                await FollowCrew(player, leader, plan, dt);
            }
            else if (Watches.TryGetValue(player.Instance, out var duties)
                && duties.TryGetValue(plan.WingIndex, out var idle) && !idle.Observers.IsEmpty)
            {
                Release(idle);
            }
        }
        if (anyWing)
        {
            ObservedWing.GetValue(player.Instance, static _ => new(-1)).Value = activeWing;
            return;
        }
        Player? entranceLeader = null;
        foreach (var member in party)
        {
            if (member.PlayerLife == 0 || member.LeavingArea || member.Closed) continue;
            entranceLeader ??= member;
            if (HeistTrip.IsOwner(member)) { entranceLeader = member; break; }
        }
        if (entranceLeader is null) return;
        if (LastWing(player, run) is { } escaped)
        {
            int place = 0;
            foreach (byte hired in Watch(player, escaped).Following)
                await FollowRogue(player, entranceLeader, CompanionId(player, escaped, hired), false, place++);
        }
        else await Muster(player, entranceLeader, run);
    }

    // A contract starts in the entrance, a record of no wing: the crew comes
    // out beside the player and walks along to the wing (every wing's crew in
    // a Grand Heist, each rogue once).
    static async Task Muster(Player player, Player leader, HeistContractPlan run)
    {
        var instance = player.Instance;
        HashSet<uint> following = [];
        foreach (var plan in run.Wings)
            foreach (byte hired in Watch(player, plan).Following)
            {
                await Companion(player, plan, hired, leader.Walk.Position(AreaTime(player)));
                if (instance != player.Instance || player.LeavingArea || player.Closed
                    || instance != leader.Instance || leader.LeavingArea || leader.Closed) return;
                if (CompanionId(player, plan, hired) is uint id && following.Add(id))
                    await FollowRogue(player, leader, id, false, following.Count - 1);
            }
    }

    static async Task FollowCrew(Player player, Player leader, HeistContractPlan plan, double dt)
    {
        var instance = player.Instance;
        var duty = Watch(player, plan);
        // An active wing can outlive its module without another PlayerEntered.
        bool Current() => instance == player.Instance && !player.LeavingArea && !player.Closed;
        if (!duty.Recovered)
        {
            if (!duty.Posted && instance.HasState(Posted(plan))) await Populate(player, plan, false);
            if (!Current()) return;
            if (duty.Waves is null && instance.ContentState.ContainsKey(Alarm(plan))) await Populate(player, plan, true);
            if (!Current()) return;
        }
        // The signer may have left partway through broadcasting the alarm.
        if (duty.Waves is not null && !duty.Alerted) await Alert(player, plan);
        if (!Current()) return;
        SupportCrew(player, plan, duty, dt);
        await Step(player, plan, duty, dt);
        if (instance != player.Instance || instance != leader.Instance || player.LeavingArea || leader.LeavingArea) return;
        int place = 0;
        foreach (byte hired in duty.Following)
        {
            uint id = CompanionId(player, plan, hired);
            if (id != 0 && player.Area.Monsters.TryGetValue(id, out var ally) && !ally.Dead) Observe(leader, plan, id, ally);
            await FollowRogue(player, leader, id, !duty.Recovered, place++);
        }
        duty.Recovered = true;
    }

    // Each rogue keeps its own place in a flock behind the leader (see Slot).
    // Combat (a minion attack or a locked target) and a job (BusyUntil) take it
    // out of formation; once they end, the same check walks it back to its place.
    static async Task FollowRogue(Player player, Player leader, uint id, bool recover, int place = 0)
    {
        var instance = player.Instance;
        if (id == 0 || !player.Area.Monsters.TryGetValue(id, out var ally) || ally.Dead) return;
        double now = AreaTime(player);
        if (recover) await HeistJobs.Recover(player, id, ally);
        SetAllyLeader(ally, leader);
        MatchPace(player, leader, id, ally);
        // This follow walks the rogue; the AI's surround of the player would walk it elsewhere.
        ally.ContentFollows = true;
        if (now < ally.BusyUntil || player.Minions.Attacks.ContainsKey(id)) return;
        ally.Aggro = true;
        var from = ally.Walk.Position(now);
        var at = leader.Walk.Position(now);
        int dx = at.X - from.X, dy = at.Y - from.Y;
        bool jump = dx * dx + dy * dy > CatchUpRange * CatchUpRange;
        // The place is worked out at the end of the leader's current walk, so a
        // rogue walks once to where it will stand instead of chasing a point
        // that moves every tick.
        var (end, places) = Slot(leader, now, place);
        if (SlotStand(player, ally, end, places) is not { } to) return;
        bool moving = ally.Walk.Moving(now);
        int sx = to.X - from.X, sy = to.Y - from.Y;
        // Deadbands: a rogue at its place stays put, and a walk still ending
        // near the place goes on, so small moves of the place cause no new walk.
        if (!jump && !moving && sx * sx + sy * sy <= SlotDeadband * SlotDeadband) return;
        var heading = ally.Walk.SearchedFor;
        int hx = to.X - heading.X, hy = to.Y - heading.Y;
        bool stale = hx * hx + hy * hy > RetargetRange * RetargetRange;
        if (!jump && (moving && !stale || MinionTargetLocked(player, id, ally, from, at, now) is not null)) return;
        if (Unstick(player, ally, from) is { } free)
        {
            await PlaceRogue(player, id, ally, free, now, "is moved off a blocked cell to");
            return;
        }
        await SendWorldRecord(player, id, () =>
        {
            if (!ReferenceEquals(instance, player.Instance) || ally.Dead || player.LeavingArea) return null;
            ally.LastTarget = null;
            if (jump) return PlaceRecord(id, ally, to, now);
            ally.Walk.Order(to.X, to.Y, now);
            // A normal monster's search (100 expansions, as the client's) finds no way round a
            // long wall: rather than ordering the same failed walk every tick, a rogue far from
            // the leader is put in its place, as if it had caught up. One already close stays.
            if (ally.Walk.Destination == from)
                return dx * dx + dy * dy > FarFromLeader * FarFromLeader ? PlaceRecord(id, ally, to, now) : null;
            return InstanceProtocol.ActionStarted(id, from.X, from.Y, to.X, to.Y, 0x2909, 0xffff, player.MonsterOrderFlags);
        }, $"Heist rogue 0x{id:x} follows to ({to.X}, {to.Y})");
    }

    // A rogue walks at the leader's current speed (buffs, flasks and slows
    // included) at all times, also on its way to a job, as an area stat buff of
    // base_movement_velocity_+%: the monster walk reads that stat (MovementPct;
    // movement_velocity_+% alone changes nothing) and sends the client the
    // resulting movement_velocity_+%, so both keep the same pace. The buff makes
    // up the difference from the rogue's own speed after its other movement
    // stats (Huck's Combat-Ready, gear). A string owner survives a module reload.
    const string FollowPace = "Heist.FollowPace";

    // Formation (Estimated: no client or wiki source gives the crew's follow
    // offsets; the user asked for about 10 cells back and 10 to the side, like
    // a flock behind its leader). Place 0 is back-left, 1 back-right, then each
    // further pair one row further back and wider, so no two rogues share a cell.
    const int SlotBack = 10, SlotSide = 10, SlotRowBack = 8, SlotRowSide = 6;
    // A rogue within this many cells of its place counts as in place, and a walk
    // whose end is within RetargetRange of the place is not re-ordered.
    const int SlotDeadband = 5, RetargetRange = 8;
    // A walk that finds no way to the place puts the rogue there only from this
    // far from the leader (the old follow's stop distance).
    const int FarFromLeader = 50;
    // The leader's walking direction counts once the walk leads this many cells.
    const int HeadingMin = 4;
    // A place cut short by a wall is used only this far from the leader.
    const int SlotRoom = 6;

    // The leader's last walking direction. Standing and attacking keep it, so
    // the flock does not swing round when the leader turns to cast.
    static readonly ConditionalWeakTable<Player, StrongBox<(int X, int Y)>> Headings = new();

    static (int X, int Y) Heading(Player leader, double now)
    {
        var box = Headings.GetOrCreateValue(leader);
        var at = leader.Walk.Position(now);
        var end = leader.Walk.Moving(now) ? leader.Walk.Destination : at;
        int dx = end.X - at.X, dy = end.Y - at.Y;
        if (dx * dx + dy * dy >= HeadingMin * HeadingMin) box.Value = (dx, dy);
        else if (box.Value == default) box.Value = leader.Walk.Facing(now);
        return box.Value == default ? (0, 1) : box.Value;
    }

    // Where this rogue stands behind the leader: behind the end of the leader's
    // current walk (returned too) along its walking direction. Its own place
    // first, then straight behind and the other side, for when walls cut it off.
    static ((int X, int Y) End, (int X, int Y)[] Places) Slot(Player leader, double now, int place)
    {
        var at = leader.Walk.Position(now);
        var end = leader.Walk.Moving(now) ? leader.Walk.Destination : at;
        var (hx, hy) = Heading(leader, now);
        double len = Math.Sqrt((double)hx * hx + (double)hy * hy);
        double ux = hx / len, uy = hy / len;
        int row = place / 2, side = place % 2 == 0 ? -1 : 1;
        double back = SlotBack + SlotRowBack * row, wide = (SlotSide + SlotRowSide * row) * side;
        // Back is against the heading; the side is its perpendicular (-uy, ux).
        (int X, int Y) At(double across) =>
            ((int)Math.Round(end.X - ux * back - uy * across), (int)Math.Round(end.Y - uy * back + ux * across));
        return (end, [At(wide), At(0), At(-wide)]);
    }

    // The rogue's place on its leader's side of walls: the line from where the
    // leader stops to each place in turn is cut at the first cell the rogue cannot
    // stand on, and the first cut that leaves room from the leader and fits is
    // used. With none, the nearest cell that fits by the cut of its own place.
    static (int X, int Y)? SlotStand(Player player, SpawnedMonster ally, (int X, int Y) leader, (int X, int Y)[] places)
    {
        var (w, h) = Grid(player);
        int size = RogueSize(ally);
        var blockers = player.StationaryBlockers;
        foreach (var place in places)
        {
            var spot = Cut(ally, leader, place);
            int dx = spot.X - leader.X, dy = spot.Y - leader.Y;
            if (dx * dx + dy * dy >= SlotRoom * SlotRoom && CollisionEscape.Clear(spot, w, h, ally.Walk.Floor, blockers, size)) return spot;
        }
        return RogueStand(player, ally, Cut(ally, leader, places[0]));
    }

    // The last floor cell on the line from a toward b (b itself when the whole line is floor).
    static (int X, int Y) Cut(SpawnedMonster ally, (int X, int Y) a, (int X, int Y) b)
    {
        int dx = Math.Abs(b.X - a.X), dy = -Math.Abs(b.Y - a.Y), sx = a.X < b.X ? 1 : -1, sy = a.Y < b.Y ? 1 : -1;
        int err = dx + dy, x = a.X, y = a.Y;
        var last = a;
        while (x != b.X || y != b.Y)
        {
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x += sx; }
            if (e2 <= dx) { err += dx; y += sy; }
            if (!ally.Walk.Floor(x, y)) return last;
            last = (x, y);
        }
        return last;
    }

    static void MatchPace(Player player, Player leader, uint id, SpawnedMonster ally)
    {
        if (ally.Variety is not { MovementSpeed: > 0 } variety || leader.Walk.Speed <= 0) return;
        // Stats built by frame still hold the previous buff until the frame's
        // build: reading them now counts a change twice and the pace swings
        // every tick (each change restarts the walk, so the rogue never gets
        // anywhere and is put beside the player instead).
        if (ally.StatsByFrame && ally.StatsDirty) return;
        int had = player.Area.StatBuff(new(id), FollowPace)?.GetValueOrDefault(Stat.BaseMovementVelocityPlusPct) ?? 0;
        double own = MonsterSpeedRoll.Factor(ally.SpeedRoll) * variety.MovementSpeed;
        int total = (int)Math.Round((leader.Walk.Speed / own - 1) * 100);
        int pace = Math.Clamp(total - (ally.Effects.MovementPct - had), -90, 1000);
        if (Math.Abs(pace - had) < 2 && (pace != 0 || had == 0)) return;
        if (pace == 0) player.Area.RemoveStatBuff(new(id), FollowPace);
        else player.Area.SetStatBuff(new(id), FollowPace, new Dictionary<uint, int> { [Stat.BaseMovementVelocityPlusPct] = pace });
    }

    // The rogue's body (object_size - 1) stands on a cell its own walk grid
    // allows: the terrain's clearance for its size and no closed door or other
    // barrier cell, the same test its server walk uses (NewMonsterWalk).
    static int RogueSize(SpawnedMonster ally) => Math.Max(0, LivingCollision.Size(ally));

    static (int W, int H) Grid(Player player) =>
        (player.Layout.GridW > 0 ? player.Layout.GridW : 4096, player.Layout.GridH > 0 ? player.Layout.GridH : 4096);

    // Beyond this many cells from the player the follow puts the rogue beside
    // the player instead of walking (Estimated: no client source).
    internal const int CatchUpRange = 120;

    // The nearest cell to a spot where the rogue fits beside the objects, on the
    // spot's side of any wall or closed door: the straight line from the spot to
    // it stays on the rogue's floor. Null when nothing within 20 cells fits.
    internal static (int X, int Y)? RogueStand(Player player, SpawnedMonster ally, (int X, int Y) at)
    {
        var (w, h) = Grid(player);
        int size = RogueSize(ally);
        var blockers = player.StationaryBlockers;
        (int X, int Y)? best = null;
        long nearest = long.MaxValue;
        void Try(int dx, int dy)
        {
            long d = (long)dx * dx + (long)dy * dy;
            var c = (at.X + dx, at.Y + dy);
            if (d >= nearest || !CollisionEscape.Clear(c, w, h, ally.Walk.Floor, blockers, size) || !FloorLine(ally, at, c)) return;
            best = c;
            nearest = d;
        }
        for (int r = 2; r <= 20 && (long)r * r < nearest; r++)
            for (int o = -r; o <= r; o++)
            {
                Try(-r, o);
                Try(r, o);
                Try(o, -r);
                Try(o, r);
            }
        return best;
    }

    // Every cell after the first on the line from a to b is floor for the rogue.
    static bool FloorLine(SpawnedMonster ally, (int X, int Y) a, (int X, int Y) b)
    {
        int dx = Math.Abs(b.X - a.X), dy = -Math.Abs(b.Y - a.Y), sx = a.X < b.X ? 1 : -1, sy = a.Y < b.Y ? 1 : -1;
        int err = dx + dy, x = a.X, y = a.Y;
        while (x != b.X || y != b.Y)
        {
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x += sx; }
            if (e2 <= dx) { err += dx; y += sy; }
            if (!ally.Walk.Floor(x, y)) return false;
        }
        return true;
    }

    // A rogue on a cell its walk refuses (put inside a wall or a closed door)
    // cannot path out: the nearest floor cell, or null when it stands on floor.
    internal static (int X, int Y)? Unstick(Player player, SpawnedMonster ally, (int X, int Y) at)
    {
        if (ally.Walk.Floor(at.X, at.Y)) return null;
        var (w, h) = Grid(player);
        return CollisionEscape.Find(at, w, h, ally.Walk.Floor, [], 40, RogueSize(ally));
    }

    // Moves the rogue on the server and the client together (0x1b7). A rogue
    // out of the wake zone is woken first, as the wake zone's own return sends
    // 0x1a9 before the 0x1b7 (Agents/docs/protocol/07 §3 "The wake zone").
    internal static byte[] PlaceRecord(uint id, SpawnedMonster ally, (int X, int Y) to, double now)
    {
        ally.LastTarget = null;
        ally.Walk.Teleport(to.X, to.Y, now);
        var place = InstanceProtocol.Teleport(id, to.X, to.Y, worldZ: InstanceProtocol.FollowTerrainZ);
        if (!ally.Asleep) return place;
        ally.Asleep = false;
        if (ally.ActiveArea is { } area)
        {
            area.NoteMonsterMotion();
            area.Zones.NoteMoved(to.X, to.Y, Math.Max(ally.StopRange, LivingCollision.Size(ally)));
        }
        MonsterBrains.Wake(ally, now);
        return [.. InstanceProtocol.EnterWakeZone(id), .. place];
    }

    static Task<bool> PlaceRogue(Player player, uint id, SpawnedMonster ally, (int X, int Y) to, double now, string why)
    {
        var instance = player.Instance;
        return SendWorldRecord(player, id, () =>
            !ReferenceEquals(instance, player.Instance) || ally.Dead || player.LeavingArea ? null : PlaceRecord(id, ally, to, now),
            $"Heist rogue 0x{id:x} {why} ({to.X}, {to.Y})");
    }

    static string Posted(HeistContractPlan plan) => $"Heist.posted.{plan.WingIndex}";
    static string Alarm(HeistContractPlan plan) => $"Heist.waves.{plan.WingIndex}";

    // The wing's alarm has gone off (its reinforcement waves have started).
    internal static bool Alarmed(Player p, HeistContractPlan plan) => p.Instance.ContentState.ContainsKey(Alarm(plan));

    // HeistMinibossBase owns a hidden icon with a 250-cell view distance.
    // Nenet reveals it through heist_scouted. Patrol leaders without that
    // component use the ordinary monster minimap stat.
    static bool NativeScout(Guard guard) => guard.Icon > 0 && guard.Type.StateMachine?.IndexOf("heist_scouted") >= 0;

    // HeistFactionBaseRobot sets create_state_bot_buff_2 to attach SkitterbotAttached.ao onto skitter_attachment.
    // RobotSkitterbot (the skitterbot itself, state skitterbot=1) and RobotSpider have no skitter_attachment socket.
    static bool SupportsBotBuff(MonsterCatalog.Variety type) =>
        type.StateMachine is { } sm && sm.IndexOf("bot_buff") >= 0
        && sm.IndexOf("skitterbot") < 0
        && !type.Id.EndsWith("/RobotSpider", StringComparison.OrdinalIgnoreCase);

    static MonsterCatalog.Variety Initial(Guard guard, bool reinforcement)
    {
        var type = guard.Type;
        if (type.StateMachine is not { } state) return type;
        if (guard.Patrol) state = state.Set("patrolling", 1);
        if (NativeScout(guard)) state = state.Set("heist_scouted", 1);
        // The caster's spawned hook lights up a reinforcement on creation.
        // A posted caster instead toggles the effect when it enters combat.
        if (reinforcement)
        {
            state = state.Set("spawned", 1).Set("heist_alert", 1).Set("fight", 2);
            if (SupportsBotBuff(type)) state = state.Set("bot_buff", 2);
        }
        return ReferenceEquals(state, type.StateMachine) ? type : type with { StateMachine = state };
    }

    static bool Caster(int row) => row is 8813 or 8819 or 8823;

    // One wing can enter lockdown while the party is still exploring another.
    // NPCAlliesBase brightens the rogue's light at 2. HeistMonsterBase wakes at 1.
    public static async Task Alert(Player player, HeistContractPlan plan, bool abandoned = false)
    {
        var instance = player.Instance;
        var duty = Watch(player, plan);
        foreach (var hired in duty.Following)
        {
            if (instance != player.Instance || player.LeavingArea || player.Closed) return;
            uint id = CompanionId(player, plan, hired);
            if (!player.Area.Monsters.TryGetValue(id, out var ally) || ally.Dead) continue;
            if (abandoned) await SetMonsterStateAsync(player, id, ally, "abandoned", 1);
            else await SetMonsterStateAsync(player, id, ally, "heist_alert", 2);
        }
        if (abandoned) return;
        foreach (var (id, guard) in duty.Roster)
        {
            if (instance != player.Instance || player.LeavingArea || player.Closed) return;
            if (!player.Area.Monsters.TryGetValue(id, out var m) || m.Dead || m.States is not { } state
                || state.TryGet("spawned", out int spawned) && spawned == 1) continue;
            await SetMonsterStateAsync(player, id, m, SupportsBotBuff(guard.Type)
                ? [("heist_alert", 1), ("fight", 2), ("patrolling", 0), ("bot_buff", 2), ("alert_visuals", Caster(guard.Type.Row) ? 1 : 0)]
                : [("heist_alert", 1), ("fight", 2), ("patrolling", 0), ("alert_visuals", Caster(guard.Type.Row) ? 1 : 0)]);
        }
        duty.Alerted = duty.Posted;
    }

    // Read the committed swing so a cancelled cast, a sleeping actor or a
    // runner change cannot strand temporary effects on the replayed monster.
    static async Task Visuals(Player player, Duty duty)
    {
        var instance = player.Instance;
        double now = AreaTime(player);
        foreach (var (id, guard) in duty.Roster)
        {
            if (instance != player.Instance || player.LeavingArea || player.Closed) return;
            if (!player.Area.Monsters.TryGetValue(id, out var m) || m.Dead)
            {
                duty.Roster.TryRemove(id, out _);
                continue;
            }
            if (m.States is not { } states) continue;
            int row = guard.Type.Row;
            if (duty.Waves is null && states.TryGet("fight", out int fight))
            {
                bool active = m.Aggro && !m.Asleep;
                int next = active ? 2 : 0;
                if (fight != next)
                    await SetMonsterStateAsync(player, id, m, [("fight", next), ("alert_visuals", active && Caster(row) ? 1 : 0)]);
            }
            if (row is not (8832 or 8834 or 8935 or 8951)) continue;
            if (instance != player.Instance || player.LeavingArea || player.Closed) return;
            int? effect = !m.Asleep && m.SwingGeneration == m.ActionGeneration && m.SwingOrderedAt <= now && m.BusyUntil > now
                ? m.Attack?.Effect : null;
            // ScienceUnarmedGasTime leaves the gas leak until death. The Pyre
            // sweep and Crucible buildup belong only to their casting action.
            if (row is 8832 or 8834 && effect == 8185)
                await SetMonsterStateAsync(player, id, m, "enraged", 2);
            else if (row == 8935)
                await SetMonsterStateAsync(player, id, m, "beaming", effect == 8192 ? 1 : 0);
            else if (row == 8951)
                await SetMonsterStateAsync(player, id, m, "ping_epk", effect is 9703 or 9705 or 9707 ? 1 : 0);
        }
    }

    // A rogue calls the fight when the wing's guards first turn on the party
    // and again when none is left fighting (HeistCombatStart/End, chance and
    // Timer in HeistJobs.Say). Estimated: one rogue speaks, picked at random.
    static async Task Callout(Player player, HeistContractPlan plan, Duty duty)
    {
        bool fighting = duty.Roster.Keys.Any(id =>
            player.Area.Monsters.TryGetValue(id, out var m) && !m.Dead && m.Aggro && !m.Asleep);
        if (fighting == duty.Fighting) return;
        duty.Fighting = fighting;
        var speakers = duty.Following.Select(hired => (hired, id: CompanionId(player, plan, hired)))
            .Where(s => s.id != 0 && player.Area.Monsters.TryGetValue(s.id, out var ally) && !ally.Dead).ToArray();
        if (speakers.Length == 0) return;
        var (rogue, rogueId) = speakers[AreaRng(player).Next(speakers.Length)];
        await HeistJobs.Say(player, plan, rogue, rogueId, fighting ? HeistJobs.CombatStartLine : HeistJobs.CombatEndLine);
    }

    sealed class Duty
    {
        public readonly byte[] Hired, Following;

        public Duty(HeistContractPlan plan, byte? introduction = null)
        {
            Hired = plan.Wing.Crew.Distinct().ToArray();
            Following = introduction is byte recruit && !Hired.Contains(recruit) ? [.. Hired, recruit] : Hired;
        }

        public readonly ConcurrentDictionary<uint, Guard> Roster = new();
        public Guard[][]? Waves;
        public int Next;
        public double Remaining, Walk, Refresh, NextVisual;
        public bool Reverse, Recovered, Posted, Alerted, Fighting;
        public Support[]? Crew;
        // The rogues' hit observers, by rogue id (see Observe).
        public readonly ConcurrentDictionary<uint, Observed> Observers = new();
    }

    sealed record Observed(Player Owner, SpawnedMonster Body, IDisposable Token);

    static readonly ConditionalWeakTable<InstanceState, ConcurrentDictionary<int, Duty>> Watches = new();
    // The wing whose rogues are observed now, per instance (-1: none).
    static readonly ConditionalWeakTable<InstanceState, StrongBox<int>> ObservedWing = new();

    // Guards see a rogue for its whole time in the wing, not only while it
    // works a job: NPCAlliesBase.ot makes the rogues team 1 monsters with a
    // LifeMultiplier of 400 and HeistNPCLifeRegen, meant to be hit. The rogue
    // keeps DamageImmune and never dies (set_cannot_die = 1 there). Unknown:
    // what retail does to a rogue at low life. NPCAlliesBase declares a
    // server-set damage_penalty state and Huck, Tibbs and Vinderi have
    // basic_action FleeFaceTarget, with no source for either's trigger, so
    // no downed, flee or cannot-die state is built. A hit outside a job does
    // nothing; HeistJobs.Contact sets back a running job.
    // Registering again only when the owner or the body changes keeps the
    // per-tick call free of allocations.
    internal static void Observe(Player owner, HeistContractPlan plan, uint id, SpawnedMonster ally)
    {
        var observers = Watch(owner, plan).Observers;
        if (observers.TryGetValue(id, out var current) && current.Owner == owner && current.Body == ally) return;
        var instance = owner.Instance;
        var next = new Observed(owner, ally, ObserveAllyHits(owner, id, ally,
            (attacker, now) => HeistJobs.Contact(instance, id, attacker, now)));
        // A new registration for the same id already retired the old token.
        if (observers.TryGetValue(id, out var old)) old.Token.Dispose();
        observers[id] = next;
    }

    static void Release(Duty duty)
    {
        foreach (var (id, observed) in duty.Observers)
            if (duty.Observers.TryRemove(id, out _)) observed.Token.Dispose();
    }

    static HeistContractPlan? LastWing(Player player, HeistContractPlan run) =>
        ObservedWing.TryGetValue(player.Instance, out var last) && last.Value >= 0
            ? run.Wings.FirstOrDefault(w => w.WingIndex == last.Value) : null;

    // Moving to another wing ends the last one's observers.
    static void ObserveWing(Player player, int wing)
    {
        var current = ObservedWing.GetValue(player.Instance, static _ => new(-1));
        if (current.Value == wing) return;
        if (current.Value >= 0 && Watches.TryGetValue(player.Instance, out var duties)
            && duties.TryGetValue(current.Value, out var last))
            Release(last);
        current.Value = wing;
    }

    // A hot reload drops the callbacks into this module.
    internal static void ReleaseObservers()
    {
        foreach (var (_, duties) in Watches)
            foreach (var (_, duty) in duties) Release(duty);
        foreach (var (_, wing) in ObservedWing) wing.Value = -1;
        foreach (int effect in RegisteredContactEffects.Keys)
            if (RegisteredContactEffects.TryRemove(effect, out _))
            {
                MinionContactArt.TryRemove(effect, out _);
                MinionContactSkill.TryRemove(effect, out _);
            }
    }

    // A patrol member is a patrol only, never also a guard: the game rolls patrols and
    // guards as separate kinds (heist_patrols_are_* / heist_guards_are_*, *_patrol_damage
    // vs *_guarding_monsters_damage), so its kill alert takes the patrol stat alone.
    internal static uint? KillAlertStat(Player p, HeistContractPlan plan, uint id) =>
        id != 0 && Watches.TryGetValue(p.Instance, out var duties) && duties.TryGetValue(plan.WingIndex, out var duty)
            && duty.Roster.TryGetValue(id, out var guard)
            ? guard.Patrol ? Stat.HeistContractAlertLevelFromPatrolsPlusPct : Stat.HeistContractAlertLevelFromGuardsPlusPct
            : null;

    static Duty Watch(Player p, HeistContractPlan plan) =>
        Watches.GetOrCreateValue(p.Instance).GetOrAdd(plan.WingIndex,
            static (_, state) => new(state.plan, HeistProgress.Accompanying(state.p)), (p, plan));

    // Give idle patrols a short beat within their room. Never cross a job
    // barrier, move a sleeping monster, or override combat or a pending attack.
    static async Task March(Player p, Duty duty)
    {
        var instance = p.Instance;
        double now = AreaTime(p);
        duty.Reverse = !duty.Reverse;
        foreach (var (id, post) in duty.Roster)
        {
            if (p.Closed || p.LeavingArea || instance != p.Instance || duty.Waves is not null) return;
            if (!post.Patrol || !p.Area.Monsters.TryGetValue(id, out var m) || m.Dead) continue;
            bool Idle() => m.Hostile && !m.Aggro && !m.Asleep && !m.Dead && m.BusyUntil <= now
                && m.Target is null && !m.Walk.Moving(now);
            if (!Idle()) continue;
            var from = m.Walk.Position(now);
            int dx = post.X + (duty.Reverse ? -14 : 14) - from.X, dy = post.Y - from.Y;
            int steps = Math.Max(Math.Abs(dx), Math.Abs(dy));
            if (steps is < 4 or > 32) continue;
            int x = from.X, y = from.Y;
            for (int i = 1; i <= steps; i++)
            {
                int cx = from.X + dx * i / steps, cy = from.Y + dy * i / steps;
                if (!p.Layout.WalkableFor(cx, cy, 1) || p.Barrier.Contains((cx, cy))) break;
                x = cx;
                y = cy;
            }
            if (Math.Max(Math.Abs(x - from.X), Math.Abs(y - from.Y)) < 4) continue;
            await SendWorldRecord(p, id, () =>
            {
                if (instance != p.Instance || p.LeavingArea || !Idle() || duty.Waves is not null) return null;
                m.Walk.Order(x, y, now);
                return InstanceProtocol.ActionStarted(id, from.X, from.Y, x, y, 0x2909, 0xffff, p.MonsterOrderFlags);
            }, null);
        }
    }

    static async Task Step(Player player, HeistContractPlan plan, Duty duty, double dt)
    {
        var instance = player.Instance;
        if ((duty.NextVisual -= dt) <= 0)
        {
            duty.NextVisual = .1;
            await Visuals(player, duty);
            if (player.Closed || player.LeavingArea || instance != player.Instance) return;
            await Callout(player, plan, duty);
            if (player.Closed || player.LeavingArea || instance != player.Instance) return;
        }
        if (duty.Waves is not { } waves)
        {
            if ((duty.Walk -= dt) > 0) return;
            duty.Walk = 3;
            await March(player, duty);
            return;
        }
        if (duty.Next >= waves.Length || (duty.Remaining -= dt) > 0) return;
        // Estimated stagger. Queue one room at a time from the target back
        // towards the exit, never another full alarm wave on host handoff.
        duty.Remaining = 0.8;
        await Spawn(player, plan, duty, waves[duty.Next], reinforcement: true);
        if (player.Closed || player.LeavingArea || instance != player.Instance) return;
        instance.ContentState[Alarm(plan)] = (++duty.Next).ToString();
    }

    static void Recover(InstanceState instance, Duty duty, Guard guard)
    {
        if (instance.ContentState.TryGetValue(guard.Slot + ".id", out var prior) && uint.TryParse(prior, out uint id))
            duty.Roster.TryAdd(id, guard);
    }

    static async Task Spawn(Player player, HeistContractPlan plan, Duty duty, IEnumerable<Guard> guards, bool reinforcement = false)
    {
        var instance = player.Instance;
        bool Current() => !player.Closed && !player.LeavingArea && ReferenceEquals(instance, player.Instance);
        // Only mark a slot on actual admission, under the same world gate that
        // checks current. Kills stay dead and a new host can finish a partial wave.
        async Task Admit(Guard guard)
        {
            bool Available() => Current() && !instance.HasState(guard.Slot);
            if (!Available())
            {
                Recover(instance, duty, guard);
                return;
            }
            var (x, y) = player.Layout.Validated((guard.X, guard.Y));
            if (Math.Abs(x - guard.X) > 20 || Math.Abs(y - guard.Y) > 20) return;
            await SpawnEncounterMonster(player, Initial(guard, reinforcement), plan.AreaLevel, guard.Rarity, x, y,
                guard.Mods, Available, id =>
                {
                    instance.SetState(guard.Slot);
                    instance.ContentState[guard.Slot + ".id"] = id.ToString();
                    duty.Roster.TryAdd(id, guard with { X = x, Y = y });
                }, guard.Icon > 0 && !NativeScout(guard) ? [(Stat.MonsterMinimapIcon, guard.Icon)] : null);
        }
        using (HoldMonstersRemaining(player))
        {
            if (player.Connection.LockstepClient) await Task.WhenAll(guards.Select(Admit));
            else foreach (var guard in guards) await Admit(guard);
        }
        if (Current()) await SendRemainingMonsters(player);
    }

    public static async Task Populate(Player player, HeistContractPlan plan, bool lockdown)
    {
        var instance = player.Instance;
        bool Current() => !player.Closed && !player.LeavingArea && ReferenceEquals(instance, player.Instance);
        if (!Current()) return;
        var duty = Watch(player, plan);
        if (lockdown)
        {
            foreach (byte hired in duty.Hired)
                if (player.Area.Monsters.TryGetValue(CompanionId(player, plan, hired), out var ally))
                    ally.SetTemporaryStats(AllyEquipment, HeistCrew.Combat(player, plan, escaping: true, hired));
            if (duty.Waves is null)
            {
                var waves = Guards(player, plan, true).GroupBy(g => g.Room).OrderByDescending(g => g.Key)
                    .Select(g => g.ToArray()).ToArray();
                lock (duty)
                {
                    if (duty.Waves is null)
                    {
                        int.TryParse(instance.ContentState.GetOrAdd(Alarm(plan), "0"), out int completed);
                        duty.Next = Math.Clamp(completed, 0, waves.Length);
                        for (int i = 0; i < duty.Next; i++)
                            foreach (var guard in waves[i]) Recover(instance, duty, guard);
                        duty.Waves = waves;
                    }
                }
            }
            await Alert(player, plan);
            return;
        }
        foreach (byte hired in duty.Following)
        {
            if (!Current()) return;
            await Companion(player, plan, hired);
        }
        if (Current()) await Spawn(player, plan, duty, Guards(player, plan, false));
        if (Current())
        {
            duty.Posted = true;
            instance.SetState(Posted(plan));
            if (duty.Waves is not null) await Alert(player, plan);
        }
    }
}
