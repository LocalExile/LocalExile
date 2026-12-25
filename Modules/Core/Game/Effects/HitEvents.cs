using GameServer.Core.Protocol.Instance;

/// <summary>
/// A hit of the player's side landed on a monster: the one hit event, raised where every hit passes
/// (AilmentsOnHitLocked, and a projectile's contact with an ailment-immune monster), after the hit's damage.
/// <see cref="CombatEvent.Who"/> says who made it: the character (its own skills, brands, heralds and mirages), a
/// totem, a trap or a mine. SkillStats are the hitting skill's own stats with its supports', when the site has them.
/// </summary>
public sealed record HitLanded(bool Critical, bool Spell, bool Killed, IReadOnlyDictionary<uint, int>? SkillStats) : CombatEvent
{
    /// <summary>The hitting skill's id among the character's skills; 0 for the default attack or a site that has none.</summary>
    public ushort Skill { get; init; }
    /// <summary>When the hit landed, on the clock its site works by (what a debuff it causes is timed from); null
    /// where the site gave none.</summary>
    public double? At { get; init; }
    /// <summary>The hit's damage after the monster's mitigation, by type, where the site has it (what "deals fire
    /// damage" asks); null for a site that has none.</summary>
    public GameServer.Core.World.DamagePacket? Damage { get; init; }
    /// <summary>The hitting character's stats as the site read them for this hit; with <see cref="SkillStats"/> they
    /// are what a debuff the hit causes works its numbers out from. Null for a site that has none.</summary>
    public IReadOnlyDictionary<uint, int>? PlayerStats { get; init; }
    /// <summary>The monster's id in its area, where the site has it (what the character's own state about a monster,
    /// like its Blind, is kept under); 0 for a site that has none.</summary>
    public uint MonsterId { get; init; }
    /// <summary>Whether the target monster was at full life when this hit was evaluated (before hit damage applied).</summary>
    public bool EnemyWasFullLife { get; init; }
    /// <summary>Whether the target monster was NOT already chilled when this hit was evaluated (before hit chill applied).</summary>
    public bool WasNotChilledBefore { get; init; }
    /// <summary>Whether the hit dealt secondary damage (neither an attack nor a spell).</summary>
    public bool Secondary { get; init; }
}

public static partial class Game
{
    // How deep in triggered effects the work running now is: set around the release of a triggered skill, and it
    // follows that work through its awaits, so the events it causes carry it (CombatEvent.Depth).
    static readonly AsyncLocal<int> TriggerDepthNow = new();
    public static int TriggerDepth => TriggerDepthNow.Value;

    sealed class TriggerDepthScope(int before) : IDisposable { public void Dispose() => TriggerDepthNow.Value = before; }
    /// <summary>Marks the work from here to the dispose as caused by a triggered effect at this depth.</summary>
    public static IDisposable EnterTriggered(int depth)
    {
        int before = TriggerDepthNow.Value;
        TriggerDepthNow.Value = depth;
        return new TriggerDepthScope(before);
    }

    public static bool MonsterFrozenNow(Player player, SpawnedMonster m) =>
        m.Ailments.Magnitude(MonsterElementalAilments.Kind.Freeze, ProjectileWorldTime(player)) > 0;

    /// <summary>"Your Marked enemy": a Mark this player cast is on the monster, not another player's.</summary>
    public static bool MarkedBy(Player player, SpawnedMonster m) =>
        m.HasCurses && m.Curses.HasMark(player.Id, ProjectileWorldTime(player));

    /// <summary>Whether a rule or a subscriber listens for this player's hits: what a hit site asks before it works
    /// out something only the hit event needs.</summary>
    public static bool HitListened(Player player) => GameEvents.Combat.Any || EffectRules.Listens(player, EffectRules.What.Hit);

    /// <summary>"You have a Mark": a Mark this player cast is on some monster of the area.</summary>
    public static bool HasMarkedEnemy(Player player) => HasMarkedEnemy(player, ProjectileWorldTime(player));

    internal static bool HasMarkedEnemy(Player player, double at)
    {
        foreach (var monster in player.Area.Monsters.Values)
            if (!monster.Dead && monster.HasCurses && monster.Curses.HasMark(player.Id, at)) return true;
        return false;
    }

    /// <summary>Whether a hit was a melee one: its skill's own type, or the weapon's for the default attack.</summary>
    public static bool MeleeHit(Player player, HitLanded hit)
    {
        if (hit.Spell || hit.Secondary) return false;
        if (hit.Skill != 0 && SupportedSkill(player, hit.Skill) is { Effect: >= 0 } gem) return SkillsFor(player).IsMelee(gem.Effect);
        return ActiveMainHand(player) is not { Type.Class: "Bow" or "Wand" };
    }

    /// <summary>Whether the character's weapon is a bow.</summary>
    public static bool BowWorn(Player player) => ActiveMainHand(player) is { Type.Class: "Bow" };

    // Per hit, inside the Monsters lock: nothing is built unless a rule or a subscriber listens.
    public static void HitLandedLocked(Player player, SpawnedMonster m, bool critical, bool spell,
        IReadOnlyDictionary<uint, int>? skill, string who, ushort sourceSkill = 0, double? at = null,
        GameServer.Core.World.DamagePacket? damage = null, IReadOnlyDictionary<uint, int>? playerStats = null, uint monsterId = 0,
        bool? enemyWasFullLife = null, bool? wasNotChilledBefore = null) =>
        HitLandedLocked(player, m, critical, spell, skill, who, sourceSkill, at, damage, playerStats, monsterId,
            enemyWasFullLife, wasNotChilledBefore, killing: m.Dead || m.Life == 0, secondary: false);

    // killing: false for the other hits of a kill that several made together, so one of them counts as the killing one.
    internal static void HitLandedLocked(Player player, SpawnedMonster m, bool critical, bool spell,
        IReadOnlyDictionary<uint, int>? skill, string who, ushort sourceSkill, double? at,
        GameServer.Core.World.DamagePacket? damage, IReadOnlyDictionary<uint, int>? playerStats, uint monsterId,
        bool? enemyWasFullLife, bool? wasNotChilledBefore, bool killing, bool secondary = false)
    {
        bool rules = EffectRules.Enabled && EffectRules.Listens(player, EffectRules.What.Hit);
        if (!rules && !GameEvents.Combat.Any) return;
        double hitAt = at ?? ProjectileWorldTime(player);
        bool wasFullLife = enemyWasFullLife ?? WasFullLifeAtHitLocked(m, hitAt);
        bool notChilledBefore = wasNotChilledBefore ?? (m.Ailments.Magnitude(MonsterElementalAilments.Kind.Chill, hitAt) <= 0);
        var hit = new HitLanded(critical, spell, killing, skill)
        {
            Monster = m, Who = who, Depth = TriggerDepth, Skill = sourceSkill, At = at, Damage = damage,
            PlayerStats = playerStats, MonsterId = monsterId, EnemyWasFullLife = wasFullLife,
            WasNotChilledBefore = notChilledBefore, Secondary = secondary,
        };
        if (rules) EffectRules.Run(player, hit);
        GameEvents.RaiseCombat(player, hit);
    }
}
