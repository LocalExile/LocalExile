using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Gateway.Tests;

/// <summary>Regression tests for attack/skill cost efficiency, dual-wield off-hand attack speed and local speed
/// isolation, dual-wield/elemental attack ailments, Dash unmodified cast time display, and Ring3 gating.</summary>
public sealed class AttackCostAndDualWieldTests
{
    [Fact]
    public void Attack_and_skill_cost_efficiency_scale_mana_and_life_costs_and_dash_cast_time_stays_unmodified()
    {
        using var f = new Fixture();
        var player = f.Player;

        ushort heavyStrike = f.EquipGem(PlayerInventories.Weapon1, "Metadata/Items/Gems/SkillGemHeavyStrike");
        ushort fireball = f.EquipGem(PlayerInventories.Helmet, "Metadata/Items/Gems/SkillGemFireball");
        ushort dash = f.EquipGem(PlayerInventories.Boots, "Metadata/Items/Gems/SkillGemQuickstep");

        int heavyBase = f.WireStat(heavyStrike, Stat.ManaCost);
        int fireballBase = f.WireStat(fireball, Stat.ManaCost);
        Assert.True(heavyBase > 0 && fireballBase > 0);

        // 1. base_attack_skill_cost_efficiency_+% reduces Attack Mana cost, leaves Spells untouched.
        f.SetStats((Stat.BaseAttackSkillCostEfficiencyPlusPct, 100));
        int heavyHalf = (int)decimal.Round(heavyBase * 100m / 200m, 0, MidpointRounding.AwayFromZero);
        Assert.Equal(heavyHalf, f.WireStat(heavyStrike, Stat.ManaCost));
        Assert.Equal(fireballBase, f.WireStat(fireball, Stat.ManaCost));
        player.PlayerMana = 1000;
        Assert.True(Game.PayMana(player, heavyStrike, out uint paidMana, out uint paidLife));
        Assert.Equal((uint)heavyHalf, paidMana);
        Assert.Equal(0u, paidLife);

        // 2. Attack Cost Efficiency reduces BOTH Mana and Life shares under Cannibalistic Rite (unlike Mana efficiency).
        f.SetStats(
            (Stat.BaseAttackSkillCostLifeInsteadOfManaPct, 30),
            (Stat.ManaCostPlusPct, 100),
            (Stat.BaseAttackSkillCostEfficiencyPlusPct, 100));
        int doubledBase = heavyBase * 2;
        int rawLife = (int)decimal.Round(doubledBase * 30m / 100m, 0, MidpointRounding.AwayFromZero);
        int rawMana = doubledBase - rawLife;
        int effLife = (int)decimal.Round(rawLife * 100m / 200m, 0, MidpointRounding.AwayFromZero);
        int effMana = (int)decimal.Round(rawMana * 100m / 200m, 0, MidpointRounding.AwayFromZero);
        Assert.Equal(effMana, f.WireStat(heavyStrike, Stat.ManaCost));
        Assert.Equal(effLife, f.WireStat(heavyStrike, Stat.LifeCost));
        player.PlayerMana = 1000;
        player.PlayerLife = 1000;
        Assert.True(Game.PayMana(player, heavyStrike, out paidMana, out paidLife));
        Assert.Equal((uint)effMana, paidMana);
        Assert.Equal((uint)effLife, paidLife);

        // 3. Under Blood Magic, Attack Cost Efficiency still reduces the converted Life cost, while Mana efficiency does not.
        f.SetStats(
            (Stat.KeystoneBloodMagic, 1),
            (Stat.BaseAttackSkillCostEfficiencyPlusPct, 100),
            (ItemChargeCosts.ManaEfficiency, 100));
        Assert.Equal(0, f.WireStat(heavyStrike, Stat.ManaCost));
        Assert.Equal(heavyHalf, f.WireStat(heavyStrike, Stat.LifeCost));
        Assert.Equal(0, f.WireStat(fireball, Stat.ManaCost));
        Assert.Equal(fireballBase, f.WireStat(fireball, Stat.LifeCost));
        player.PlayerLife = 1000;
        Assert.True(Game.PayMana(player, heavyStrike, out paidMana, out paidLife));
        Assert.Equal(0u, paidMana);
        Assert.Equal((uint)heavyHalf, paidLife);

        // 4. Generic base_skill_cost_efficiency_+% reduces both Attacks and Spells (including Covenant native Life cost).
        f.SetStats((Stat.BaseSkillCostEfficiencyPlusPct, 100), (Stat.BaseSkillGainLifeCostPctOfManaCost, 100));
        int fireballHalf = (int)decimal.Round(fireballBase * 100m / 200m, 0, MidpointRounding.AwayFromZero);
        Assert.Equal(fireballHalf, f.WireStat(fireball, Stat.ManaCost));
        Assert.Equal(fireballHalf, f.WireStat(fireball, Stat.LifeCost));
        Assert.Equal(heavyHalf, f.WireStat(heavyStrike, Stat.ManaCost));
        Assert.Equal(heavyHalf, f.WireStat(heavyStrike, Stat.LifeCost));

        // 5. Dash's spell_cast_time_cannot_be_modified keeps cast_speed_+% = 0 and unmodified casts/sec despite cast speed.
        f.SetStats((Stat.BaseCastSpeedPlusPct, 100));
        Assert.Equal(0, f.WireStat(dash, Stat.CastSpeedPlusPct));
        Assert.Equal((int)Math.Round(100_000.0 / 150.0), f.WireStat(dash, Stat.HundredTimesCastsPerSecond));
    }

