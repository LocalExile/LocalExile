using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

internal static class BeidatLeap
{
    const int Leap = 10544;
    const int Immediate = 7331, Delayed = 7356, LightningTrigger = 10235, Lightning = 7357;
    const double NativeSeconds = 1.833;
    internal static readonly IReadOnlyList<int> Impacts = [Immediate, Delayed, Lightning];

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) => variety?.Row == 9413 && effect == Leap;
    internal static bool IsChild(int effect) => effect == LightningTrigger || Impacts.Contains(effect);

    internal static MonsterAttack BuildImpact(Player player, MonsterCatalog.Variety variety, byte level, int effect,
        ushort skillId)
    {
        var attack = BossKits.AttackFor(player, variety, level, effect, skillId);
        var native = GolemData.Skill(SkillsFor(player), effect, level);
        int Get(uint key) => native.Stats.GetValueOrDefault(key);
        var damage = attack.Damage;
        if (damage.IsZero && Monsters.BaseDamage(variety, level) is { } baseDamage)
            damage = DamagePacket.Of(effect == Lightning ? DamageType.Lightning : DamageType.Physical,
                baseDamage.Min, baseDamage.Max).Scale(native.Multiplier);
        int lightningConversion = Get(Stat.SkillPhysicalDamagePctToConvertToLightning);
        if (lightningConversion > 0)
            damage = damage.Convert(new DamageConversion().AddSkill(DamageType.Physical, DamageType.Lightning, lightningConversion));
        if (effect == Lightning) damage = damage.Scale(.98);
        double radius = effect switch { Immediate => 20, Delayed => 30, _ => 23 * 1.13 };
        return attack with
        {
            Effect = effect, Damage = damage.Round(), AreaRadius = radius, Projectile = null, AreaHitsAllPlayers = true,
        };
    }

    internal static async Task Land(Player player, uint id, SpawnedMonster boss, int action, (int X, int Y) target,
        double start, double seconds, ushort sequence)
    {
        double At(double key) => start + seconds * key / NativeSeconds;
        if (!await WaitMonsterActionTime(player, id, boss, action, At(1.03220))) return;
        if (!await SendMonsterAction(player, id, boss, action, () =>
        {
            if (player.Barrier.Contains(target) || !player.Layout.WalkableFor(target.X, target.Y, 0)) return null;
            boss.Walk.Teleport(target.X, target.Y, AreaTime(player));
            return InstanceProtocol.Teleport(id, target.X, target.Y);
        })) return;

        await Impact(Immediate);
        if (!await WaitMonsterActionTime(player, id, boss, action, At(1.10168))) return;
        await Impact(Delayed);
        if (await WaitMonsterActionTime(player, id, boss, action, At(1.55)))
            await Impact(Lightning);

        async Task Impact(int effect)
        {
            if (boss.Kit.FirstOrDefault(skill => skill.Effect == effect) is not { } entry) return;
            var hit = entry.Attack;
            if (!await SendMonsterAction(player, id, boss, action, () => InstanceProtocol.InstantAction(id, hit.SkillId,
                target.X, target.Y, target, targetObjectId: 0, sequence: sequence, triggered: true))) return;
            var instance = player.Instance;
            double radius = hit.AreaRadius * boss.Effects.AreaScaleFactor;
            await Task.WhenAll(instance.Presence.PlayersExcept(player.Id).Prepend(player)
                .Where(peer => !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Instance, instance))
                .Select(peer => ArenaHazards.Hit(peer, id, boss, hit, point => ArenaHazards.Distance(target, point) <= radius,
                    () => MonsterActionCurrent(player, id, boss, action))));
        }
    }
}
