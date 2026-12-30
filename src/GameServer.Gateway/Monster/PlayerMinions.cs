using GameServer.Core.Protocol.Instance;
using DamageType = GameServer.Core.World.DamageType;

/// <summary>
/// The monsters the player owns: relics, Spirit chieftains and gem golems (whose lifecycle is in GolemState).
/// A minion is
/// a monster on his team (Positioned team 0) that the client knows as his by its own stats is_player_minion and
/// is_semantic_minion (the link-target filter 0x141bfaf20 reads 0x48a and 0x3cf8). It follows him (the monster AI walks
/// friendly monsters into the player's surround; one with a teleport jumps back to him from beyond its aggro range),
/// may fight his enemies, cast an aura and explode when it ends. Timed relics and chieftains leave with the connection;
/// golems keep their activation separately across areas and can take hostile damage. Never kept by the instance.
/// Owned by the area's frame.
/// </summary>
public sealed class PlayerMinions
{
    /// <summary>One minion: its object id and monster, the skill that made it (an effect id), its kind (a relic's element),
    /// until when it lives (game seconds), its aura on the owner and its death explosion.</summary>
    public sealed class Minion(uint id, SpawnedMonster monster, string skill, string kind)
    {
        public uint Id => id;
        public SpawnedMonster Monster => monster;
        public string Skill => skill;
        public string Kind => kind;
        public double Until;
        public Aura? OwnerAura { get; init; }
        public Explosion? Explodes { get; init; }
        /// <summary>It has a teleport to its owner (the relics' RelicTeleport).</summary>
        public bool Teleports { get; init; }
        /// <summary>The aura's received buff on the owner, 0 while it is not on him.</summary>
        public ushort OwnerBuff;
        /// <summary>It attacks the player's enemies near it (Game.MinionAttacks).</summary>
        public bool Fights { get; init; }
        /// <summary>It belongs to SpiritChieftains, whose cleanup must not retire unrelated fighting minions.</summary>
        public bool SpiritChieftain { get; init; }
        /// <summary>Spawned by an effect rule <c>summon</c> action; retired automatically on expiry or death.</summary>
        public bool RuleSummoned { get; init; }
    }

    /// <summary>An aura a minion casts on its owner: the skill, its BuffDefinitions row, its radius (cells) and its stats.
    /// The owner's aura effect does not scale it: it is the minion's skill, not his.</summary>
    public sealed record Aura(string EffectId, ushort BuffRow, int Radius, IReadOnlyList<(uint Key, int Value)> Stats)
    {
        public bool SharesWithAllies { get; init; }
        public IReadOnlyList<uint>? BuffValues { get; init; }
        public bool AffectsSource { get; init; } = true;
        /// <summary>The emitter's own increased aura effect % (e.g. Generosity + gear) kept separate from <see cref="Stats"/>
        /// so owner-granted bonuses (such as Luminary's Bestowed Knighthood) add linearly before scaling.</summary>
        public int OwnAuraEffectPct { get; init; }
        /// <summary>Optional <see cref="CharacterStats.Bonus"/> pool stats (armour, evasion, ES, resistances, accuracy,
        /// crit, speed) for shared companion/minion auras so <c>Progression</c> and allied receivers consume them
        /// without polluting <c>PlayerStatSteps</c> raw stats.</summary>
        public CharacterStats.Bonus? PoolBonus { get; init; }
        /// <summary>True when <see cref="Radius"/> already folds the emitter's own area-of-effect modifiers
        /// additively with support/gem AoE, so zone publishing must not multiply by the monster's AoE again.</summary>
        public bool RadiusIncludesSourceArea { get; init; }
        /// <summary>True when this aura is granted directly by an equipped item (Leer Cast, Dying Breath, Crown of the
        /// Tyrant, Mask of the Tribunal) rather than a skill, so skill-only aura effect modifiers (such as Luminary's
        /// Bestowed Knighthood) do not scale it.</summary>
        public bool IsItemAura { get; init; }
    }

    /// <summary>A death explosion: this percent of the minion's maximum life as this type of damage to the hostile monsters
    /// within the radius (cells).</summary>
    public sealed record Explosion(DamageType Type, int LifePct, int Radius);

