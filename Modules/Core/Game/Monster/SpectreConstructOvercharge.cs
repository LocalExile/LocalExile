using GameServer.Core;

public static partial class Game
{
    const int SpectreOverchargeEffect = 9712, SpectreOverchargeRadius = 60;
    const ushort SpectreOverchargeBuff = 1645;
    const int SpectreOverchargeDamagePct = 100, SpectreOverchargeSpeedPct = 30;
    // GE[9712] is server-side GEAL with a 15 s cooldown; retail measurements put Overcharge at ~8 s.
    const double SpectreOverchargeSeconds = 8;

    sealed record SpectreOvercharge(GameArea Area, double Until, (uint Id, SpawnedMonster Body)[] Recipients);
    static readonly RuleTable<GolemState.Golem, SpectreOvercharge> SpectreOvercharges = new();
    static readonly RuleTable<SpawnedMonster, Dictionary<uint, (GolemState.Golem Source, double Until)>> SpectreOverchargeRecipients = new();
    static HashSet<int> SpectreConstructRows = [];

    static void LoadSpectreConstructs()
    {
        var tags = ClientTables.TableOrEmpty("Tags");
        int? construct = tags.Where(row => row.Text("Id") == "construct").Select(row => (int?)row.Index).FirstOrDefault();
        SpectreConstructRows = construct is not int tag ? [] : ClientTables.TableOrEmpty("MonsterVarieties")
            .Where(row => row.Ints("TagsKeys").Contains(tag)).Select(row => row.Index).ToHashSet();
    }

    static bool CanReceiveSpectreOvercharge(uint id, SpawnedMonster monster, GolemState.Golem caster,
        (int X, int Y) center, double now) =>
        id != caster.Id && !monster.Hostile && !monster.Dead && monster.Life > 0
        && monster.Variety is { } variety && SpectreConstructRows.Contains(variety.Row)
        && Dist(monster.Walk.Position(now), center) <= SpectreOverchargeRadius;

    static bool TryReserveSpectreOverchargeLocked(Player player, GolemState.Golem caster, (int X, int Y) center, double now)
    {
        if (caster.Monster.Variety?.Row is not (10238 or 10239)
            || caster.Abilities.FirstOrDefault(a => a.Effect == SpectreOverchargeEffect && GolemReady(caster, a, now)) is not { } effect)
            return false;
        bool hasRecipient = false;
        foreach (var entry in player.Area.MonstersNear(center, SpectreOverchargeRadius))
            if (CanReceiveSpectreOvercharge(entry.Key, entry.Value, caster, center, now)) { hasRecipient = true; break; }
        if (!hasRecipient) return false;
        GolemReserveLocked(player, caster, effect, 0, null, center, now);
        return true;
    }

    static bool ActivateSpectreOverchargeLocked(Player player, GolemState.Golem caster, GolemState.Ability ability, double now)
    {
        if (caster.Definition.Kind != "Spectre" || ability.Effect != SpectreOverchargeEffect) return false;
        var center = caster.Monster.Walk.Position(now);
        var area = player.Area;
        var recipients = area.MonstersNear(center, SpectreOverchargeRadius)
            .Where(p => CanReceiveSpectreOvercharge(p.Key, p.Value, caster, center, now))
            .Select(p => (Id: p.Key, Body: p.Value)).ToArray();
        if (recipients.Length == 0) return true;
        ClearSpectreOvercharge(caster);
        var grant = new SpectreOvercharge(area, now + SpectreOverchargeSeconds, recipients);
        SpectreOvercharges.Add(caster, grant);
        foreach (var (id, body) in grant.Recipients)
        {
            SpectreOverchargeRecipients.GetOrCreateValue(body)[caster.Id] = (caster, grant.Until);
            area.Buffs.Set(id, new(SpectreOverchargeBuff, caster.Id,
                Values: [SpectreOverchargeDamagePct, SpectreOverchargeSpeedPct],
                U68: Buff.Seconds(SpectreOverchargeSeconds)));
        }
        area.Timers.After(area.Frame, (long)Math.Ceiling(SpectreOverchargeSeconds / FrameSeconds), _ =>
        {
            if (SpectreOvercharges.TryGetValue(caster, out var current) && ReferenceEquals(current, grant)) ClearSpectreOvercharge(caster);
        }, owner: new EntityId(caster.Id), source: CombatLifetime);
        return true;
    }

    static void ClearSpectreOvercharge(GolemState.Golem caster)
    {
        if (!SpectreOvercharges.TryGetValue(caster, out var grant)) return;
        SpectreOvercharges.Remove(caster);
        foreach (var (id, body) in grant.Recipients)
        {
            grant.Area.Buffs.Clear(id, SpectreOverchargeBuff, caster.Id);
            if (SpectreOverchargeRecipients.TryGetValue(body, out var sources) && sources.Remove(caster.Id) && sources.Count == 0)
                SpectreOverchargeRecipients.Remove(body);
        }
    }

    static bool HasSpectreOvercharge(SpawnedMonster body, double now)
    {
        if (!SpectreOverchargeRecipients.TryGetValue(body, out var sources)) return false;
        foreach (var (source, until) in sources.Values)
            if (now < until && !source.Monster.Dead && source.Monster.Life > 0) return true;
        return false;
    }

    static void RetireSpectreOvercharges(Action<GameArea, Action> inArea)
    {
        foreach (var (source, grant) in SpectreOvercharges)
            inArea(grant.Area, () =>
            {
                foreach (var (id, _) in grant.Recipients)
                    grant.Area.Buffs.Clear(id, SpectreOverchargeBuff, source.Id);
            });
    }
}
