/// <summary>
/// The monsters' chill, freeze and shock, knockbacks and proliferation, presented once for the world as a native
/// <see cref="World.Effects"/> (<see cref="ITimedEffect"/>) stepped inside <see cref="World.Step"/>.
/// </summary>
public static partial class Game
{
    public static void StartMonsterAilments(World area, Player player, object source) =>
        area.Effects.Add(new MonsterAilmentsWorldEffect(area, player.Frames, source));

    sealed class MonsterAilmentsWorldEffect(World area, AreaFrames frames, object source) : ITimedEffect
    {
        public bool Active => true;
        public bool Dead => false;
        public object? Source => source;

        public void Update(float dt)
        {
            if (!CurrentGameWork || frames.View is not { } view || view.Paused || view.Closed || !view.Connection.PlayerSent) return;
            IReadOnlyList<(byte[] Packet, string Log)> changes;
            using (ProjectileMutation(view, phase: "ailments"))
                changes = AreaAilmentChangesReadOnlyLocked(view, Math.Max(ProjectileWorldTime(view), area.Time));
            if (changes.Count == 0) return;
            foreach (var (packet, log) in changes)
                area.Delta.Add(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(2)), packet, log);
        }
    }
}