    public sealed record MeleeSequence(MonsterAttack Attack, double StartsAt, double Seconds, int Index, int Remaining)
    {
        public (double HitMore, double AilmentMore, double BaseStunSeconds)? Ruthless { get; init; }
    }

    // A reserved contact is host-owned data, so the replacement area owner can finish the same
    // attack at its accepted deadline without keeping an old Game callback alive.
    public sealed record Attack(uint Id, SpawnedMonster Monster, (int X, int Y) From, uint TargetId,
        SpawnedMonster Target, (int X, int Y) To, double ContactAt)
    {
        public bool Started;
        public MeleeSequence? Repeats { get; init; }
        public MonsterAttack? AcceptedAttack { get; init; }
        public double? TemporaryAllyUntil { get; init; }
    }
    public readonly Dictionary<uint, Attack> Attacks = [];
    // Accepted gameplay finishes in the area's frame; only neutral output/projection data crosses Game replacement.
    public enum OutputKind { Packet, Life, EnergyShield, Experience, Flinch, Remove, Vaal, QuestFlags, QuestKill, QuestTransition, QuestRoomRemove, PlayerKill, Charges, Passives, GemInventory, MonsterType, GolemAction, GolemIncoming, RighteousFireRing, GroundItem }
    /// <summary>An exact retained RF owner and ring id for create/wake output; never the generic monster-target path.</summary>
    public sealed record RighteousFireRingReceipt(RighteousFireState State, uint Ring);
    public record Output(byte[] Packet, string? Log, uint? TargetId = null, SpawnedMonster? Target = null,
        OutputKind Kind = OutputKind.Packet, double Until = 0, int Action = 0,
        AreaTransitionObject? Transition = null, MonsterInfo? Kill = null, IReadOnlyList<AcceptedCharges>? Charges = null, IReadOnlyList<(byte Row, uint[] Items)>? GemRows = null, long GemLayout = 0, (int X, int Y)? At = null, (ushort Row, byte Level)? MonsterType = null,
        RighteousFireRingReceipt? RighteousFireRing = null, uint? WorldId = null, bool CreatesObject = false, bool RemovesObject = false, byte DeathKind = 0)
    {
        /// <summary>This player's own view (a quest item's ground object or private minion roster update): its create
        /// and records are sent with the player as the viewer, so they never enter the area's shared record.</summary>
        public bool Private { get; init; }

        /// <summary>When set on a direct skill-roster <see cref="OutputKind.Packet"/> output (requires <c>WorldId</c>),
        /// invalidates that minion's committed skill signature only when admitted on either the batched or single-item
        /// path.</summary>
        public object? InvalidatesSkillSignature { get; init; }

        // Preserve the grounded fallback, but sample elevation only when the correction is admitted.
        public float? TeleportGroundZ { get; private init; }

        public static Output Teleport(uint id, SpawnedMonster monster, (int X, int Y) at, string? log = null,
            float groundZ = InstanceProtocol.FollowTerrainZ) =>
            new([], log, id, monster, At: at, WorldId: id) { TeleportGroundZ = groundZ };
    }
    // Only a removed quest wall needs the flag that identified it before CommitQuestFlags cleared the map.
    public sealed record QuestRoomRelease : Output
    {
        public string? Flag { get; }
        public WorldObject? Incarnation { get; init; }

        public QuestRoomRelease(uint id, string? flag)
            : base([], null, TargetId: id, Kind: OutputKind.QuestRoomRemove)
        {
            Flag = flag;
            Private = true;
        }
    }

