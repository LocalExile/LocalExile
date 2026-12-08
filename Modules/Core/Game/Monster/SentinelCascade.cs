using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

internal static class SentinelCascade
{
    static bool IsSentinel(MonsterCatalog.Variety? variety) => variety?.Row is 1587 or 1602;
    static int Child(MonsterCatalog.Variety variety) => variety.Row == 1587 ? 6897 : 6898;

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) =>
        IsSentinel(variety) && effect is >= 8476 and <= 8478;

    internal static bool IsChild(MonsterCatalog.Variety variety, int effect) =>
        IsSentinel(variety) && effect == Child(variety);

    internal static MonsterAttack? Build(Player player, MonsterCatalog.Variety variety, byte level, int effect, ushort id)
    {
        var catalog = SkillsFor(player);
        var parent = GolemData.Skill(catalog, effect, level).Stats;
        int child = Child(variety);
        if (parent.GetValueOrDefault(Stat.TriggerCascadeNumberOfSpikes) <= 0) return null;
        var stats = GolemData.Skill(catalog, child, level).Stats;
        var nova = BossKits.AttackFor(player, variety, level, child, id);
        if (nova.Damage.IsZero)
        {
            var (min, max) = Monsters.BaseDamage(variety, level) ?? (1, 1);
            nova = nova with { Damage = DamagePacket.Of(child == 6897 ? DamageType.Fire : DamageType.Cold, min, max) };
        }
        return nova with
        {
            Effect = effect, Spell = true, Projectile = null, Ranged = true, Range = 55,
            Seconds = catalog.CastTimeMs(effect) / 1000d,
            AreaRadius = BossKits.AreaRadius(catalog, child, level)
                ?? SkillArea.Radius(20, key => stats.GetValueOrDefault(key), spell: true),
            AreaHitsAllPlayers = true,
            Use = new(MonsterSkillShape.TargetDebuff, 0, 0, parent),
        };
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster sentinel, int action, MonsterAttack attack,
        IReadOnlyDictionary<uint, int> parent)
    {
        int child = Child(sentinel.Variety!);
        var stats = GolemData.Skill(SkillsFor(player), child, sentinel.Level).Stats;
        int chance = stats.GetValueOrDefault(Stat.CastOnTriggerCascadeEventPct);
        int count = Math.Clamp(parent.GetValueOrDefault(Stat.TriggerCascadeNumberOfSpikes), 0, 16);
        int a = parent.GetValueOrDefault(Stat.TriggerCascadeA), b = parent.GetValueOrDefault(Stat.TriggerCascadeB);
        double angle = parent.GetValueOrDefault(Stat.TriggerCascadeAngle) * Math.PI / 180d;
        double contact = 0;
        (int X, int Y) origin = default, aim = default;
        if (count == 0 || chance <= 0 || !await SendMonsterAction(player, id, sentinel, action, () =>
        {
            if (MonsterSwingOrderLocked(player, sentinel, attack, action, false, attack.Seconds, AreaTime(player))
                is not { } order) return null;
            (origin, aim) = (order.From, order.Player);
            contact = order.StartedAt + order.Seconds * (StanceContact(player, sentinel, attack, order.Sequence) ?? .6);
            return InstanceProtocol.ActionStarted(id, origin.X, origin.Y, aim.X, aim.Y,
                attack.SkillId, order.Sequence, player.MonsterOrderFlags);
        })) return;
        if (!await WaitMonsterActionTime(player, id, sentinel, action, contact)) return;
        double facing = Math.Atan2(aim.Y - origin.Y, aim.X - origin.X);
        string art = child == 6897 ? "Metadata/Effects/Spells/firebomb/firebombpoof.ao"
            : "Metadata/Effects/Spells/monsters_effects/breach/cold/ice_bomb/ice_bomb_aoe.ao";
        var hit = attack with { Use = null, Effect = child, AreaRadius = attack.AreaRadius * sentinel.Effects.AreaScaleFactor };
        var placed = new HashSet<(int X, int Y)>();
        for (int index = 0; index < count; index++)
        {
            if (!MonsterActionCurrent(player, id, sentinel, action)) return;
            double phase = index * angle, distance = a + b * phase;
            var at = player.Layout.Near((aim.X + (int)Math.Round(Math.Cos(facing + phase) * distance),
                aim.Y + (int)Math.Round(Math.Sin(facing + phase) * distance)));
            if (placed.Add(at) && RandomRolls.Chance(chance, 100, AreaRng(player)))
                await PlaceMonsterMarker(player, id, sentinel, hit, new(0, null, art, .8, false), at);
        }
    }
}
