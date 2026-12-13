using GameServer.Core.Projectiles;
using GameServer.Core.World;
using static Game;

internal static class LioneyeRetractArrows
{
    const int Retract = 10694;
    const double Duration = 3.7, Contact = 2.49318, AttachmentSeconds = 18;
    const int MaxAttachments = 24;
    const string ReturnArrow = "Metadata/Projectiles/LegionLioneyeRetractProjectile";

    sealed record Attachment(WeakReference<Player> Target, int Epoch, double? Death, (int X, int Y) Point, double Expires);
    static readonly RuleTable<SpawnedMonster, List<Attachment>> Attachments = new();

    internal static bool IsSnipe(int? effect) => effect is 10691 or 10693 or 10756 or 10757;

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) => variety?.Row == 7723 && effect == Retract;

    internal static MonsterAttack Build(Player player, MonsterCatalog.Variety variety, byte level, ushort skillId)
    {
        var attack = BossKits.AttackFor(player, variety, level, Retract, skillId);
        return attack with
        {
            Effect = Retract, Seconds = Duration, Use = null, Projectile = null, Ranged = true,
        };
    }

    static bool Active(Attachment attached, double now) => now < attached.Expires
        && attached.Target.TryGetTarget(out var target) && target.ProjectileEpoch == attached.Epoch
        && target.LastLifeEndedAt == attached.Death && StagedAttack.Eligible(target, target.Instance);

    internal static void Attach(Player target, HostileProjectileOffense shot, ProjectileDamage contact)
    {
        if (shot.Monster.Variety?.Row != 7723 || !IsSnipe(shot.Attack.Effect)
            || contact.IsArea || !StagedAttack.Eligible(target, target.Instance) || StagedAttack.HeldGeneral(shot.Monster)
            || !MonsterPresent(target, shot.MonsterId, shot.Monster)) return;
        double now = Math.Max(AreaTime(target), contact.At / (double)ProjectileRuntime.QuantaPerSecond);
        var list = Attachments.GetOrCreateValue(shot.Monster);
        var at = ((int)Math.Round(contact.Position.X), (int)Math.Round(contact.Position.Y));
        lock (list)
        {
            list.RemoveAll(arrow => !Active(arrow, now));
            if (list.Count == MaxAttachments) list.RemoveAt(0);
            list.Add(new(new(target), target.ProjectileEpoch, target.LastLifeEndedAt, at, now + AttachmentSeconds));
        }
    }

    internal static bool HasArrows(SpawnedMonster monster, double now)
    {
        if (monster.Dead || monster.Life == 0 || !Attachments.TryGetValue(monster, out var list)) return false;
        lock (list)
        {
            list.RemoveAll(arrow => !Active(arrow, now));
            return list.Count > 0;
        }
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, double start, double seconds, ushort sequence)
    {
        if (!await WaitMonsterActionTime(player, id, monster, action, start + seconds * Contact / Duration)) return;
        var skills = SkillsFor(player);
        if (skills.Projectile(ReturnArrow) is not { } asset || !Attachments.TryGetValue(monster, out var list)) return;
        if (player.Instance is not { } instance) return;
        var session = ProjectilesFor(player);
        if (!session.Active) return;
        double now = AreaTime(player);
        Attachment[] returning;
        lock (list)
        {
            returning = list.Where(arrow => Active(arrow, now) && arrow.Target.TryGetTarget(out var target)
                && ReferenceEquals(target.Instance, instance)).ToArray();
            list.Clear();
        }

        session.Advance();
        bool Current() => ReferenceEquals(player.Instance, instance) && MonsterActionCurrent(player, id, monster, action);
        var destination = monster.Walk.Position(now);
        var arrowShot = new SkillCatalog.MonsterProjectileInfo(asset.Id, asset.Speed, false,
            skills.ProjectileContactCells(asset.Id) ?? 1);
        foreach (var arrow in returning)
        {
            double distance = Dist(arrow.Point, destination);
            if (distance <= 1) continue;
            session.Schedule(session.Runtime.Now, Current, () =>
            {
                var use = MonsterProjectileUse(session, id, monster, attack, arrowShot, action,
                    orderedAim: destination, sequence: sequence, releasedFrom: arrow.Point);
                return use with { Profile = use.Profile with { Count = 1, Range = distance, Pierce = -1 } };
            });
        }
    }
}
