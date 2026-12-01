using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const ushort BeheadBuffRow = 1871; // executioner_stolen_mod_buff
    const double BeheadRefreshSeconds = 5;

    sealed class BeheadBuff(GameArea area, uint owner)
    {
        public GameArea Area { get; } = area;
        public uint Owner { get; } = owner;
        public double Until, Duration;
    }

    static readonly RuleTable<Player, BeheadBuff> BeheadBuffs = new();

    static void BeheadOnStrikeLocked(Player player, SpawnedMonster victim, IReadOnlyDictionary<uint, int> skill,
        bool killingBlow, bool meleeWeapon)
    {
        int durationMs = skill.GetValueOrDefault(Stat.SupportExecutionerGainOneRareMonsterModOnKillMs);
        if (durationMs <= 0 || !victim.Hostile || victim.Rarity is not (MonsterRarity.Rare or MonsterRarity.Unique)
            || player.PlayerLife == 0 || player.LeavingArea) return;

        var area = player.Area;
        double now = area.Time;
        bool active = BeheadBuffs.TryGetValue(player, out var state) && ReferenceEquals(state.Area, area) && state.Until > now;
        if (killingBlow && meleeWeapon && victim.Rarity == MonsterRarity.Rare)
        {
            var catalog = ItemsFor(player).Mods;
            var eligible = StolenMods.EligibleAffixes(victim.Mods, catalog).ToArray();
            if (eligible.Length > 0)
            {
                var selected = eligible[AreaRng(player).Next(eligible.Length)];
                var mod = catalog.ByHash(selected.Hash)!;
                var stats = new Dictionary<uint, int>();
                for (int i = 0; i < Math.Min(mod.Stats.Count, selected.Values.Count); i++)
                {
                    uint id = mod.Stats[i].Id;
                    stats[id] = ActorScale.Saturate((long)stats.GetValueOrDefault(id) + selected.Values[i]);
                }
                if (!active)
                {
                    ClearBeheadBuff(player);
                    state = new(area, player.Id);
                    BeheadBuffs.AddOrUpdate(player, state);
                    var admitted = state;
                    AfterSeconds(player, durationMs / 1000d, () => ExpireBeheadBuff(player, admitted));
                }
                state!.Duration = durationMs / 1000d;
                state.Until = now + state.Duration;
                area.SetStatBuff(new EntityId(player.Id), state, stats);
                PresentBeheadBuff(state, now);
                return;
            }
        }

        if (!active || state is null) return;
        double until = Math.Min(state.Until + BeheadRefreshSeconds, now + state.Duration);
        int chance = skill.GetValueOrDefault(Stat.SupportExecutionerRefreshStolenModOnHittingRareOrUniqueMonsterChancePct);
        if (until <= state.Until || !RandomRolls.Chance(chance, 100, AreaRng(player))) return;
        state.Until = until;
        PresentBeheadBuff(state, now);
    }

    static void PresentBeheadBuff(BeheadBuff state, double now) =>
        state.Area.Buffs.Set(state.Owner, new(BeheadBuffRow, state.Owner, U68: Buff.Seconds(state.Until - now)));

    static void ExpireBeheadBuff(Player player, BeheadBuff state)
    {
        if (!ReferenceEquals(player.Area, state.Area) || !BeheadBuffs.TryGetValue(player, out var current)
            || !ReferenceEquals(current, state)) return;
        double remaining = state.Until - state.Area.Time;
        if (remaining > 0) AfterSeconds(player, remaining, () => ExpireBeheadBuff(player, state));
        else ClearBeheadBuff(player);
    }

    static void ClearBeheadBuff(Player player)
    {
        if (!BeheadBuffs.TryGetValue(player, out var state) || !BeheadBuffs.Remove(player)) return;
        state.Area.RemoveStatBuff(new EntityId(state.Owner), state);
        state.Area.Buffs.Clear(state.Owner, BeheadBuffRow, state.Owner);
    }
}
