using GameServer.Core.Protocol.Instance;
using static Game;

// AreaDelay continuations may be discarded on unload. Keep the cleanup with the original
// area so a departing target cannot strand a burrow, an effect or a summoned pod.
internal sealed class StagedAttack : IDisposable
{
    static readonly RuleTable<GameArea, HashSet<StagedAttack>> Active = new();
    readonly GameArea area;
    readonly HashSet<StagedAttack> active;
    readonly Action<GameArea> end;

    internal StagedAttack(GameArea area, Action<GameArea> end)
    {
        this.area = area;
        this.end = end;
        active = Active.GetOrCreateValue(area);
        lock (active) active.Add(this);
        if (!CurrentGameRules) Dispose();
    }

    public void Dispose()
    {
        if (area.Driven && !area.Owned) area.Defer(Finish);
        else Finish(area);
    }

    void Finish(GameArea world)
    {
        lock (active) if (!active.Remove(this)) return;
        end(world);
    }

    internal static void CleanupOnUnload()
    {
        foreach (var (area, attacks) in Active)
        {
            void Clear(GameArea world)
            {
                StagedAttack[] copy;
                lock (attacks) copy = [.. attacks];
                foreach (var attack in copy) attack.Finish(world);
            }
            if (area.Driven && !area.Owned) area.Defer(Clear);
            else Clear(area);
        }
    }

    // Planted hazards run on the area clock. Their original AI target's update
    // generation may expire while another player is still in this instance.
    internal static void After(Player player, double delay, Func<Task> work) =>
        SendAfter(player, delay, async () =>
        {
            AreaUpdateContext.Value = null;
            Program.ActingPlayer.Value = null;
            Program.ProjectileOutputGuard.Value = null;
            if (CurrentGameRules) await work();
        });

    internal static StagedAttack Visual(Player player, uint id) =>
        new(player.Area, area => ArenaHazards.RetireObjects(area, [id]));

    internal static StagedAttack Body(Player player, uint id, SpawnedMonster body)
    {
        var instance = player.Instance;
        return new(player.Area, world =>
        {
            if (!ReferenceEquals(world.Monsters.GetValueOrDefault(id), body)) return;
            world.Monsters.Remove(id);
            instance.World.MonsterOrigins.TryRemove(id, out _);
            ArenaHazards.RetireObjects(world, [id]);
        });
    }

    internal static StagedAttack Submerge(Player player, uint id, SpawnedMonster monster, bool hidden = false)
    {
        bool immune = monster.DamageImmune, nonBlocking = monster.NonBlocking;
        monster.DamageImmune = monster.NonBlocking = true;
        NotifyConduitTargetChanged(monster, AreaTime(player));
        return new(player.Area, area =>
        {
            monster.DamageImmune = immune;
            monster.NonBlocking = nonBlocking;
            if (hidden && ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster)
                && MonsterStateMachine.TrySet(player, id, monster, "no_render", 0, out var packet) && packet is not null)
                area.Delta.Add(id, packet);
        });
    }

    internal void ExpireAfter(Player player, double seconds) =>
        After(player, seconds, () => { Dispose(); return Task.CompletedTask; });

    internal static StagedAttack Effects(GameArea area, List<CampaignBossHelpers.TimedEffect> effects) =>
        new(area, world => ArenaHazards.RetireObjects(world, [.. effects.Select(effect => effect.Id)]));

    internal static async Task HitPlayers(InstanceState instance, uint id, SpawnedMonster source, MonsterAttack attack,
        Func<(int X, int Y), bool> inside, Func<bool> current, Func<uint, bool>? contact = null)
    {
        foreach (var peer in instance.PlayersSnapshot)
            if (Eligible(peer, instance))
                await ArenaHazards.Hit(peer, id, source, attack, inside,
                    () => Eligible(peer, instance) && current() && !HeldGeneral(source)
                        && ReferenceEquals(peer.Area.Monsters.GetValueOrDefault(id), source),
                    1, true, true, contact);
    }

    // A revealed Legion shell can take damage with ScriptHeld cleared. It remains
    // scripted until breakout replaces it with a new, ordinary actor.
    internal static bool HeldGeneral(SpawnedMonster monster) =>
        (monster.Scripted || monster.ScriptHeld || monster.EntranceGrace || monster.OnNonLethalZero is not null
            || monster.WorldHidden || monster.Asleep)
        && (monster.Variety?.Row is 7723 or 7754
            || monster.Variety?.Id.StartsWith("Metadata/Monsters/LegionLeague/", StringComparison.Ordinal) == true);

    internal static bool Present(Player peer, InstanceState instance) =>
        ReferenceEquals(peer.Instance, instance) && InstancePresence.IsInGame(peer)
        && peer.PendingTransfer is null && !peer.RageRetired;

    // A departing target can still be in the instance snapshot while a guest is playing.
    internal static Player? Viewer(Player target, InstanceState instance, GameArea area)
    {
        if (Present(target, instance) && ReferenceEquals(target.Area, area)) return target;
        foreach (var peer in instance.PlayersSnapshot)
            if (Present(peer, instance) && ReferenceEquals(peer.Area, area)) return peer;
        return null;
    }

    internal static bool Eligible(Player peer, InstanceState instance) =>
        Present(peer, instance) && !peer.Paused && !peer.Immune && peer.PlayerLife > 0 && !InGracePeriod(peer);
}
