using GameServer.Core;
using GameServer.Modding;
using static Game;

/// <summary>Nightmare "Your Aura Skills that affect Allies also affect Enemies": the map stat makes every player's shareable
/// auras reach hostile monsters in radius, through the same sweep as the Ultimatum trial (<see cref="SweepEnemyAuras"/>).
/// Read from the map stat here, so player stat building is untouched.</summary>
public static class MapEnemyAuras
{
    public const string Key = "Map/PlayerAuras";
    static readonly Store<InstanceState, Field> Fields = new();

    public static bool Enabled(MapMods? mods) => mods?.Get(Stat.MapPlayerBaseAuraSkillsAffectingAlliesAlsoAffectEnemies) > 0;

    public static Func<Player, double, Task>? ForArea(Player player) =>
        Enabled(MapModsOf(player)) ? Fields.GetValue(player.Instance, _ => new(player)).Tick : null;

    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable { public void Dispose() { foreach (var field in Fields) field.Value.Stop(); } }

    sealed class Field(Player first)
    {
        readonly GameArea area = first.Area;
        readonly Dictionary<uint, EnemyAuraRecipient> state = [];
        double next;
        volatile bool stopped;

        public Task Tick(Player player, double seconds)
        {
            double now = AreaTime(player);
            if (stopped || now < next || !IsMonsterRunner(player) || player.Paused || player.Closed || player.LeavingArea) return Task.CompletedTask;
            next = now + .25;
            var casters = new List<Player>();
            if (player.HasClient && player.Instance.Player(player.Id) is not null) casters.Add(player);
            foreach (var peer in player.Instance.PlayersExcept(player.Id))
                if (peer.HasClient && ReferenceEquals(peer.Instance, player.Instance)) casters.Add(peer);
            SweepEnemyAuras(player, casters.Where(c => c.PlayerLife > 0), Key, state, now, skipHidden: true);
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
