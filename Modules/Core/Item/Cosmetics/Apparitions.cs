using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Program;

namespace GameServer.Modules.CosmeticsAndPets;

// The area tick owns both phases. An old module cannot schedule a new rise after a reload.
internal sealed class Apparitions : IDisposable
{
    // EmpyreanDemon's fade-out starts at 6.15 s. Leave the animation time to finish before removal.
    const double Visible = 8.25, Hidden = 3.75;

    internal sealed record Art(string Model, string Type);

    readonly Dictionary<int, Art> catalog = LoadArt();

    internal static Dictionary<int, Art> LoadArt()
    {
        var misc = ClientTables.TableOrEmpty("MiscObjects");
        var effects = ClientTables.TableOrEmpty("MicrotransactionPeriodicCharacterEffectVariations");
        var candidates = new Dictionary<int, string>();
        foreach (var row in effects)
            if (row.IntOrNull("MiscObject") is int index && index >= 0 && index < misc.Count
                && misc[index].TextOrNull("EffectVirtualPath") is { Length: > 0 } path)
                candidates[row.Int("__col3")] = path;

        // EffectObject writes Positioned then Animated. In particular a StateMachine reads past its blob.
        var paths = candidates.Values.ToHashSet(StringComparer.Ordinal);
        var types = ObjectTypes.All().Where(t => paths.Contains(t.Type)
            && ObjectTypes.Components(t.Row) is ["Positioned", "BaseEvents", "Animated", "LimitedLifespan"]
                or ["Positioned", "BaseEvents", "Animated", "LimitedLifespan", "Functions"])
            .Select(t => t.Type).ToHashSet(StringComparer.Ordinal);
        var result = new Dictionary<int, Art>();
        foreach (var row in effects)
        {
            if (row.TextOrNull("AOFile") is not { Length: > 0 } model) continue;
            int variation = row.Int("__col3");
            result[variation] = new(model, candidates.TryGetValue(variation, out var path) && types.Contains(path)
                ? path : EffectObject.TypePath);
        }
        return result;
    }

    sealed class Cycle(GameArea area)
    {
        public readonly GameArea Area = area;
        public List<InstanceMicrotransactions.Equipped>? Worn;
        public Art? Art;
        public uint Entity;
        public double Next;

        public void Remove(Player player)
        {
            if (Entity == 0) return;
            uint id = Entity;
            Entity = 0;
            var bytes = InstanceProtocol.RemoveObject(id);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(6), uint.MaxValue);
            void Retire(GameArea area) => area.Delta.RemoveSharedObject(id, bytes, "remove apparition");
            if (Area.Driven && !Area.Owned)
            {
                // A kept area may have no next frame until the next join. Drop its replay immediately.
                Area.Objects.RecordDirect(id, bytes, AreaDelta.Kind.Remove, player);
                Area.Defer(Retire);
            }
            else Retire(Area);
        }
    }

    readonly ConditionalWeakTable<Player, Cycle> cycles = new();
    volatile bool disposed;

    public Task Stop(Player player)
    {
        if (cycles.Remove(player, out var cycle))
            lock (cycle) cycle.Remove(player);
        return Task.CompletedTask;
    }

    public Task Tick(Player player, double seconds)
    {
        if (disposed || player.Closed || player.LeavingArea || player.PlayerLife == 0) return Stop(player);
        var cycle = cycles.GetValue(player, static p => new(p.Area));
        lock (cycle)
        {
            if (disposed || !cycles.TryGetValue(player, out var active) || active != cycle)
                return Task.CompletedTask;
            if (!ReferenceEquals(player.Area, cycle.Area)) return Stop(player);
            // The worn list is invalidated on picks, tier changes and mannequin swaps.
            if (cycle.Worn is null || !ReferenceEquals(cycle.Worn, player.Character.WornCosmetics))
            {
                int variation = global::Game.CosmeticStats(player)
                    .FirstOrDefault(s => s.Stat == Stat.ImpVariation).Value;
                cycle.Worn = player.Character.WornCosmetics;
                var art = variation > 0 ? catalog.GetValueOrDefault(variation) : null;
                if (art != cycle.Art)
                {
                    cycle.Remove(player);
                    cycle.Art = art;
                    cycle.Next = 0;
                }
            }
            if (cycle.Art is not { } current) return Task.CompletedTask;
            double now = AreaTime(player);
            if (now < cycle.Next) return Task.CompletedTask;
            if (cycle.Entity != 0)
            {
                cycle.Remove(player);
                cycle.Next = now + Hidden;
                return Task.CompletedTask;
            }
            var (x, y) = player.Walk.Position(now);
            var fx = new EffectObject(x, y, current.Model)
            {
                Parent = player.Id, AttachKind = 0, AttachFlags = 3, Awake = true
            };
            uint id = player.TakeObjectId();
            var create = InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(current.Type),
                fx.Blob(), headerU32: uint.MaxValue);
            cycle.Area.Delta.Add(id, create, "create apparition", AreaDelta.Kind.Create);
            cycle.Entity = id;
            cycle.Next = now + Visible;
        }
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        disposed = true;
        foreach (var (player, _) in cycles) Stop(player);
    }
}
