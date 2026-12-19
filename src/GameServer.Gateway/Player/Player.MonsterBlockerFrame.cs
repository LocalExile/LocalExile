using System.Diagnostics;
using GameServer.Core.World;

public sealed partial class Player
{
    MonsterBlockerFrame? monsterFrame;
    // Pooled top-level blocker frame reused across BeginMonsterBlockerFrame calls so 1,000-monster frames do not allocate
    // fresh BlockerSet/Dictionary/List buffers every tick.
    MonsterBlockerFrame? pooledFrame;
    // The frame the last path search outside a pass was answered from, and a list to read the next one's bodies into
    // (MonsterBlockers). In the area's frame.
    MonsterBlockerFrame? keptFrame;
    BodyList? spareBodies;

    /// <summary>One lock-owned position/index snapshot shared by all path orders in an AI or correction pass.</summary>
    public MonsterBlockerFrame BeginMonsterBlockerFrame(double now)
    {
        Area.AssertOwner();
        MonsterBlockerFrame frame;
        if (monsterFrame is null && pooledFrame is { } pooled)
        {
            pooledFrame = null;
            pooled.Reset(now, null);
            frame = pooled;
        }
        else frame = new MonsterBlockerFrame(this, now, monsterFrame);
        monsterFrame = frame;
        return frame;
    }

    /// <summary>The bodies a blocker frame is made of, read at one instant in the order the frame takes them. A frame is
    /// made from this list alone: two equal lists give frames that answer every question alike.</summary>
    internal sealed class BodyList
    {
        public readonly List<ClientPathfinder.Blocker> Fixed = [];
        public readonly List<ClientPathfinder.Blocker> PlayerFixed = [];
        public readonly List<(uint Id, int X, int Y)> Copies = [];
        public readonly List<(uint Id, ClientPathfinder.Blocker Body, bool BlocksPlayer)> Monsters = [];
        public (int X, int Y)? Player;
        public bool Phasing;
        public bool HasSeparatePlayerFixed;
        public bool HasAlliedMinion;

        public void Read(Player owner, double now, bool placement)
        {
            Fixed.Clear(); PlayerFixed.Clear(); Copies.Clear(); Monsters.Clear();
            Player = null;
            HasAlliedMinion = false;
            var stationary = owner.StationaryBlockers;
            var playerStationary = owner.PlayerStationaryBlockers;
            HasSeparatePlayerFixed = !ReferenceEquals(stationary, playerStationary);
            Fixed.AddRange(stationary);
            if (HasSeparatePlayerFixed) PlayerFixed.AddRange(playerStationary);
            void AddWalkingTotems(Player player)
            {
                foreach (var totem in player.Totems.All)
                {
                    if (totem.Movement is not { } movement || !totem.Alive(now)) continue;
                    var p = movement.Path.Position(now);
                    Monsters.Add((totem.Id, new(p.X, p.Y, totem.BodySize), false));
                    HasAlliedMinion = true;
                }
            }

            AddWalkingTotems(owner);
            // Another player stands where its own walk has it: every client runs the same player from the same orders.
            if (owner.Instance is { } inst)
            {
                var snap = inst.PlayersSnapshot;
                for (int i = 0; i < snap.Length; i++)
                {
                    var other = snap[i];
                    if (other.Id != owner.Id && InstancePresence.IsInGame(other) && other.PlayerLife > 0)
                    {
                        var p = other.Walk.Position(now);
                        ClientPathfinder.Blocker peerBody = new(p.X, p.Y, LivingCollision.PlayerSize);
                        Fixed.Add(peerBody);
                        if (HasSeparatePlayerFixed) PlayerFixed.Add(peerBody);
                        AddWalkingTotems(other);
                    }
                }
            }
            bool phasing = owner.IsPhasing;
            if (owner.Connection.PlayerSent && owner.PlayerLife > 0 && !phasing) Player = owner.Walk.Position(now);
            // Runtime collision follows native bodies. Proposed spawning deliberately retains its existing
            // clearance policy; it is not evidence of GGG's authoritative spawn-placement algorithm.
            // Read each registered body once in entity ID order (0x141ec5880). A retained corpse is
            // the same entity with different blocking rules, never a second collision body.
            foreach (var (id, m) in owner.Area.Monsters)
            {
                if (placement)
                {
                    if (m.Dead || m.Life == 0 || !LivingCollision.StepsWithBodies(m)) continue;
                    var p = m.Walk.Position(now);
                    AddBody(id, m, new(p.X, p.Y, LivingCollision.Size(m)));
                }
                else if (owner.MonsterBody(id, m, now) is { } body)
                    AddBody(id, m, body);
            }
            if (!placement)
            {
                foreach (var entity in owner.Area.EntityManager.BuriedMonsterEntities())
                {
                    var m = entity.MonsterComp!.Body;
                    if (owner.MonsterBody(entity.Id, m, now) is { } body)
                        AddBody(entity.Id, m, body);
                }
            }

            void AddBody(uint id, SpawnedMonster monster, ClientPathfinder.Blocker body)
            {
                bool blocksPlayer = !LivingCollision.PlayerPassesThrough(monster);
                if (!blocksPlayer) HasAlliedMinion = true;
                Monsters.Add((id, body, blocksPlayer));
            }
            // Phasing (Quartz Flask): the player and the monsters pass each other.
            Phasing = phasing;
        }