    [Fact]
    public void Dual_wield_off_hand_speed_local_isolation_ailments_and_ring3_gating_match_retail()
    {
        using var f = new Fixture();
        var player = f.Player;
        var items = Game.ItemsOf(player);

        // Equip a main-hand sword with +25% local attack speed and a plain off-hand axe, with Flicker Strike & Cleave.
        var localSpeedMod = Program.Items.Mods.ById("LocalIncreasedAttackSpeed6")!;
        var mainSword = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword5")!) with
        {
            Rarity = ItemRarity.Magic,
            Mods = [localSpeedMod.With(ModSection.Explicit, [25], Random.Shared)],
            Sockets =
            [
                new(SocketColour.White, ItemCatalog.Create(Program.Items.Find("Metadata/Items/Gems/SkillGemFlickerStrike")!)),
                new(SocketColour.White, ItemCatalog.Create(Program.Items.Find("Metadata/Items/Gems/SkillGemCleave")!)),
            ],
            Links = [1, 1],
        };
        var offAxe = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Weapons/OneHandWeapons/OneHandAxes/OneHandAxe1")!);
        items.Add(PlayerInventories.Weapon1, 0, 0, mainSword);
        items.Add(PlayerInventories.Offhand1, 0, 0, offAxe);
        player.PlayerSkillsCache = null;
        Game.RecomputePoolsAndSpeed(player);

        var gems = Game.GemSkillEffects(player);
        ushort flicker = gems.Single(g => g.Name == "Flicker Strike").Id;
        ushort cleave = gems.Single(g => g.Name == "Cleave").Id;
        var offWeapon = Game.OffhandWeaponFor(player)!;

        // 1. Main weapon's local_attack_speed_+% must NOT penalize off-hand attack speed!
        var baseStats = Game.CharacterPlayerStats(player);
        Assert.Equal(25, Game.WeaponProfileFor(player, activeSet: true).LocalAttackSpeedPct);
        Assert.Equal(baseStats[Stat.MainHandAttackSpeedPlusPct], baseStats[Stat.OffHandAttackSpeedPlusPct]);
        double baseDefaultOffSec = Game.DefaultAttackSeconds(player, AttackHand.Off, baseStats);
        Assert.Equal(DualWieldPanel.OffHandSeconds(offWeapon, baseStats[Stat.MainHandAttackSpeedPlusPct]), baseDefaultOffSec, 9);

        // 2. Ambidexterity (off_hand_attack_speed_+%_while_dual_wielding = 30%) speeds up off-hand default, alternating,
        //    and averaged dual-wield (Cleave) attacks without affecting main hand!
        double baseFlickerMain = Game.SupportedAttackSeconds(player, flicker, AttackHand.Main);
        double baseFlickerOff = Game.SupportedAttackSeconds(player, flicker, AttackHand.Off);
        double baseCleaveBoth = Game.SupportedAttackSeconds(player, cleave, AttackHand.Both);

        f.SetStats((Stat.OffHandAttackSpeedPlusPctWhileDualWielding, 30));
        Game.RecomputePoolsAndSpeed(player);
        var ambiStats = Game.CharacterPlayerStats(player);
        Assert.Equal(10, ambiStats[Stat.MainHandAttackSpeedPlusPct]);
        Assert.Equal(43, ambiStats[Stat.OffHandAttackSpeedPlusPct]); // (1 + 0.30) * 1.10 - 1 = 43%
        Assert.True(Game.DefaultAttackSeconds(player, AttackHand.Off, ambiStats) < baseDefaultOffSec);
        Assert.Equal(baseFlickerMain, Game.SupportedAttackSeconds(player, flicker, AttackHand.Main), 9);
        Assert.True(Game.SupportedAttackSeconds(player, flicker, AttackHand.Off) < baseFlickerOff);
        Assert.True(Game.SupportedAttackSeconds(player, cleave, AttackHand.Both) < baseCleaveBoth);
        Assert.True(f.WireStat(flicker, Stat.OffHandAttackSpeedPlusPct) > f.WireStat(flicker, Stat.MainHandAttackSpeedPlusPct));
        Assert.True(f.WireStat(cleave, Stat.OffHandAttackSpeedPlusPct) > f.WireStat(cleave, Stat.MainHandAttackSpeedPlusPct));

        // Also verify StatConditions keeps off_hand_attack_speed_+%_while_dual_wielding on its own key (DedicatedConsumers).
        Assert.Null(StatConditions.Fold("off_hand_attack_speed_+%_while_dual_wielding", name => Program.Stats.Key(name) is not null));

        // 3. main_hand_damage_+%_while_dual_wielding (Ambidexterity 60%) scales main-hand ailments, NOT off-hand ailments!
        var physRaw = DamagePacket.Of(DamageType.Physical, 100, 100);
        int MainHandBleed(bool withAmbi, string hand) => AilmentPanelStats.Compute(new(hand, Spell: false, Melee: true), physRaw, new(), k => k switch
        {
            Stat.MainHandWeaponType => 0,
            Stat.OffHandWeaponType => 7,
            Stat.IsDualWielding => 1,
            Stat.MainHandDamagePlusPctWhileDualWielding => withAmbi ? 60 : 0,
            _ => 0,
        }).First(r => r.Stat == Stat.Of($"maximum_bleeding_damage_to_deal_per_minute_from_non_critical_{hand}_damage")).Value;
        int baseMhBleed = MainHandBleed(false, "main_hand");
        Assert.Equal((int)Math.Round(baseMhBleed * 1.6), MainHandBleed(true, "main_hand"));
        Assert.Equal(MainHandBleed(false, "off_hand"), MainHandBleed(true, "off_hand"));

        // 4. elemental_damage_with_attack_skills_+% scales attack Ignite AND DamageStats.AttackIncrease, NOT spell Ignite!
        var fireRaw = DamagePacket.Of(DamageType.Fire, 100, 100);
        int AttackEle(uint k) => k == Stat.ElementalDamageWithAttackSkillsPlusPct ? 50 : 0;
        int IgniteMax(string hand, bool spell, Func<uint, int> get) => AilmentPanelStats.Compute(new(hand, Spell: spell), fireRaw, new(), get)
            .First(r => r.Stat == Stat.Of($"maximum_ignite_damage_to_deal_per_minute_from_non_critical_{hand}_damage")).Value;
        Assert.Equal((int)Math.Round(IgniteMax("main_hand", false, _ => 0) * 1.5), IgniteMax("main_hand", false, AttackEle));
        Assert.Equal(IgniteMax("spell", true, _ => 0), IgniteMax("spell", true, AttackEle));
        Assert.Equal(50, DamageStats.AttackIncrease(AttackEle, DamageType.Fire, melee: true), 9);

        // 5. Ring3 gating on Stat.EnableRingSlot3 (The Unseen Hand, node 43902):
        //    Without enable_ring_slot_3, manual Place into Ring3 is refused and any saved Ring3 item contributes 0 stats.
        f.SetStats();
        var ring = ItemCatalog.Create(Program.Items.Find("Metadata/Items/Rings/Ring5")!) with
        {
            Rarity = ItemRarity.Unique,
            Mods = [Program.Items.Mods.ById("DexterityUnique__3")!.With(ModSection.Explicit, [50], Random.Shared)],
        };
        items.Put(PlayerInventories.Cursor, new InventoryItem(items.NewItemId(), 0, 0, ring));
        Assert.NotNull(GameEvents.FirstInventoryRefusal(player, PlayerInventories.Ring3, ring));
        Assert.Null(items.Place(PlayerInventories.Ring3, 0, 0, Game.ShapeOf, out string why, player: player));
        Assert.Contains("enable_ring_slot_3", why, StringComparison.OrdinalIgnoreCase);

        // Even if a ring already sits in Ring3 (e.g. saved before refunding The Unseen Hand), EquipmentForStats excludes it
        // and uses cached PlainItemSum so repeated lookups add zero ItemModStats.Sum calls.
        var ringIn3 = items.Put(PlayerInventories.Ring3, new InventoryItem(items.NewItemId(), 0, 0, ring));
        Assert.DoesNotContain(Game.EquipmentForStats(player), e => e.Row == PlayerInventories.Ring3);
        long sumsBefore = ItemModStats.SumsOnThisThread;
        Assert.DoesNotContain(Game.EquipmentForStats(player), e => e.Row == PlayerInventories.Ring3);
        Assert.Equal(sumsBefore, ItemModStats.SumsOnThisThread);
        items.Remove(PlayerInventories.Ring3, ringIn3.Id);

        // Allocating The Unseen Hand (node 43902) unlocks Ring3 placement and stat contribution!
        player.Character.DescendancyNodes.Add(43902);
        Assert.Null(GameEvents.FirstInventoryRefusal(player, PlayerInventories.Ring3, ring));
        var placed = items.Place(PlayerInventories.Ring3, 0, 0, Game.ShapeOf, out _, player: player);
        Assert.NotNull(placed);
        Assert.Contains(Game.EquipmentForStats(player), e => e.Row == PlayerInventories.Ring3);
    }

