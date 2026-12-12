using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

namespace GameServer.Modules.Incursion;

/// <summary>IncursionRoomBossFightEvents rows 3–8. The combat clock belongs to the instance runner.</summary>
sealed class OmnitectTurrets
{
    const string Fire = "Metadata/Monsters/LeagueIncursion/VaalSaucerRoomTurret";
    const string Lightning = "Metadata/Monsters/LeagueIncursion/VaalSaucerTurret5";
    const string Initiator = "Metadata/Monsters/LeagueIncursion/WallTurrets/WallTurretInitiator";
    sealed class Gun(uint id, SpawnedMonster actor, MonsterAttack[] attacks, double first)
    {
        public readonly uint Id = id;
        public readonly SpawnedMonster Actor = actor;
        public readonly MonsterAttack[] Attacks = attacks;
        public double Next = first, Began, Pulse;
        public int Shot;
        public (int X, int Y) Aim;
    }
    readonly List<Gun> guns = [];
    bool started, busy;

    public Task Tick(Player player, uint bossId, SpawnedMonster boss)
    {
        if (busy || (!started && !boss.Aggro && boss.Life == boss.MaxLife)
            || (started && guns.Count == 0)) return Task.CompletedTask;
        return Update(player, bossId, boss);
    }

    public Task Stop(Player player) => busy || guns.Count == 0 ? Task.CompletedTask : Clear(player);

    async Task Clear(Player player)
    {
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
        int fire = Tier('B'), lightning = Tier('C');
        foreach (var spot in level.RoomObjects)
        {
            bool isFire = spot.Type == Fire || (fire == 3 && spot.Type == Fire + "Upgrade");
            bool isWall = spot.Type == Initiator || (lightning == 3 && spot.Type == Initiator + "2");
            if (!(isFire && fire > 0 || isWall && lightning > 0)) continue;
            // WallTurretInitiator is an object, not a monster. Use the lightning room's TurretMonster
            // (6719) at that origin with its native LightningMechanism skill.
            string type = isFire ? spot.Type : Lightning;
            if (Monsters.Find(type) is not { Supported: true } variety) continue;
            var attacks = new List<MonsterAttack>();
            var skills = new List<GrantedSkill>();
            var catalog = SkillsFor(player);
            foreach (int effect in variety.GrantedEffects ?? [])
            {
                if (isFire ? effect is not (8738 or 8739) : effect != 9558) continue;
                ushort slot = (ushort)(0x4000 + skills.Count);
                var attack = BossKits.AttackFor(player, variety, boss.Level, effect, slot);
                int rank = catalog.MaxLevelAt(effect, boss.Level);
                if (catalog.FindByRow(slot, effect, rank, MonsterActionSkillStats(player, effect, rank, attack)) is not { } skill) continue;
                skills.Add(skill);
                // [ESTIMATE] Scale the pulse by the monster's base damage where the skill only triggers a secondary effect.
                var (min, max) = Monsters.BaseDamage(variety, boss.Level) ?? default;
                var element = isFire ? DamageType.Fire : DamageType.Lightning;
                var damage = attack.Damage[element];
                if (damage.Max <= 0) damage = new(min, max);
                double factor = (isFire ? .25 : 1) * ((isFire ? fire : lightning) >= 2 ? 1.1 : 1);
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
            if (isFire) await SetMonsterStateAsync(player, id, actor, "fight", 1);
            guns.Add(new(id, actor, [.. attacks], AreaTime(player) + 1 + guns.Count * .75));
        }
        Console.WriteLine($"[gateway] Omnitect turrets: fire tier {fire}, lightning tier {lightning}, {guns.Count} armed");
    }

    // [ESTIMATE] Six-second alternating sweeps. Lightning locks a cell, then discharges after its cast.
    static async Task FireAt(Player player, SpawnedMonster boss, Gun gun, double now)
    {
        var actor = gun.Actor;
        var from = actor.Walk.Position(now);
        bool flame = actor.Variety?.Id != Lightning;
        if (now >= gun.Next)
        {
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
            var attack = gun.Attacks[gun.Shot++ % gun.Attacks.Length];
            if (!await SendMonsterAction(player, gun.Id, actor, ++actor.ActionGeneration,
                () => [.. InstanceProtocol.ActionStarted(gun.Id, from.X, from.Y, target.X, target.Y,
                    attack.SkillId, player.NextActionSequence(), 0x0408), .. InstanceProtocol.ActionEnded(gun.Id)], null)) return;
            gun.Began = now;
            gun.Next = now + (flame ? 9 : 5);
            gun.Pulse = now + (flame ? .25 : 1);
            return;
        }
        if (gun.Began == 0) { gun.Pulse = gun.Next; return; }
        var skill = gun.Attacks[(gun.Shot - 1) % gun.Attacks.Length];
        double elapsed = now - gun.Began;
        gun.Pulse = flame && elapsed < 6 ? now + .25 : gun.Next;
        double angle = Math.Atan2(gun.Aim.Y - from.Y, gun.Aim.X - from.X)
            + (skill.Effect == 8738 ? 1 : -1) * (elapsed / 6 - .5) * Math.PI / 2;
        foreach (var member in player.Instance.PlayersExcept(player.Id).Prepend(player))
        {
            MonsterHitOutcome? outcome = null;
            await SendWorldRecord(member, gun.Id, [], null, atGate: () =>
            {
                if (member.Instance != player.Instance || member.Closed || member.LeavingArea || member.PlayerLife == 0
                    || member.Paused || InGracePeriod(member) || actor.Dead || boss.Dead) return null;
                var pos = member.Walk.Position(now);
                int x = pos.X - from.X, y = pos.Y - from.Y;
                if (flame ? Math.Abs(x * Math.Sin(angle) - y * Math.Cos(angle)) > 5
                    || x * Math.Cos(angle) + y * Math.Sin(angle) is < 0 or > 85
                    : double.Hypot(pos.X - gun.Aim.X, pos.Y - gun.Aim.Y) > 13) return null;
                outcome = CommitMonsterHitLocked(member, gun.Id, actor, skill, now, pos, from, false, member.NextActionSequence());
                return outcome?.HitPacket;
            });
            if (outcome is not null) await PresentMonsterHit(member, gun.Id, outcome);
        }
    }
}