    public sealed record AcceptedCharges(bool KillEvent, bool Critical, MonsterRarity Rarity, string? Effect,
        IReadOnlyDictionary<uint, int>? Skill, bool Primary, double At, bool Killed = false, bool Frozen = false,
        int Poisons = 0, bool Bleeding = false, bool Marked = false, bool SelfBleeding = false, bool SelfPoisoned = false)
    {
        public bool NoArmour { get; init; }
        public bool NoEvasion { get; init; }
        public SpawnedMonster? Monster { get; init; }
        public bool Ignited { get; init; }
        public bool Chilled { get; init; }
        public bool Shocked { get; init; }
        public bool Cursed { get; init; }
        public int WitherStacks { get; init; }
        public bool Taunted { get; init; }
    }
    public sealed record FlaskReward(MonsterRarity Rarity, IReadOnlyDictionary<uint, double>? CritGains = null)
    {
        public int KillChargesPct { get; init; }
        public int KillGainIncrease { get; init; }
        public int SpeciesPct { get; init; }
    }
    public readonly List<Output> OutputQueue = [];
    public readonly List<FlaskReward> FlaskRewards = [];
    /// <summary>The quest flags each committed kill changed and made effective, still to be published. They wait
    /// here, not in the module that committed them, so a module reload before they are published does not lose
    /// them.</summary>
    public readonly System.Collections.Concurrent.ConcurrentQueue<(List<string> Changed, List<string> Effective)>
        PendingKillQuestFlags = new();
    // Late kill notices must not pay twice, but the credit record need not keep a removed victim alive.
    public sealed class KillCredits
    {
        readonly System.Runtime.CompilerServices.ConditionalWeakTable<SpawnedMonster, object> victims = new();
        public bool Add(SpawnedMonster victim) => victims.TryAdd(victim, this);
    }
    public readonly KillCredits Rewarded = new();
    public long StatRevision, PresentedStatRevision, AccountRevision, PresentedAccountRevision;
    public int? PendingLevelBefore;
    readonly Dictionary<uint, Minion> minions = [];

    public IReadOnlyCollection<Minion> All => minions.Values;
    public bool Owns(uint id) => minions.ContainsKey(id);
    public bool Owns(uint id, SpawnedMonster monster) =>
        minions.TryGetValue(id, out var owned) && ReferenceEquals(owned.Monster, monster);
    public bool OwnsSpiritChieftain(uint id, SpawnedMonster monster) =>
        minions.TryGetValue(id, out var owned) && owned.SpiritChieftain && ReferenceEquals(owned.Monster, monster);
    public bool Fights(uint id) => minions.TryGetValue(id, out var m) && m.Fights;
    public void Add(Minion minion)
    {
        if (Attacks.TryGetValue(minion.Id, out var attack) && !ReferenceEquals(attack.Monster, minion.Monster))
            Attacks.Remove(minion.Id);
        minions[minion.Id] = minion;
    }
    public void Remove(uint id) { minions.Remove(id); Attacks.Remove(id); }

    /// <summary>Ended minions' bodies still in the area and when they go (Game.PlayerMinionsTick).</summary>
    public readonly List<(uint Id, SpawnedMonster Monster, double At)> Bodies = [];

    /// <summary>Relic summons that triggers queued (Program.TriggerElementalRelicLocked); the next minion step makes them.</summary>
    public int PendingRelics;

    /// <summary>The trigger and element rolls (Next(int) only; the tests script it).</summary>
    public Random Random = Random.Shared;

    /// <summary>
    /// The stats an aura skill grants when a minion of this level casts it: between the two gem levels whose
    /// PlayerLevelReq brackets the minion's level, in proportion, rounded down. A level-85 relic's Anger 182–259, Hatred
    /// 43% and Wrath 26–415 with 23% (GGG, forum thread 3408278, quoted by the wiki) are levels 27 (84) and 28 (86) halfway;
    /// Path of Building takes the lower level. Below the first requirement the level-1 stats.
    /// </summary>
    public static IReadOnlyList<(uint Key, int Value)> AuraStatsAt(SkillCatalog skills, StatCatalog stats, int effect,
        string effectId, int minionLevel)
    {
        int low = skills.MaxLevelAt(effect, minionLevel);
        int lowReq = skills.PlayerLevelReq(effect, low), highReq = skills.PlayerLevelReq(effect, low + 1);
        double share = highReq > lowReq ? Math.Clamp((minionLevel - lowReq) / (double)(highReq - lowReq), 0, 1) : 0;
        Dictionary<uint, int> At(int level) => AuraCatalog.RawStats([new(0, effect, effectId, effectId, 0, 0, 0, 0, level)], 0,
            skills, stats).ToDictionary(s => s.Key, s => s.Value);
        var (a, b) = (At(low), At(low + 1));
        return [.. a.Keys.Union(b.Keys).Select(k =>
            (k, (int)Math.Floor(a.GetValueOrDefault(k) + (b.GetValueOrDefault(k) - a.GetValueOrDefault(k)) * share)))];
    }