    sealed class Fixture : IDisposable
    {
        readonly string path = Path.Combine(Path.GetTempPath(), $"attack-cost-dw-{Guid.NewGuid():N}.db");
        readonly IGameLogic? previousLogic = Program.GameLogicOrNull;
        readonly GameServer.Modding.IModuleLifetime? previousRules = Game.CombatLifetime;
        readonly ModuleLifetime rules = new("Game");
        readonly IDisposable statSources;
        readonly Dictionary<uint, int> overrides = [];

        internal readonly Player Player = new(new(1, "costdw", 1000, 1000, 100, 100, null, []), 1, 1)
        {
            Character = { Name = "CostDw" + Guid.NewGuid().ToString("N"), Experience = CharacterStats.ExperienceFor(100) },
            PlayerLife = 1000,
            PlayerMana = 1000,
            Instance = new(),
            Pools = new(100, 1000, 1000, int.MaxValue, 0, Strength: 1000, Dexterity: 1000, Intelligence: 1000),
            LeagueModule = new(new League("test", "Standard", false, false), new HashSet<string>(["Game"])),
        };

        internal Fixture()
        {
            Saves.Open(path);
            Game.CombatLifetime = rules;
            Program.SetGameLogic(new GameServer.Modules.Game.GameLogic(rules));
            TestRequirements.Waive(Player);
            statSources = GameEvents.PlayerStatSources.Add("Game", (p, sources) =>
            {
                if (!ReferenceEquals(p, Player) || overrides.Count == 0) return sources;
                var copy = new Dictionary<uint, int>(sources);
                foreach (var (key, value) in overrides) copy[key] = value;
                return copy;
            });
        }

