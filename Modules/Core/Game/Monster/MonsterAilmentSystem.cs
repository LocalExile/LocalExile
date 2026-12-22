/// <summary>
/// The monsters' chill, freeze and shock, knockbacks and proliferation, presented once for the area: every two frames,
/// right before the AI decides (a chill re-times the walks it reads, as in the AI pass that used to run it), what changed
/// is written to every player who has the monster awake, its buffs naming their source as that player's client knows it
/// (ForObserver). Only the area's first player was sent them while the pass ran on its loop.
/// </summary>
public static partial class Game
{
    // Some effects are written directly by skills and encounter scripts. Gather those changes
    // alongside the awake list, once per area, including corpse sources. Keep id order for ties.
    sealed class MonsterActivity
    {
        public readonly List<(uint Id, SpawnedMonster Monster)> Awake = [], Elemental = [], Burning = [], Presentation = [];
        public readonly HashSet<uint> Contagions = [], Drains = [], HitTargets = [];
        public readonly List<EntityId> Near = [];
        public readonly HashSet<uint> ElementalRecipients = [], IgniteRecipients = [];
        public readonly Dictionary<(uint Id, MonsterElementalAilments.Kind Kind), SpreadChoice> Effects = [];
        public readonly Dictionary<uint, (uint From, MonsterIgnites.SpreadingIgnite Ignite, int Conversion)> Ignites = [];
        // What copies spread on this tick (ProliferatedCopiesSpread): the ailments and ignites that are no copies, and
        // where those of each holder start and how many they are.
        public readonly List<(SpawnedMonster? Origin, MonsterElementalAilments.Effect Effect)> FirstEffects = [];
        public readonly List<(uint From, MonsterIgnites.SpreadingIgnite Ignite, int Conversion)> FirstIgnites = [];
        public readonly Dictionary<object, (int Start, int Count)> Holders = new(ReferenceEqualityComparer.Instance);
        public readonly List<uint> Order = [];
        public long Frame = -1;
        public int Version = -1;
        public int Living;

        public void ObserveDots(uint id, SpawnedMonster m)
        {
            if (!m.Contagion.Idle || m.Bane is not null) Contagions.Add(id);
            if (!m.EssenceDrain.Idle || m.EssenceDrain.Buff is not null) Drains.Add(id);
        }

        public void Refresh(Player player, double now)
        {
            var area = player.Area;
            // Input or a timer can already have advanced movement to the current frame.
            var walks = area.Driven && player.Instance is { } instance
                && AreaWalks.TryGetValue(instance.World, out var state) && state.SteppedTo < area.Time ? state : null;
            walks?.Sample.Begin(area);
            var roster = Roster(area);
            bool first = Frame < 0;
            Frame = area.Frame;
            Version = area.MonstersVersion;
            Awake.Clear();
            Presentation.Clear();
            Elemental.Clear();
            Burning.Clear();
            Living = 0;
            roster.NextExpiry = double.PositiveInfinity;
            var members = roster.Members;
            for (int i = 0; i < members.Count; i++)
            {
                var (id, m, mods, counted) = members[i];
                if (walks is not null) walks.Sample.Observe(player, id, m, walks.SteppedTo);
                bool include = MonsterLiving(m);
                if (!ReferenceEquals(m.Mods, mods) || include != counted)
                {
                    members[i] = (id, m, m.Mods, include);
                    if (!ReferenceEquals(m.Mods, mods)) roster.IndexMods(id, m);
                    if (include != counted) roster.Changed.Add(id);
                }
                if (!m.Dead) roster.NextExpiry = Math.Min(roster.NextExpiry, m.ExpiresAt);
                // On a module reload the recipients outlive the previous module's index.
                if (first && area.HasProliferatedAilments && !m.Ailments.Idle) ElementalRecipients.Add(id);
                if (first && area.HasProliferatedIgnites && !m.Ignites.Idle) IgniteRecipients.Add(id);
                if (!m.Ailments.Idle && !(m.Dead && (m.CorpseConsumed || m.Ailments.Shattered)))
                    Elemental.Add((id, m));
                if (m.Ignites.MaySpread)
                {
                    if (m.Dead && m.Ignites.Idle && !m.Ignites.IgnitedAt(now)) m.Ignites.RetireCorpse();
                    else Burning.Add((id, m));
                }
                bool alive = !m.Dead && m.Life > 0;
                if (alive) Living++;
                if (m.Asleep) continue;
                if (alive) Awake.Add((id, m));
                // This pass also clocks independent effects such as ground slows, vines, traps,
                // knockbacks, and a pending freeze buildup. They can exist on an ailment-idle target.
                if (alive || !m.CorpseConsumed && !m.Ailments.Shattered
                    && (!m.Ailments.Idle || !m.RuleAilments.Idle || m.TemporaryAllyUntil > 0
                        || m.KnockbackPending is not null || BearTraps.TryGetValue(m, out _)
                        || ExtinguishedMonsters.TryGetValue(m, out _)))
                    Presentation.Add((id, m));
            }
            walks?.Sample.End();
        }
    }
    static readonly Store<GameArea, MonsterActivity> Activities = new();

    public static void StartMonsterAilments(GameArea area, Player player, object source)
    {
        var frames = player.Frames;
        area.Systems.Add("monster ailments", AreaPhase.Ai, a =>
        {
            if (!CurrentGameWork || frames.View is not { } view || view.Paused || view.Closed || !view.Connection.PlayerSent) return;
            IReadOnlyList<(byte[] Packet, string Log)> changes;
            // The mutation takes the experience gate, then the area's frame: taking Monsters first here deadlocked against a
            // monster spawn holding the gate (live 2026-11-20, the Prison's held-back monsters revealed).
            using (ProjectileMutation(view, phase: "ailments"))
                changes = AreaAilmentChangesReadOnlyLocked(view, Math.Max(ProjectileWorldTime(view), a.Time));
            if (changes.Count == 0) return;
            // Once, for every client in the area.
            foreach (var (packet, log) in changes)
                a.Delta.Add(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(2)), packet, log);
        }, order: -1, source: source);
    }
}
