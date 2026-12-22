using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

namespace GameServer.Modules.Delirium;

/// <summary>
/// Spatial Distortion (Mods <c>MonsterAfflictionMagicRandomPackTeleport</c>): the apparition
/// (<see cref="DeliriumApparitions"/>) casts at the player's place (GrantedEffects <c>AfflictionPackTeleport</c>): lightning
/// damage in an area, and the carrier's whole pack stands there.
/// <para>Measured in the official recordings (5 carriers in three areas, frames of 33 ms): the beam goes to the spot 25
/// cells before the target's place at the use, or to the daemon's own cell when the target is nearer. The apparition casts
/// at the target's cell of that moment. At three quarters of the cast the area hits, and the living members of the carrier's
/// pack are at the target in the formation they had, the carrier on the target's cell. Other packs stay. The radius is the
/// client's own (its action class: 30 cells, less the skill's 25%).</para>
/// <para>Own choice: the corpse of a carrier that died after the beam landed stays where it is (the official one goes with
/// the pack). The modifier's <c>corpse_cannot_be_destroyed</c> stat still protects that corpse. The official daemon also
/// sends a second 0x1ce of a third skill on a non-monster object; the server does not send it.</para>
/// </summary>
static class DeliriumPackTeleport
{
    const string CorpseProtectionKey = "DeliriumSpatialDistortion";
    const double HitPart = .75;
    const int Before = 25;

    public static readonly DeliriumApparitions.Kind Kind = new("Spatial Distortion", "Metadata/Monsters/LeagueAffliction/AfflictionSkillDaemonPackTeleport",
        ["AfflictionBeamMonsterGTPackTeleport", "AfflictionBeamMonsterTBPackTeleport"], 0, null,
        "Metadata/Monsters/LeagueAffliction/AfflictionSkillDaemonMonsterPackTeleport__", ["AfflictionPackTeleport"], 0, Spot, Teleport);

    static readonly IReadOnlyDictionary<uint, int> CorpseProtection = new Dictionary<uint, int> { [Stat.CorpseCannotBeDestroyed] = 1 };

    public static void EnsureMod(SpawnedMonster monster)
    {
        if (!monster.TemporaryStats.ContainsKey(CorpseProtectionKey))
            monster.SetTemporaryStats(CorpseProtectionKey, CorpseProtection);
    }

    static (int X, int Y) Spot(Player player, (int X, int Y) from, (int X, int Y) aim)
    {
        double distance = Dist(from, aim);
        if (distance <= Before) return from;
        double part = (distance - Before) / distance;
        return CampaignBossHelpers.WalkableNear(player, ((int)Math.Round(from.X + (aim.X - from.X) * part), (int)Math.Round(from.Y + (aim.Y - from.Y) * part)));
    }

    // The carrier's death does not stop it.
    static async Task Teleport(Player player, DeliriumDeathDaemon apparition, Player target, SpawnedMonster carrier, DeliriumApparitions.Run run)
    {
        if (await DeliriumApparitions.Cast(Kind, player, apparition, target) is not var (cast, effect, start, aim, _)) return;
        // The skill has no Area type, so BossKits.AreaRadius names no radius and the hit comes without one: it gets it here,
        // or the defences against area damage would not count.
        var stats = GolemData.Skill(SkillsFor(player), effect, apparition.Monster.Level).Stats;
        double radius = SkillArea.Radius(ActionClasses.OfEffect(effect)?.BaseRadius ?? 0, key => stats.GetValueOrDefault(key), spell: true);
        var attack = cast with { AreaRadius = radius };

        if (!await apparition.Until(player, start + attack.Seconds * HitPart, run.Stopping) || apparition.Viewer(player) is not { } there) return;
        await Bring(there, carrier, aim);
        await StagedAttack.HitPlayers(apparition.Instance, apparition.Id, apparition.Monster, attack,
            cell => Dist(aim, cell) <= radius, () => run.Current() && apparition.Viewer(player) is not null);
        await DeliriumApparitions.End(Kind, player, apparition, start + attack.Seconds, run);
    }

    // Packmates may be arbitrarily far apart. PackId is fixed on admission.
    static readonly ConditionalWeakTable<GameArea, PackIndex> Packs = new();
    sealed class PackIndex
    {
        int version = -1;
        readonly Dictionary<int, List<(uint Id, SpawnedMonster Monster)>> groups = [];

        public List<(uint Id, SpawnedMonster Monster)> Members(GameArea area, SpawnedMonster carrier)
        {
            if (carrier.PackId == 0)
                return area.Monsters.TryGetValue(carrier.ObjectId, out var current) && ReferenceEquals(current, carrier)
                    ? [(carrier.ObjectId, carrier)] : [];
            if (version != area.MonstersVersion)
            {
                groups.Clear();
                foreach (var (id, m) in area.Monsters)
                {
                    if (m.PackId == 0) continue;
                    if (!groups.TryGetValue(m.PackId, out var group)) groups[m.PackId] = group = [];
                    group.Add((id, m));
                }
                version = area.MonstersVersion;
            }
            return groups.GetValueOrDefault(carrier.PackId) ?? [];
        }
    }

    // The living of the pack go to the place, each as far from the carrier as it was, and choose anew what they do.
    static async Task Bring(Player player, SpawnedMonster carrier, (int X, int Y) to)
    {
        var area = player.Area;
        var landed = new List<(uint Id, SpawnedMonster Monster, (int X, int Y) At, bool Ended)>();
        using (ProjectileMutation(player))
        {
            double now = AreaTime(player);
            var from = carrier.Walk.Position(now);
            foreach (var (id, monster) in Packs.GetOrCreateValue(area).Members(area, carrier))
            {
                if (!DeliriumApparitions.Awake(player, id, monster)) continue;
                var was = monster.Walk.Position(now);
                var at = CampaignBossHelpers.WalkableNear(player, (to.X + was.X - from.X, to.Y + was.Y - from.Y));
                bool ended = monster.StageRunning
                    || monster.QueuedActionGeneration == monster.ActionGeneration
                    || monster.SwingGeneration == monster.ActionGeneration;
                ReleaseInterruptedAction(monster, now);
                monster.ActionGeneration++;
                CancelMonsterAction(area, monster);
                monster.MeleeClock = null;
                monster.ClientActionWalkStop = null;
                monster.KnockbackPending = null;
                monster.NativeKnockbackPending = null;
                monster.ReturningHome = false;
                monster.Aggro = true;
                monster.ForgetSpawnAnchor();
                monster.LastTarget = null;
                monster.Walk.Teleport(at.X, at.Y, now);
                area.Grid.Set(new(id), at, monster.StopRange);
                landed.Add((id, monster, at, ended));
            }
        }
        foreach (var (id, monster, at, ended) in landed)
            if (ended)
                await SendWorldRecords(player, id, () => [InstanceProtocol.ActionEnded(id), MonsterPositionCorrection(id, monster, at)],
                    $"0x01ac/0x01b7 Spatial Distortion monster 0x{id:x} at ({at.X}, {at.Y})");
            else
                await SendWorldRecord(player, id, MonsterPositionCorrection(id, monster, at),
                    $"0x01b7 Spatial Distortion monster 0x{id:x} at ({at.X}, {at.Y})");
    }
}
