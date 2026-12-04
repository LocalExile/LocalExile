using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;

/// <summary>What a player's damage did to a monster, for meters (DPS meter mods). <see cref="SourceSkill"/>: the player's
/// skill id that hit (0 when not known); <see cref="Source"/>: for damage that is not a hit (ignite, bleed, poison,
/// grounds, auras, thorns), where it came from; <see cref="Hit"/>: a hit, with its damage by type after the monster's
/// mitigation (<see cref="Physical"/> .. <see cref="Chaos"/>); damage over time gives only <see cref="Amount"/>, the life it
/// took. <see cref="Owned"/>: the player's own hit (false: a minion's, a totem's... hit credited to the player).</summary>
public readonly record struct PlayerDamageDealt(Player Player, uint TargetId, SpawnedMonster Monster, ushort SourceSkill,
    string Source, bool Hit, bool Owned, int Amount, int Physical, int Fire, int Cold, int Lightning, int Chaos, double Now,
    bool Critical = false);

/// <summary>Life a player recovered (what their life actually rose by), by source: Regeneration, Leech, Recoup, Life flask,
/// Life on hit, Instant leech, Life on kill, Other.</summary>
public readonly record struct PlayerHealed(Player Player, string Source, int Amount);

public static partial class Game
{
    /// <summary>Fired under the combat lock for each hit a player (or what they own) lands on a monster and each tick of
    /// damage over time the player owns. Handlers must be quick and must not touch the area.</summary>
    public static readonly GameEvent<Action<PlayerDamageDealt>> PlayerDamageDealtEvent = new();

    /// <summary>The name of the player's skill <paramref name="skillId"/> and its gem's colour (SkillGems GemColour:
    /// 1 red, 2 green, 3 blue, 4 white; 0 when the skill is not from a gem). Null when the id is not one of the player's.</summary>
    public static (string Name, int Colour)? PlayerSkillInfo(Player player, ushort skillId)
    {
        var row = PlayerSkillSourcesLocked(player).FirstOrDefault(s => s.Id == skillId);
        if (row is null) return null;
        int colour = 0;
        if (row.SourceGem is { } gem)
        {
            var catalog = LeagueFor(player).HardMode ? HardModeItems : Items;
            if (catalog.ByHash(gem.TypeHash) is { } type && catalog.Gem(type) is { } info) colour = info.Colour;
        }
        return (row.Name, colour);
    }

    static void RunPlayerDamageDealt(in PlayerDamageDealt dealt)
    {
        if (!PlayerDamageDealtEvent.Any || dealt.Amount <= 0) return;
        var copy = dealt;
        foreach (var (owner, run) in PlayerDamageDealtEvent.Subscribers(dealt.Player))
            GameEventOwners.Guard(owner, nameof(PlayerDamageDealtEvent), () => run(copy));
    }

    /// <summary>Fired when a player's life rises, once per source (under the combat lock or the player's tick).</summary>
    public static readonly GameEvent<Action<PlayerHealed>> PlayerHealedEvent = new();

    static void ReportHealed(Player player, string source, double amount)
    {
        int whole = (int)Math.Round(amount);
        if (whole <= 0 || !PlayerHealedEvent.Any) return;
        var healed = new PlayerHealed(player, source, whole);
        foreach (var (owner, run) in PlayerHealedEvent.Subscribers(player))
            GameEventOwners.Guard(owner, nameof(PlayerHealedEvent), () => run(healed));
    }

    /// <summary>Shares a life gain out between sources in proportion to what each offered.</summary>
    static void ReportHealedShares(Player player, long gained, params (string Source, double Offered)[] shares)
    {
        if (gained <= 0 || !PlayerHealedEvent.Any) return;
        double total = 0;
        foreach (var s in shares) if (s.Offered > 0) total += s.Offered;
        if (total <= 0) return;
        foreach (var s in shares) if (s.Offered > 0) ReportHealed(player, s.Source, gained * s.Offered / total);
    }

    static void ReportHitDealt(Player player, uint targetId, SpawnedMonster m, DamagePacket mitigated, ushort sourceSkill,
        bool owned, double now, bool critical = false)
    {
        if (!PlayerDamageDealtEvent.Any || mitigated.IsZero) return;
        int Of(DamageType type) => (int)Math.Round(Math.Max(0, mitigated[type].Average));
        int physical = Of(DamageType.Physical), fire = Of(DamageType.Fire), cold = Of(DamageType.Cold),
            lightning = Of(DamageType.Lightning), chaos = Of(DamageType.Chaos);
        RunPlayerDamageDealt(new(player, targetId, m, sourceSkill, "", true, owned,
            physical + fire + cold + lightning + chaos, physical, fire, cold, lightning, chaos, now, critical));
    }

    static void ReportOwnerDamageDealt(Player player, SpawnedMonster m, uint lifeBefore, uint lifeAfter, string source)
    {
        if (!PlayerDamageDealtEvent.Any || lifeAfter >= lifeBefore) return;
        string name = source.Length > 0 && (source.Contains('/') || source.Contains('\\'))
            ? Path.GetFileNameWithoutExtension(source) : source;
        RunPlayerDamageDealt(new(player, m.ObjectId, m, 0, name, false, true, (int)(lifeBefore - lifeAfter),
            0, 0, 0, 0, 0, ProjectileWorldTime(player)));
    }
}
