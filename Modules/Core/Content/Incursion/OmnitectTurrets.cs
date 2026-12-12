using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Incursion;

/// <summary>IncursionRoomBossFightEvents rows 3–8. The combat clock belongs to the instance runner.</summary>
sealed class OmnitectTurrets
{
    const string Fire = "Metadata/Monsters/LeagueIncursion/VaalSaucerRoomTurret";
    readonly OmnitectWalls walls = new();
    sealed class Gun(uint id, SpawnedMonster actor, MonsterAttack[] attacks, double first)
    {
        public readonly uint Id = id;
        public readonly SpawnedMonster Actor = actor;
        public readonly MonsterAttack[] Attacks = attacks;
        public double Next = first, Began, Pulse, Duration;
        public int Shot;
        public (int X, int Y) Aim;
    }
    readonly List<Gun> guns = [];
    readonly Queue<(int X, int Y)> hatchery = [];
    MonsterCatalog.Variety? hatchling;
    double nextHatch;
    bool started, busy;

    public Task Tick(Player player, uint bossId, SpawnedMonster boss)
    {
        if (busy || (!started && !boss.Aggro && boss.Life == boss.MaxLife)
            || (started && guns.Count == 0 && walls.Count == 0 && hatchery.Count == 0)) return Task.CompletedTask;
        return Update(player, bossId, boss);
    }

    public Task Stop(Player player) => busy || guns.Count == 0 && walls.Count == 0 && hatchery.Count == 0 ? Task.CompletedTask : Clear(player);

    async Task Clear(Player player)
    {
        hatchery.Clear();
        await walls.Clear(player);
        var old = guns.ToArray();
        guns.Clear();
        foreach (var gun in old)
            if (IncursionEncounter.DetachRoomMonster(player, gun.Id))
                await SendWorldRemoval(player, gun.Id, "Omnitect turret shuts down");
    }

    async Task Update(Player player, uint bossId, SpawnedMonster boss)
    {
        busy = true;
        try
        {
            if (!started && !boss.Dead)
            {
                await Start(player, bossId, boss);
                started = true;
            }
            if (boss.Dead || boss.Life == 0)
            {
                await Clear(player);
                return;
            }
            double now = AreaTime(player);
            if (hatchling is not null && now >= nextHatch && hatchery.TryDequeue(out var cell))
            {
                // [ESTIMATE] StartMonsterSpawnersOfType(..., 200, 1): one spawn per slot, 200 ms apart.
                nextHatch = now + .2;
                string key = HatchlingKey(cell);
                if (player.Instance.SetState(key) && await SpawnMonster(player, hatchling, boss.Level, MonsterRarity.Normal, cell.X, cell.Y,
                    alone: false, unrisen: false, owned: (_, m) => { m.SummonerId = bossId; m.NoRewards = true; m.Aggro = true; }) == 0)
                    player.Instance.ClearState(key);
            }
            await walls.Tick(player, bossId, boss, now);
            foreach (var gun in guns)
                if (!gun.Actor.Dead && now >= gun.Pulse)
                    await FireAt(player, boss, gun, now);
        }
        finally { busy = false; }
    }

