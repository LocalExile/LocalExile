using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    sealed class AllyArcaneSurge(World area, uint source, Player? totemOwner)
    {
        public World Area { get; } = area;
        public uint Source { get; } = source;
        public Player? TotemOwner { get; } = totemOwner;
        public readonly Dictionary<(int CastSpeed, int ManaRegen), double> Instances = [];
        public (int CastSpeed, int ManaRegen, double Until) Shown;
        public ScheduledCallback? Expiry;
    }

    static readonly RuleTable<object, AllyArcaneSurge> AllyArcaneSurges = new();

    static void GrantSpectreArcaneSurgeLocked(Player player, double now)
    {
        if (player.Summons.Fighters.Count == 0 || StatSourceValues(player).GetValueOrDefault(Stat.SpectresGainArcaneSurgeWhenYouDo) == 0)
            return;
        foreach (var fighter in player.Summons.Fighters.Values)
        {
            if (fighter.Definition.Kind != "Spectre" || fighter.Monster.SummonerId is not null
                || fighter.Monster.Dead || fighter.Monster.Life == 0) continue;
            GrantAllyArcaneSurgeLocked(player, fighter.Monster, fighter.Id, now, ArcaneSurgeCastSpeed, ArcaneSurgeManaRegen);
            player.Summons.RefreshAt = 0;
        }
    }

    static void GrantAllyArcaneSurgeLocked(Player player, object ally, uint id, double now, int castSpeed, int manaRegen,
        Player? totemOwner = null)
    {
        var surge = AllyArcaneSurges.GetValue(ally, _ => new(player.Area, player.Id, totemOwner));
        RememberArcaneSurge(surge.Instances, now, now + ArcaneSurgeSeconds, castSpeed, manaRegen);
        RefreshAllyArcaneSurge(ally, id, now, surge);
    }

    static (int CastSpeed, int ManaRegen, double Until) AllyArcaneSurgeAt(Player player, object? ally, uint id, double now) =>
        ally is not null && AllyArcaneSurges.TryGetValue(ally, out var surge) && surge.Area == player.Area
            ? RefreshAllyArcaneSurge(ally, id, now, surge) : (0, 0, double.NegativeInfinity);

    static (int CastSpeed, int ManaRegen, double Until) RefreshAllyArcaneSurge(object ally, uint id, double now, AllyArcaneSurge surge)
    {
        var active = StrongestArcaneSurge(surge.Instances, now);
        var area = surge.Area;
        if (surge.Shown.CastSpeed != active.CastSpeed && ally is TotemState.Totem proxy
            && surge.TotemOwner is { } caster && caster.Area == area)
            RefreshTotemProxySpeed(caster, proxy, now);
        if (active.Until <= now)
        {
            surge.Expiry?.Cancel();
            AllyArcaneSurges.Remove(ally);
            area.Buffs.Clear(id, ArcaneSurgeBuffRow, surge.Source);
            return active;
        }
        if (surge.Shown.Until <= now || surge.Shown.CastSpeed != active.CastSpeed
            || surge.Shown.ManaRegen != active.ManaRegen || active.Until - surge.Shown.Until >= ArcaneSurgeRepresentSeconds)
        {
            area.Buffs.Set(id, new(ArcaneSurgeBuffRow, surge.Source, U68: Buff.Seconds(active.Until - now)));
            surge.Shown = active;
        }
        surge.Expiry ??= area.Callbacks.After(area.Frame, Math.Max(1, (long)Math.Ceiling((surge.Shown.Until - now) / FrameSeconds)), _ =>
        {
            surge.Expiry = null;
            if (!AllyArcaneSurges.TryGetValue(ally, out var current) || !ReferenceEquals(current, surge)) return;
            bool present = ally switch
            {
                SpawnedMonster monster => ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster)
                    && !monster.Dead && monster.Life > 0,
                TotemState.Totem totem => surge.TotemOwner is { } owner && owner.Area == area
                    && owner.Totems.All.Contains(totem) && totem.Alive(area.Time),
                _ => false,
            };
            if (present) RefreshAllyArcaneSurge(ally, id, area.Time, surge);
            else AllyArcaneSurges.Remove(ally);
        }, source: CombatLifetime);
        return active;
    }

    static void ClearAllyArcaneSurgeLocked(Player player, object ally, uint id)
    {
        if (!AllyArcaneSurges.TryGetValue(ally, out var surge) || surge.Area != player.Area
            || !AllyArcaneSurges.Remove(ally)) return;
        surge.Expiry?.Cancel();
        surge.Area.Buffs.Clear(id, ArcaneSurgeBuffRow, surge.Source);
    }
}