        public bool Same(BodyList other)
        {
            if (Phasing != other.Phasing || HasSeparatePlayerFixed != other.HasSeparatePlayerFixed
                || HasAlliedMinion != other.HasAlliedMinion || Player != other.Player
                || Fixed.Count != other.Fixed.Count || PlayerFixed.Count != other.PlayerFixed.Count
                || Copies.Count != other.Copies.Count || Monsters.Count != other.Monsters.Count) return false;
            for (int i = 0; i < Monsters.Count; i++)
                if (Monsters[i].Id != other.Monsters[i].Id || Monsters[i].Body != other.Monsters[i].Body
                    || Monsters[i].BlocksPlayer != other.Monsters[i].BlocksPlayer) return false;
            for (int i = 0; i < Fixed.Count; i++)
                if (Fixed[i] != other.Fixed[i]) return false;
            for (int i = 0; i < PlayerFixed.Count; i++)
                if (PlayerFixed[i] != other.PlayerFixed[i]) return false;
            for (int i = 0; i < Copies.Count; i++)
                if (Copies[i] != other.Copies[i]) return false;
            return true;
        }
    }

    public sealed class MonsterBlockerFrame : IDisposable
    {
        readonly Player owner;
        MonsterBlockerFrame? outer;
        readonly BlockerSet fixedBlockers = new();
        readonly BlockerSet playerFixedBlockers = new();
        readonly BlockerSet current = new();
        readonly BlockerSet playerCurrent = new();
        readonly Dictionary<uint, (int Body, int Current, int PlayerCurrent)> indices = [];
        readonly Dictionary<uint, IReadOnlyList<ClientPathfinder.Blocker>> views = [];
        readonly List<(uint Id, int X, int Y, int Size)> bodies = [];
        int playerBody = -1;
        IReadOnlyList<ClientPathfinder.Blocker> forPlayer = [];
        bool populated;
        double pendingNow;
        bool pendingPlacement;
        bool pendingPlayerView;

        public List<(uint Id, int X, int Y, int Size)> Bodies { get { EnsurePopulated(); return bodies; } }
        public IReadOnlyList<ClientPathfinder.Blocker> FixedBlockers { get { EnsurePopulated(); return fixedBlockers; } }
        /// <summary>What the frame was made from. Not to be changed while the frame is in use.</summary>
        internal readonly BodyList Read;

        public MonsterBlockerFrame(Player owner, double now, MonsterBlockerFrame? outer, bool placement = false)
        {
            this.owner = owner;
            Read = new BodyList();
            Reset(now, outer, placement);
        }

        // Only a pass frame (BeginMonsterBlockerFrame) is asked for ForPlayer; the others skip the player sets.
        internal MonsterBlockerFrame(Player owner, MonsterBlockerFrame? outer, BodyList read, long startedAt,
            bool playerView = false)
        {
            this.owner = owner;
            Read = read;
            this.outer = outer;
            populated = true;
            Populate(startedAt, playerView);
        }

        internal void Reset(double now, MonsterBlockerFrame? nextOuter, bool placement = false)
        {
            outer = nextOuter;
            pendingNow = now;
            pendingPlacement = placement;
            pendingPlayerView = !placement;
            populated = false;
        }