    /// <summary>The <see cref="CharacterStats.Bonus"/> pool stats an aura skill grants at <paramref name="minionLevel"/>,
    /// interpolated across bracketing gem levels just like <see cref="AuraStatsAt"/>. Returns null when the aura grants
    /// no pool-level bonus fields.</summary>
    public static CharacterStats.Bonus? AuraPoolBonusAt(SkillCatalog skills, StatCatalog stats, int effect,
        string effectId, int minionLevel)
    {
        int low = skills.MaxLevelAt(effect, minionLevel);
        int lowReq = skills.PlayerLevelReq(effect, low), highReq = skills.PlayerLevelReq(effect, low + 1);
        double share = highReq > lowReq ? Math.Clamp((minionLevel - lowReq) / (double)(highReq - lowReq), 0, 1) : 0;
        CharacterStats.Bonus At(int level) => AuraCatalog.Bonus([new(0, effect, effectId, effectId, 0, 0, 0, 0, level)], 0,
            skills, stats);
        var (a, b) = (At(low), At(low + 1));
        int LerpI(int lo, int hi) => (int)Math.Floor(lo + (hi - lo) * share);
        long LerpL(long lo, long hi) => (long)Math.Floor(lo + (hi - lo) * share);
        decimal LerpD(decimal lo, decimal hi) => (decimal)Math.Floor((double)lo + (double)(hi - lo) * share);

        int fire = LerpI(a.FireResistance, b.FireResistance);
        int cold = LerpI(a.ColdResistance, b.ColdResistance);
        int lightning = LerpI(a.LightningResistance, b.LightningResistance);
        int chaos = LerpI(a.ChaosResistance, b.ChaosResistance);
        int fireMax = LerpI(a.FireMaxResistance, b.FireMaxResistance);
        int coldMax = LerpI(a.ColdMaxResistance, b.ColdMaxResistance);
        int lightningMax = LerpI(a.LightningMaxResistance, b.LightningMaxResistance);
        int chaosMax = LerpI(a.ChaosMaxResistance, b.ChaosMaxResistance);
        long accuracy = LerpL(a.Accuracy, b.Accuracy);
        long crit = LerpL(a.CriticalStrikeChancePct, b.CriticalStrikeChancePct);
        long spellOnlyCrit = LerpL(a.SpellCriticalStrikeChancePct - a.CriticalStrikeChancePct,
            b.SpellCriticalStrikeChancePct - b.CriticalStrikeChancePct);
        int attackSpeed = LerpI(a.AttackSpeedPct, b.AttackSpeedPct);
        int moveSpeed = LerpI(a.MovementVelocityPct, b.MovementVelocityPct);
        decimal armour = LerpD(a.Armour, b.Armour);
        decimal evasion = LerpD(a.Evasion, b.Evasion);
        decimal armourMore = LerpD(a.ArmourMorePct, b.ArmourMorePct);
        decimal evasionMore = LerpD(a.EvasionMorePct, b.EvasionMorePct);
        int energyShield = LerpI(a.EnergyShield, b.EnergyShield);

        if (fire == 0 && cold == 0 && lightning == 0 && chaos == 0
            && fireMax == 0 && coldMax == 0 && lightningMax == 0 && chaosMax == 0
            && accuracy == 0 && crit == 0 && spellOnlyCrit == 0
            && attackSpeed == 0 && moveSpeed == 0
            && armour == 0 && evasion == 0 && armourMore == 0 && evasionMore == 0 && energyShield == 0)
            return null;

        return new CharacterStats.Bonus(
            FireResistance: fire, ColdResistance: cold, LightningResistance: lightning, ChaosResistance: chaos,
            FireMaxResistance: fireMax, ColdMaxResistance: coldMax, LightningMaxResistance: lightningMax, ChaosMaxResistance: chaosMax,
            Accuracy: accuracy, CriticalStrikeChancePct: crit, SpellCriticalStrikeChancePct: crit + spellOnlyCrit,
            AttackSpeedPct: attackSpeed, MovementVelocityPct: moveSpeed,
            Armour: armour, Evasion: evasion, ArmourMorePct: armourMore, EvasionMorePct: evasionMore, EnergyShield: energyShield);
    }
}

public sealed partial class Player
{
    /// <summary>The player's minions (PlayerMinions), in the area's frame.</summary>
    public readonly PlayerMinions Minions = new();
}
