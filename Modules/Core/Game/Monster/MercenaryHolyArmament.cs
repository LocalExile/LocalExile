using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Core;

public static partial class Game
{
    internal const int MercenaryHolyStrike = 11078;
    const int MercenaryHolyArmamentVariety = 3123, MercenaryHolyArmamentAttack = 11080;
    const ushort MercenaryHolyArmamentSkill = 0x4000;

    internal sealed record ArmamentWeapon(Item Item, VisibleItem Look);
    static readonly RuleTable<SpawnedMonster, ArmamentWeapon> ArmamentWeapons = new();

    public static void SetArmamentWeapon(SpawnedMonster owner, Item item, VisibleItem look) =>
        ArmamentWeapons.AddOrUpdate(owner, new(item, look));

    public static bool ArmamentWeaponBound(SpawnedMonster owner) => ArmamentWeapons.TryGetValue(owner, out _);

    internal static ArmamentWeapon? ArmamentWeaponFor(SpawnedMonster owner) =>
        ArmamentWeapons.TryGetValue(owner, out var worn) ? worn : null;

    sealed class MercenaryHolyArmamentFocus
    {
        public uint Target;
    }

    static readonly RuleTable<SpawnedMonster, MercenaryHolyArmamentFocus> MercenaryHolyArmamentTargets = new();

    static void QueueMercenaryHolyArmament(Player player, uint id, SpawnedMonster source, ushort parentSkill,
        uint target, (int X, int Y) hitAt, double now)
    {
        var area = player.Area;
        bool ParentCurrent() => ReferenceEquals(player.Area, area) && source.Hostile
            && MonsterSummonerCurrentLocked(player, id, source);
        if (!ParentCurrent() || MonsterDamageSuppressed(source, now)
            || Monsters.Find(MercenaryHolyArmamentVariety) is not { Supported: true } variety
            || !ArmamentWeapons.TryGetValue(source, out var worn)) return;
        var items = ItemsFor(player);
        if (WeaponIn(SkillsFor(player), items, player.Character.ClassRow, (worn.Item, items.ByHash(worn.Item.TypeHash)),
            mainHand: true, level: source.Level) is not { Melee: true, LocalDamage: { } weaponDamage } weapon) return;

        var stats = GolemData.Skill(SkillsFor(player), MercenaryHolyStrike, source.Level).Stats;
        int Native(uint key) => stats.GetValueOrDefault(key);
        int Get(uint key) => ActorScale.Saturate((long)Native(key) + source.Effects[key]);
        if (Get(Stat.HolyStrikeAnimatesOwnersMainHandWeapon) == 0) return;
        int limit = Math.Max(0, Get(Stat.BaseHolyStrikeMaximumNumberOfAnimatedWeapons));
        if (limit <= 0) return;
        double duration = SkillDurationModifiers.Seconds(Native(Stat.BaseSkillEffectDuration), key => source.Effects[key], Native);
        if (duration <= 0) return;
        var focus = MercenaryHolyArmamentTargets.GetValue(source, _ => new());
        focus.Target = target;
        double expires = now + duration;
        bool Current() => ParentCurrent() && AreaTime(player) < expires;

        SendAfter(player, 0, async () =>
        {
            if (!Current()) return;
            var native = GolemData.Skill(SkillsFor(player), MercenaryHolyArmamentAttack, source.Level);
            double minionMore = Math.Max(0, 1 + Get(Stat.ActiveSkillMinionDamagePlusPctFinal) / 100d);
            var damage = weaponDamage.Scale(native.Multiplier).Scale(minionMore).Convert(new DamageConversion()
                .AddSkill(DamageType.Physical, DamageType.Lightning, Get(Stat.SkillPhysicalDamagePctToConvertToLightning)));
            damage = source.Mods.Effects.Hit(damage, source.Level);
            var attack = new MonsterAttack(MercenaryHolyArmamentSkill, Math.Max(.25, weapon.AttackMs / 1000d),
                Math.Max(variety.AttackRange, weapon.Range) + Math.Max(0, Get(Stat.MinionMeleeRangePlus)), damage)
            { Effect = MercenaryHolyArmamentAttack };
            var skills = BossKits.SkillsOf(player, variety, source.Level, [new(MercenaryHolyArmamentAttack, attack, 0)])
                .Select(skill => skill with { Parent = (id, parentSkill) }).ToArray();
            if (skills.Length == 0) return;
            var at = player.Layout.Near(hitAt);
            var summon = new SkillCatalog.MonsterSummonInfo(variety.Row, 1, 0, true, 0, 0)
            {
                DiesWithParent = true, DiesWhenParentDeleted = true, Limit = limit,
            };
            var living = player.Area.Monsters
                .Where(pair => !pair.Value.Dead && pair.Value.Life > 0 && pair.Value.SummonerId == id
                    && pair.Value.Variety?.Row == variety.Row)
                .Select(pair => pair.Key).Order().ToList();
            int surplus = living.Count + 1 - limit;
            if (surplus > 0)
                await RetireSummonedMonsters(player, living.GetRange(0, Math.Min(surplus, living.Count)),
                    "makes room for a newer animated weapon");
            SpawnedMonster? body = null;
            uint actor = await SpawnMonster(player, variety, source.Level, MonsterRarity.Normal, at.X, at.Y,
                log: false, scripted: true, nonBlocking: true, extraStats: [(Stat.BaseCannotBeDamaged, 1)],
                ownedLooks: [worn.Look], ownedSkills: skills, ownedCurrent: Current,
                ownedBaseData: self => [(MonsterObject.OwnerKey, 0, id), (MonsterObject.SelfKey, 1, self)],
                owned: (_, armament) =>
                {
                    RegisterMonsterSummonLocked(armament, id, source, summon);
                    armament.ExpiresAt = expires;
                    armament.DamageImmune = true;
                    armament.Attack = null;
                    body = armament;
                });
            if (actor != 0 && body is not null)
                _ = AreaFrames.Start(() => RunMercenaryHolyArmament(player, area, actor, body, attack, focus, Current));
        });
    }