        void EnsurePopulated()
        {
            if (populated) return;
            populated = true;
            long startedAt = Stopwatch.GetTimestamp();
            Read.Read(owner, pendingNow, pendingPlacement);
            Populate(startedAt, pendingPlayerView);
        }

        void Populate(long startedAt, bool playerView)
        {
            indices.Clear();
            views.Clear();
            bodies.Clear();
            playerBody = -1;
            fixedBlockers.Reset(Read.Fixed);
            current.Reset(Read.Fixed);
            bool separatePlayer = playerView && (Read.HasSeparatePlayerFixed || Read.HasAlliedMinion);
            bool buildPlayerCurrent = separatePlayer && !Read.Phasing;
            if (separatePlayer)
            {
                var pFixed = Read.HasSeparatePlayerFixed ? Read.PlayerFixed : Read.Fixed;
                playerFixedBlockers.Reset(pFixed);
                if (buildPlayerCurrent) playerCurrent.Reset(pFixed);
            }
            for (int i = 0; i < Read.Copies.Count; i++)
            {
                var (id, x, y) = Read.Copies[i];
                ClientPathfinder.Blocker copyBody = new(x, y, LivingCollision.PlayerSize);
                int pIndex = buildPlayerCurrent ? playerCurrent.Add(copyBody) : -1;
                indices.Add(id, (bodies.Count, current.Add(copyBody), pIndex));
                bodies.Add((id, x, y, LivingCollision.PlayerSize));
            }
            if (Read.Player is { } player) playerBody = current.Add(new(player.X, player.Y, LivingCollision.PlayerSize));
            for (int i = 0; i < Read.Monsters.Count; i++)
            {
                var (id, blocker, blocksPlayer) = Read.Monsters[i];
                int pIndex = buildPlayerCurrent && blocksPlayer ? playerCurrent.Add(blocker) : -1;
                indices.Add(id, (bodies.Count, current.Add(blocker), pIndex));
                bodies.Add((id, blocker.X, blocker.Y, blocker.Size));
            }
            forPlayer = !separatePlayer
                ? (Read.Phasing ? fixedBlockers : playerBody >= 0 ? current.Without(playerBody) : current)
                : (Read.Phasing ? playerFixedBlockers : playerCurrent);
            owner.Connection.Performance.Elapsed(LatencyPhase.BlockerBuild, startedAt);
        }

        /// <summary>What stands in the player's way.</summary>
        public IReadOnlyList<ClientPathfinder.Blocker> ForPlayer { get { EnsurePopulated(); return forPlayer; } }

        public void MovePlayer(int x, int y)
        {
            if (!populated) return;
            if (playerBody >= 0) current.Replace(playerBody, new(x, y, LivingCollision.PlayerSize));
        }

        public IReadOnlyList<ClientPathfinder.Blocker> For(uint self)
        {
            EnsurePopulated();
            // A monster that phases through objects is stopped by no living body (LivingCollision.Phases).
            if (owner.Area.Monsters.TryGetValue(self, out var mover) && LivingCollision.Phases(mover)) return fixedBlockers;
            if (!indices.TryGetValue(self, out var index)) return current;
            if (!views.TryGetValue(self, out var view)) views[self] = view = current.Without(index.Current, -1);
            return view;
        }

        public void Move(uint id, int x, int y)
        {
            if (!populated) return;
            // A nonblocking actor still takes movement turns, but has no body entry to update.
            if (!indices.TryGetValue(id, out var index)) return;
            var before = bodies[index.Body];
            ClientPathfinder.Blocker moved = new(x, y, before.Size);
            current.Replace(index.Current, moved);
            if (index.PlayerCurrent >= 0) playerCurrent.Replace(index.PlayerCurrent, moved);
            bodies[index.Body] = (id, x, y, before.Size);
        }

        /// <summary>The body is gone from here on (a corpse cleared in its own turn of a frame).</summary>
        public void Remove(uint id)
        {
            if (!populated) return;
            if (!indices.Remove(id, out var index)) return;
            current.Remove(index.Current);
            if (index.PlayerCurrent >= 0) playerCurrent.Remove(index.PlayerCurrent);
            bodies[index.Body] = (id, current[index.Current].X, current[index.Current].Y, -1);
        }

        public void Dispose()
        {
            owner.monsterFrame = outer;
            if (outer is null && owner.pooledFrame is null && !ReferenceEquals(owner.keptFrame, this))
                owner.pooledFrame = this;
        }
    }
}
