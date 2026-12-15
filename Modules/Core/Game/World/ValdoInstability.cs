using GameServer.Core.World;
using GameServer.Modding;

public static partial class Game
{
    internal static class ValdoInstability
    {
        const ushort BuffRow = 2327;
        const int MaxStacks = 500;
        const double DurationSeconds = 3;
        // shortcut: combat data gives no coefficient or blast radius; keep these estimates until measured in game.
        const int DamagePerStack = 100, BlastRadius = 15;
        sealed record Charge(int Stacks, double EndsAt, int PendingBlast = 0);
        static readonly RuleTable<InstanceState, Dictionary<string, Charge>> Charges = new();

        internal static void Register(string owner)
        {
            GameEvents.Kill.Add(owner, OnKill);
            GameEvents.AreaTick.Add(owner, player => Enabled(player) ? Tick : null);
            GameEvents.PlayerEntered.Add(owner, Enter);
            GameEvents.PlayerDied.Add(owner, (player, _) =>
            {
                if (player.Instance is { } instance && Charges.TryGetValue(instance, out var state))
                    lock (state)
                    {
                        state.Remove(CharacterName(player));
                        player.Area.Buffs.Clear(player.Id, BuffRow, player.Id);
                    }
                return Task.CompletedTask;
            });
        }

        static bool Enabled(Player player) => MapModsOf(player)?.Get(Stat.MapPlayersGainInstabilityOnKill) > 0;

        static void OnKill(KillContext kill)
        {
            var player = kill.Player;
            if (!kill.PlayerKill || !kill.Monster.Hostile || player.PlayerLife == 0 || player.LeavingArea
                || player.Instance is not { } instance || !Enabled(player)) return;

            var state = Charges.GetValue(instance, static _ => new());
            double now = AreaTime(player);
            lock (state)
            {
                var old = state.GetValueOrDefault(CharacterName(player));
                int stacks = 1, pendingBlast = old?.PendingBlast ?? 0;
                if (old is not null)
                {
                    if (now >= old.EndsAt) pendingBlast += old.Stacks;
                    else stacks = Math.Min(MaxStacks, old.Stacks + 1);
                }
                var charge = new Charge(stacks, now + DurationSeconds, pendingBlast);
                state[CharacterName(player)] = charge;
                Show(player, charge, now);
            }
        }

        static Task Enter(Player player)
        {
            if (player.Instance is { } instance && Charges.TryGetValue(instance, out var state))
                lock (state)
                    if (state.TryGetValue(CharacterName(player), out var charge)) Show(player, charge, AreaTime(player));
            return Task.CompletedTask;
        }

        static void Show(Player player, Charge charge, double now) =>
            player.Area.Buffs.Set(player.Id, new(BuffRow, player.Id, U68: Buff.Seconds(charge.EndsAt - now),
                Stacks: (ushort)charge.Stacks));

        static Task Tick(Player player, double _)
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0
                || player.Instance is not { } instance || !Charges.TryGetValue(instance, out var state)
                || InGracePeriod(player)) return Task.CompletedTask;

            int stacks;
            double now = AreaTime(player);
            lock (state)
            {
                if (!state.TryGetValue(CharacterName(player), out var charge)) return Task.CompletedTask;
                stacks = charge.PendingBlast;
                if (now >= charge.EndsAt)
                {
                    stacks += charge.Stacks;
                    state.Remove(CharacterName(player));
                    player.Area.Buffs.Clear(player.Id, BuffRow, player.Id);
                }
                else if (stacks > 0) state[CharacterName(player)] = charge with { PendingBlast = 0 };
            }
            if (stacks == 0) return Task.CompletedTask;

            var at = player.Walk.Position(now);
            int damage = stacks * DamagePerStack;
            var packet = DamagePacket.Of(DamageType.Physical, damage, damage);
            using (ProjectileMutation(player, advance: false))
            {
                ApplyImmediateSelfHitLocked(player, packet, now, "death from Valdo instability");
                foreach (var ally in CampaignBossHelpers.ActivePlayers(player))
                    if (ally != player && ally.PlayerLife > 0 && !InGracePeriod(ally)
                        && Dist(at, ally.Walk.Position(now)) <= BlastRadius)
                        ApplyImmediateSelfHitLocked(ally, packet, now, "death from nearby Valdo instability");
            }
            return Task.CompletedTask;
        }
    }
}