    static async Task RunMercenaryHolyArmament(Player player, GameArea area, uint id, SpawnedMonster body,
        MonsterAttack attack, MercenaryHolyArmamentFocus focus, Func<bool> parentCurrent)
    {
        bool Current() => parentCurrent() && MonsterPresent(player, id, body);
        int Trace(int x, int y) => player.Barrier.Contains((x, y)) ? 0
            : player.Layout.Sight?.Invoke(x, y) ?? (player.Layout.WalkableFor(x, y, 0) ? 1 : 0);
        while (Current())
        {
            double now = AreaTime(player);
            var from = body.Walk.Position(now);
            var peers = AreaPlayers(player).ToArray();
            uint target = focus.Target;
            var victim = MercenaryCombatTargets(peers, area, body, now).FirstOrDefault(t => t.Id == target);
            if (victim.Id == 0)
            {
                await AreaDelay(player, .2);
                continue;
            }
            var aim = victim.Position;
            if (Dist(from, aim) > attack.Range || ClientPathfinder.LineBelow(from, aim, Trace, 1))
            {
                if (body.Walk.Destination != aim)
                    await SendWorldRecord(player, id, () => Current() ? GolemMoveAtGate(player, id, body, aim) : null);
                await AreaDelay(player, .2);
                continue;
            }

            ushort sequence = body.NextSequence();
            if (!await SendWorldRecord(player, id, () =>
            {
                if (!Current()) return null;
                double ordered = AreaTime(player);
                var start = body.Walk.Position(ordered);
                body.Walk.Order(start.X, start.Y, ordered);
                return InstanceProtocol.ActionStarted(id, start.X, start.Y, aim.X, aim.Y,
                    attack.SkillId, sequence, player.MonsterOrderFlags, targetObjectId: target);
            })) break;
            var clip = SkillsFor(player).MonsterContact(body.Variety!.Id, "Melee", sequence);
            double release = MonsterLaunchDelay(attack, clip?.ContactFraction ?? .5, attack.Seconds);
            await AreaDelay(player, release);
            if (!Current()) break;
            now = AreaTime(player);
            var at = body.Walk.Position(now);
            peers = AreaPlayers(player).ToArray();
            var currentTarget = MercenaryCombatTargets(peers, area, body, now).FirstOrDefault(t => t.Id == target);
            if (currentTarget.Id != 0 && focus.Target == target)
            {
                var targets = new HashSet<uint> { target };
                var struck = new HashSet<uint>();
                foreach (var peer in peers)
                    await MonsterPeerAreaHit(peer, area, id, body, attack, at, attack.Range, sequence, hitOnce: struck,
                        coverage: position => !ClientPathfinder.LineBelow(at, position, Trace, 1), current: Current, targets: targets);
            }
            await AreaDelay(player, Math.Max(.05, attack.Seconds - release));
        }
    }
}