    async Task Start(Player player, uint bossId, SpawnedMonster boss)
    {
        if (player.Layout.Level is not { } level) return;
        int Tier(char family)
        {
            for (int i = 3; i > 0; i--)
            {
                string suffix = $"/drawback{family}_present_{i}.arm";
                if (level.RoomObjects.Any(o => o.SourceRoom?.Room.Path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) == true))
                    return i;
            }
            return 0;
        }
        int minions = Tier('A'), fire = Tier('B'), lightning = Tier('C');
        if (minions != 0) await StartMinions(player, boss, level, minions);
        if (lightning > 0) await walls.Start(player, boss, lightning);
        foreach (var spot in level.RoomObjects)
        {
            bool isFire = spot.Type == Fire || (fire == 3 && spot.Type == Fire + "Upgrade");
            if (!isFire || fire == 0) continue;
            string type = spot.Type;
            if (Monsters.Find(type) is not { Supported: true } variety) continue;
            var attacks = new List<MonsterAttack>();
            var skills = new List<GrantedSkill>();
            var catalog = SkillsFor(player);
            foreach (int effect in variety.GrantedEffects ?? [])
            {
                if (effect is not (8738 or 8739)) continue;
                ushort slot = (ushort)(0x4000 + skills.Count);
                var attack = BossKits.AttackFor(player, variety, boss.Level, effect, slot);
                int rank = catalog.MaxLevelAt(effect, boss.Level);
                if (catalog.FindByRow(slot, effect, rank, MonsterActionSkillStats(player, effect, rank, attack)) is not { } skill) continue;
                skills.Add(skill);
                // [ESTIMATE] Scale the pulse by the monster's base damage where the skill only triggers a secondary effect.
                var (min, max) = Monsters.BaseDamage(variety, boss.Level) ?? default;
                const DamageType element = DamageType.Fire;
                var damage = attack.Damage[element];
                if (damage.Max <= 0) damage = new(min, max);
                double factor = .25 * (fire >= 2 ? 1.1 : 1);
                attacks.Add(attack with { Damage = DamagePacket.Of(element, damage.Min, damage.Max).Scale(factor),
                    Spell = true, Scripted = true, Effect = effect });
            }
            if (skills.Count == 0) continue;
            var resumed = player.Area.Monsters.FirstOrDefault(m => m.Value.SummonerId == bossId && m.Value.Variety?.Id == type
                && !m.Value.Dead && m.Value.Walk.Position(AreaTime(player)) == (spot.X, spot.Y));
            uint id = resumed.Key;
            if (id == 0)
                id = await SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal, spot.X, spot.Y,
                    alone: false, unrisen: false, rotation: spot.Rotation, nonBlocking: true, ownedSkills: skills,
                    scripted: true, placement: MonsterPlacement.Established, instanceOwned: true,
                    owned: (_, m) => { m.SummonerId = bossId; m.DamageImmune = true; m.NoRewards = true; });
            if (id == 0 || !player.Area.Monsters.TryGetValue(id, out var actor)) continue;
            await SetMonsterStateAsync(player, id, actor, "fight", 1);
            guns.Add(new(id, actor, [.. attacks], AreaTime(player) + 1 + guns.Count * .75));
        }
        Console.WriteLine($"[gateway] Omnitect turrets: {hatchery.Count} hatchlings, fire tier {fire}, lightning tier {lightning}, {guns.Count} fire, {walls.Count} walls armed");
    }

    static string HatchlingKey((int X, int Y) cell) => $"Incursion.spider.{cell.X}.{cell.Y}";

    async Task StartMinions(Player player, SpawnedMonster boss, ServerLevels.Level level, int tier)
    {
        // IncursionRoomBossFightEvents 0–2. The spawners are slots in boss_main.arm, not room objects.
        string spider = tier == 3 ? "Metadata/Monsters/Spiders/IncursionRobotSpiderBoss"
            : "Metadata/Monsters/Spiders/IncursionSpiderBoss";
        if (Monsters.Find(spider) is { Supported: true } variety
            && level.Records.SelectMany(r => r.Rooms).FirstOrDefault(r =>
                r.Room.Path.EndsWith("/boss_main.arm", StringComparison.OrdinalIgnoreCase)) is { } room)
        {
            hatchling = variety;
            foreach (var slot in room.Room.Slots)
            {
                if (slot?.Tag != "spider_spawner") continue;
                var (x, y, _) = AreaObjects.Place(room, slot.Column * 23 + 11, slot.Row * 23 + 11, 0);
                var at = player.Layout.Validated((x, y));
                if (double.Hypot(x - at.X, y - at.Y) <= 20 && !player.Instance.HasState(HatchlingKey(at))) hatchery.Enqueue(at);
            }
        }
        const string guard = "Metadata/Monsters/LightningGolem/LightningGolemStormcallerIncursionBoss";
        if (tier < 2 || Monsters.Find(guard) is not { Supported: true } golem) return;
        foreach (var spot in level.RoomObjects.Where(o => o.Type == guard))
        {
            string key = $"Incursion.resident.{spot.X}.{spot.Y}";
            if (boss.Dead || !player.Instance.ContentState.TryAdd(key, "1")) continue;
            uint id = await SpawnMonster(player, golem, boss.Level, MonsterRarity.Unique, spot.X, spot.Y,
                alone: false, rotation: spot.Rotation, placement: MonsterPlacement.Established);
            if (id == 0) player.Instance.ContentState.TryRemove(key, out _);
        }
    }

    // VaalSaucerTurret9.ao marks spray start/end inside the six-second cast (both directions).
    // The charge and recovery still occupy the actor, but neither can hit.
    const double SprayStart = 1.497, SprayEnd = 4.503;

    // [ESTIMATE] A 90-degree arc, 85 cells long and five to each side, checked every 250 ms.
    static async Task FireAt(Player player, SpawnedMonster boss, Gun gun, double now)
    {
        var actor = gun.Actor;
        var from = actor.Walk.Position(now);
        if (gun.Duration > 0 && now - gun.Began >= gun.Duration)
        {
            gun.Duration = 0;
            gun.Pulse = gun.Next;
            await SendMonsterAction(player, gun.Id, actor, actor.ActionGeneration, () => InstanceProtocol.ActionEnded(gun.Id));
            return;
        }
        if (gun.Duration == 0)
        {
            if (now < gun.Next) { gun.Pulse = gun.Next; return; }
            gun.Pulse = now + .25;
            var victim = player.Instance.PlayersExcept(player.Id).Prepend(player)
                .Where(p => p.Instance == player.Instance && p.PlayerLife > 0 && !p.Closed && !p.LeavingArea && !InGracePeriod(p))
                .MinBy(p =>
                {
                    var at = p.Walk.Position(now);
                    return double.Hypot(at.X - from.X, at.Y - from.Y);
                });
            if (victim is null) return;
            var target = victim.Walk.Position(now);
            if (double.Hypot(target.X - from.X, target.Y - from.Y) > 150) return;
            gun.Aim = target;
            var attack = gun.Attacks[gun.Shot % gun.Attacks.Length];
            if (attack.Effect is not int effect) return;
            var catalog = SkillsFor(player);
            int rank = catalog.MaxLevelAt(effect, boss.Level);
            double duration = catalog.CastTimeMs(effect) / 1000d;
            double cooldown = catalog.CooldownMs(effect, rank) / 1000d;
            if (duration <= 0) return;
            if (catalog.CooldownPausesWhileActive(effect)) cooldown += duration;
            if (!await SendMonsterAction(player, gun.Id, actor, ++actor.ActionGeneration,
                () => InstanceProtocol.ActionStarted(gun.Id, from.X, from.Y, target.X, target.Y,
                    attack.SkillId, player.NextActionSequence(), 0x0408))) return;
            gun.Shot++;
            gun.Duration = duration;
            gun.Began = now;
            gun.Next = now + Math.Max(duration, cooldown);
            gun.Pulse = now + SprayStart;
            return;
        }
        if (now >= gun.Began + SprayEnd)
        {
            gun.Pulse = gun.Began + gun.Duration;
            return;
        }
        var skill = gun.Attacks[(gun.Shot - 1) % gun.Attacks.Length];
        double progress = (now - (gun.Began + SprayStart)) / (SprayEnd - SprayStart);
        gun.Pulse = now + .25;
        double angle = Math.Atan2(gun.Aim.Y - from.Y, gun.Aim.X - from.X)
            + (skill.Effect == 8738 ? 1 : -1) * (progress - .5) * Math.PI / 2;
        foreach (var member in player.Instance.PlayersExcept(player.Id).Prepend(player))
        {
            MonsterHitOutcome? outcome = null;
            await SendWorldRecord(member, gun.Id, [], null, atGate: () =>
            {
                if (member.Instance != player.Instance || member.Closed || member.LeavingArea || member.PlayerLife == 0
                    || member.Paused || InGracePeriod(member) || actor.Dead || boss.Dead) return null;
                var pos = member.Walk.Position(now);
                int x = pos.X - from.X, y = pos.Y - from.Y;
                if (Math.Abs(x * Math.Sin(angle) - y * Math.Cos(angle)) > 5
                    || x * Math.Cos(angle) + y * Math.Sin(angle) is < 0 or > 85) return null;
                outcome = CommitMonsterHitLocked(member, gun.Id, actor, skill, now, pos, from, false, member.NextActionSequence());
                return outcome?.HitPacket;
            });
            if (outcome is not null) await PresentMonsterHit(member, gun.Id, outcome);
        }
    }
}
