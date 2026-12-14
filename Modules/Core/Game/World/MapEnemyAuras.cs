using GameServer.Core;
using GameServer.Modding;
using static Game;

/// <summary>Nightmare "Your Aura Skills that affect Allies also affect Enemies": the map stat makes every player's shareable
/// auras reach hostile monsters in radius, through the same sweep as the Ultimatum trial (<see cref="SweepEnemyAuras"/>).
/// A caster's own modifier also works outside a map. Sweep once when both apply.</summary>
public static class MapEnemyAuras
{
    public const string Key = "Map/PlayerAuras";
    static readonly Store<InstanceState, Field> Fields = new();

    public static bool Enabled(MapMods? mods) => mods?.Get(Stat.MapPlayerBaseAuraSkillsAffectingAlliesAlsoAffectEnemies) > 0;

    public static Func<Player, double, Task>? ForArea(Player player) =>
        Fields.GetValue(player.Instance, _ => new(player)).Tick;

    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable { public void Dispose() { foreach (var field in Fields) field.Value.Stop(); } }

    sealed class Field(Player first)
    {
        readonly GameArea area = first.Area;
        readonly Dictionary<uint, EnemyAuraRecipient> state = [];
        double next;
        volatile bool stopped;

        static bool Projects(Player caster, bool map) =>
            caster.PlayerLife > 0 && caster.SharedAuras.Count != 0
            && (map || PlayerStatValues(caster).GetValueOrDefault(Stat.BaseAuraSkillsAffectingAlliesAlsoAffectEnemies) != 0)
            && PlayerStatValues(caster).GetValueOrDefault(Stat.NonCurseAurasOnlyApplyToYouAndLinkedTargets) == 0;

        public Task Tick(Player player, double seconds)
        {
            double now = AreaTime(player);
            if (stopped || now < next || !IsMonsterRunner(player) || player.Paused || player.Closed || player.LeavingArea) return Task.CompletedTask;
            next = now + .25;
            bool map = Enabled(MapModsOf(player));
            List<Player>? casters = null;
            if (player.HasClient && player.Instance.Player(player.Id) is not null && Projects(player, map))
                (casters ??= []).Add(player);
            foreach (var peer in player.Instance.PlayersExcept(player.Id))
                if (peer.HasClient && ReferenceEquals(peer.Instance, player.Instance) && Projects(peer, map))
                    (casters ??= []).Add(peer);
            if (casters is not null) SweepEnemyAuras(player, casters, Key, state, now, skipHidden: true);
            else if (state.Count > 0) ReleaseEnemyAuras(player.Area, Key, state);
            return Task.CompletedTask;
        }

        public void Stop()
        {
            if (stopped) return;
            stopped = true;
            if (area.Driven && !area.Owned) area.Defer(world => ReleaseEnemyAuras(world, Key, state));
            else ReleaseEnemyAuras(area, Key, state);
        }
    }
}