        internal void SetStats(params (uint Stat, int Value)[] entries)
        {
            overrides.Clear();
            foreach (var (stat, value) in entries) overrides[stat] = value;
            Player.PlayerSkillsCache = null;
        }

        internal int WireStat(ushort skillId, uint stat) =>
            Game.PlayerSkills(Player).Single(s => s.Id == skillId).Stats!.FirstOrDefault(kv => kv.Key == stat).Value;

        internal ushort EquipGem(byte row, string metadataId)
        {
            string hostName = row switch
            {
                PlayerInventories.Helmet => "Iron Hat",
                PlayerInventories.Boots => "Iron Greaves",
                _ => "Driftwood Wand",
            };
            var host = ItemCatalog.Create(Program.Items.Find(hostName)!);
            var existing = Game.GemSkillEffects(Player).Select(g => g.Id).ToHashSet();
            Game.ItemsOf(Player).Add(row, 0, 0, host with
            {
                Sockets = [new ItemSocket(SocketColour.White, ItemCatalog.Create(Program.Items.Find(metadataId)!))],
                Links = [1],
            });
            Player.PlayerSkillsCache = null;
            return Game.GemSkillEffects(Player).Where(g => !existing.Contains(g.Id)).Single().Id;
        }

        public void Dispose()
        {
            statSources.Dispose();
            Player.Closed = true;
            Player.RetireOwnedCombat();
            rules.Stop(_ => { });
            Game.CombatLifetime = previousRules;
            Program.SetGameLogic(previousLogic!);
            PlayerInventories.Forget(Player.Character.Name!);
            TestEnvironment.ReleaseSaves(path);
        }
    }
}
