using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    const string BossPause = "Ultimatum/Trialmaster";
    const string BossArt = "Metadata/Effects/Spells/monsters_effects/League_Ultimatum/Trialmaster/";
    public sealed record BossCast(int Effect, double At, int X, int Y, int AimX, int AimY, double Radius,
        int Generation = 0, double Width = 0);
    public sealed record BossZone(uint Id, string Kind, int X, int Y, double Until, uint Target = 0, uint Beam = 0, double Next = 0);
    public sealed record TrialmasterState(uint Id, int Turn = 0, int Phase = 0, double Next = 0,
        double FreezeSeconds = 0, int FreezeStep = 0, BossCast[]? Casts = null, BossZone[]? Zones = null);
    readonly object bossTetherOwner = new();
    readonly Dictionary<(string Id, byte Level), IReadOnlyDictionary<uint, int>> bossStats = [];

    static int BossEffect(string name) => ClientTables.Table("GrantedEffects").First(r => r.Text("Id") == name).Index;
    IReadOnlyDictionary<uint, int> BossStats(Player p, string name, byte level)
    {
        if (!bossStats.TryGetValue((name, level), out var stats))
            bossStats[(name, level)] = stats = GolemData.Skill(SkillsFor(p), BossEffect(name), level).Stats;
        return stats;
    }

    static IReadOnlyList<MonsterKitSkill> TrialmasterKit(Player p, MonsterCatalog.Variety variety, byte level) =>
        (variety.GrantedEffects ?? []).Select((effect, i) => new MonsterKitSkill(effect,
            BossKits.AttackFor(p, variety, level, effect, (ushort)(0x4000 + i)) with
            { Effect = effect, NoContact = true }, 0)).ToArray();

    Task RestoreTrialmaster(Player p, Live live)
    {
        if (live.Boss is not { } state || !p.Area.Monsters.TryGetValue(state.Id, out var body) || body.Dead)
            return Task.CompletedTask;
        if (body.LifePhases is null)
        {
            body.LifePhases = new([75, 50, 25]);
            for (int i = 0; i < state.Phase; i++) { body.LifePhases.Begin(0, body.MaxLife); body.LifePhases.Finish(); }
        }
        if (state.FreezeSeconds > 0) body.LifePhases.Begin(body.Life, body.MaxLife);
        body.DamageImmune = state.FreezeSeconds > 0;
        return state.FreezeSeconds > 0 ? SetModulePause(p, BossPause, true) : Task.CompletedTask;
    }

    async Task TickTrialmaster(Player p, Live live, double now)
    {
        if (live.Boss is not { } state || !p.Area.Monsters.TryGetValue(state.Id, out var boss) || boss.Dead || boss.Life == 0) return;
        await RestoreTrialmaster(p, live);
        await TickBossZones(p, live, boss, now);
        await TickBossCasts(p, live, boss, now);
        state = live.Boss!;
        if (state.FreezeSeconds > 0) return;
        var target = Challengers(p, live).Where(peer => peer.PlayerLife > 0 && !InGracePeriod(peer))
            .MinBy(peer => Distance(boss.Walk.Position(now), peer.Walk.Position(now)));
        if (target is null) return;
        if (boss.LifePhases?.Begin(boss.Life, boss.MaxLife) == true)
        {
            if (state.Phase == 1)
            {
                await CastBoss(target, live, boss, "TrialmasterChaosShrine", now);
                var stats = BossStats(p, "TrialmasterChaosShrine", live.Level);
                int count = Math.Clamp(stats.GetValueOrDefault(Stat.OrionCircleMazeNumberOfCircles), 1, 10);
                for (int i = 0; i < count; i++)
                {
                    double angle = i * Math.Tau / count;
                    var at = p.Layout.Near((live.X + (int)(24 * Math.Cos(angle)), live.Y + (int)(24 * Math.Sin(angle))));
                    await AddBossZone(p, live, i % 2 == 0 ? "ChaosShrine" : "VaalShrine", at,
                        now + stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d);
                }
                boss.LifePhases.Finish(); live.Boss = live.Boss! with { Phase = state.Phase + 1 };
            }
            else
            {
                boss.ActionGeneration++; boss.Walk.StopAt(now); boss.DamageImmune = true;
                live.Boss = state with { FreezeSeconds = 6, FreezeStep = 0 };
                live.BossTick = System.Diagnostics.Stopwatch.GetTimestamp();
                Keep(p, live); await SetModulePause(p, BossPause, true);
            }
            return;
        }
        if (now < state.Next || now < boss.BusyUntil || now < boss.FlinchUntil || MonsterActionFactor(boss, now) <= 0) return;
        // Rotation, spatial cadence and contact models are server calibration; skill numbers are native table data.
        string[] rotation = ["TrialmasterBossMeleeKnockback", "GATrialMasterBossCleave", "TrialMasterBossAbyssSlam",
            "GATrialMasterBossSlamShockwave", "TrialMasterBossThrowWeapon", "EASTrialMasterBossElementalMortar",
            "TrialMasterBossOmegaProjectile", "TrialmasterTetherSpike", "MMSTrialMasterBossSpikeMortar", "TrialMasterCycloneBegin"];
        string name = rotation[state.Turn % rotation.Length];
        var here = boss.Walk.Position(now); var aim = target.Walk.Position(now);
        bool melee = state.Turn % rotation.Length < 4;
        if (melee && Distance(here, aim) > 40)
        {
            if (now < boss.Walk.ArrivesAt) return;
            boss.Walk.Order(aim.X, aim.Y, now);
            await SendWorldRecord(p, state.Id, InstanceProtocol.ActionStarted(state.Id, here.X, here.Y, aim.X, aim.Y,
                0x2909, boss.NextSequence(), p.MonsterOrderFlags), "Ultimatum Trialmaster pursuit");
            return;
        }
        await CastBoss(target, live, boss, name, now);
        live.Boss = live.Boss! with { Turn = state.Turn + 1 };
    }

    async Task CastBoss(Player target, Live live, SpawnedMonster boss, string name, double now)
    {
        var state = live.Boss!;
        var kit = boss.Kit.Single(k => k.Effect == BossEffect(name));
        var here = boss.Walk.Position(now); var aim = target.Walk.Position(now);
        int generation = ++boss.ActionGeneration;
        boss.Walk.StopAt(now); boss.BusyUntil = now + kit.Attack.Seconds;
        bool caster = name is "EASTrialMasterBossElementalMortar" or "TrialMasterBossOmegaProjectile" or "TrialmasterTetherSpike" or "MMSTrialMasterBossSpikeMortar";
        await SetMonsterStateAsync(target, state.Id, boss, "npctransform", 1);
        await SetMonsterStateAsync(target, state.Id, boss, "castermode", caster ? 1 : 0);
        if (name != "TrialMasterBossOmegaProjectile") _ = MonsterSwing(target, state.Id, boss, generation, use: kit.Attack);
        double contact = now + kit.Attack.Seconds * (kit.Attack.Release?.Fraction ?? .5);
        var casts = (state.Casts ?? []).ToList();
        void Queue(string effect, double radius, double delay = 0, int x = 0, int y = 0, double width = 0) =>
            casts.Add(new(BossEffect(effect), contact + delay, here.X, here.Y, x == 0 ? aim.X : x, y == 0 ? aim.Y : y, radius, generation, width));
        switch (name)
        {
            case "EASTrialMasterBossElementalMortar":
                foreach (string element in new[] { "Fire", "Cold", "Lightning" }) Queue($"MMSTrialMasterBoss{element}Mortar", 10, .5);
                break;
            case "TrialMasterBossAbyssSlam":
                var slam = BossStats(target, name, live.Level);
                int spikes = Math.Clamp(slam.GetValueOrDefault(Stat.UpheavalNumberOfSpikes), 1, 20);
                double angle = Math.Atan2(aim.Y - here.Y, aim.X - here.X);
                for (int i = 1; i <= spikes; i++) Queue("GATrialMasterBossSlamSpikeNova", 10, i * .12,
                    here.X + (int)(i * 5 * Math.Cos(angle)), here.Y + (int)(i * 5 * Math.Sin(angle)));
                break;
            case "GATrialMasterBossSlamShockwave": Queue(name, 55, x: here.X, y: here.Y); break;
            case "GATrialMasterBossCleave": Queue(name, 37, width: 270); break;
            case "TrialmasterBossMeleeKnockback": Queue(name, 25, width: 120); break;
            case "TrialmasterTetherSpike":
                var tether = BossStats(target, name, live.Level);
                await AddBossZone(target, live, "TetherSpike", aim, contact + tether.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d, target.Id);
                break;
            case "TrialMasterBossThrowWeapon":
                Queue("GATrialMasterBossGroundSpearImpact", 10, .4);
                await AddBossZone(target, live, "GroundSpear", aim, now + 8);
                break;
            case "TrialMasterBossOmegaProjectile":
                // The native orb has no base hit; its explosion supplies the physical payload.
                var explosion = BossAttack(target, boss, "GSTrialMasterBossOmegaProjectileExplode", kit.Attack.SkillId);
                var orb = kit.Attack with { NoContact = false, Damage = explosion.Damage, AreaRadius = 10,
                    Ailments = explosion.Ailments };
                _ = MonsterSwing(target, state.Id, boss, generation, use: orb);
                break;
            case "MMSTrialMasterBossSpikeMortar":
                for (int i = 0; i < 6; i++) Queue(name, 10, .5,
                    aim.X + (int)(20 * Math.Cos(i * Math.Tau / 6)), aim.Y + (int)(20 * Math.Sin(i * Math.Tau / 6)));
                break;
            case "TrialMasterCycloneBegin":
                for (int i = 0; i < 8; i++) Queue("TrialmasterCyclone", 24, kit.Attack.Seconds + i * .4);
                break;
        }
        live.Boss = live.Boss! with { Next = Math.Max(now + kit.Attack.Seconds + (name == "TrialMasterCycloneBegin" ? 4 : .3),
            casts.Where(c => c.Generation == generation).Select(c => c.At + .1).DefaultIfEmpty(0).Max()), Casts = [.. casts] };
    }

    MonsterAttack BossAttack(Player p, SpawnedMonster boss, string name, ushort skill)
    {
        int effect = BossEffect(name);
        var stats = BossStats(p, name, boss.Level);
        return BossKits.AttackFor(p, boss.Variety!, boss.Level, effect, skill) with
        { Effect = effect, NoContact = false, Ailments = IncomingAilmentSettings(stats.GetValueOrDefault) };
    }

    async Task TickBossCasts(Player p, Live live, SpawnedMonster boss, double now)
    {
        var state = live.Boss!;
        foreach (var cast in (state.Casts ?? []).Where(c => c.At <= now))
        {
            if (cast.Generation != 0 && boss.ActionGeneration != cast.Generation) continue;
            string name = SkillsFor(p).EffectId(cast.Effect)!;
            var attack = BossAttack(p, boss, name, boss.Kit.Single(k => k.Effect == cast.Effect).Attack.SkillId);
            if (name == "TrialMasterBossOmegaProjectile" && attack.Projectile is { } orb)
            {
                var explosion = BossAttack(p, boss, "GSTrialMasterBossOmegaProjectileExplode", attack.SkillId);
                LaunchMonsterProjectile(p, state.Id, boss, attack with { Damage = explosion.Damage, AreaRadius = 10 },
                    orb, boss.ActionGeneration, (cast.AimX, cast.AimY), sequence: boss.Sequence, releasedFrom: (cast.X, cast.Y));
                continue;
            }
            if (name.StartsWith("MMS", StringComparison.Ordinal) && attack.Projectile is { } projectile)
            {
                LaunchMonsterProjectile(p, state.Id, boss, attack, projectile, boss.ActionGeneration,
                    (cast.AimX, cast.AimY), sequence: boss.Sequence, releasedFrom: (cast.X, cast.Y));
                continue;
            }
            bool At((int X, int Y) at)
            {
                var origin = cast.Width > 0 ? (cast.X, cast.Y) : (cast.AimX, cast.AimY);
                double dx = at.X - origin.Item1, dy = at.Y - origin.Item2;
                double length = Math.Sqrt(dx * dx + dy * dy);
                if (length > cast.Radius) return false;
                if (cast.Width <= 0 || length == 0) return true;
                double direction = Math.Atan2(cast.AimY - cast.Y, cast.AimX - cast.X);
                return Math.Abs(Math.IEEERemainder(Math.Atan2(dy, dx) - direction, Math.Tau)) <= cast.Width * Math.PI / 360;
            }
            foreach (var peer in Challengers(p, live))
                await ArenaHazards.Hit(peer, state.Id, boss, attack, At,
                    () => !stopped && live.Run.Current == UltimatumRun.Stage.Fighting && !boss.Dead);
        }
        live.Boss = live.Boss! with { Casts = [.. (state.Casts ?? []).Where(c => c.At > now)] };
    }

    async Task AddBossZone(Player p, Live live, string kind, (int X, int Y) at, double until, uint target = 0)
    {
        string path = kind == "GroundSpear" ? "Metadata/Monsters/LeagueUltimatum/TrialMaster/TrialMasterGroundSpear" : BossArt + kind;
        var type = ClientTables.Table("object_types").First(r => r.Text("type") == path);
        var components = ObjectTypes.Components(type);
        uint id = p.TakeObjectId();
        await SendWorldCreate(p, id, InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(path),
            new QuestObject(at.X, at.Y, components) { Awake = true }.Blob()), "Ultimatum Trialmaster " + kind);
        uint beam = 0;
        if (kind == "TetherSpike" && Clients(p).FirstOrDefault(peer => peer.Id == target) is { } tethered)
        {
            beam = p.TakeObjectId();
            var end = tethered.Walk.Position(AreaTime(p));
            ushort row = checked((ushort)ClientTables.Table("MiscBeams").First(r => r.Text("Id") == "TrialmasterTether").Index);
            await SendWorldCreate(p, beam, InstanceEntities.CreateObject(beam, InstanceEntities.ObjectTypeHash(BossArt + "TetherBeam"),
                new BeamEffectObject(at.X, at.Y, id, end.X * BeamEffectObject.WorldPerCell,
                    end.Y * BeamEffectObject.WorldPerCell, target, row) { TransitionState = 1 }.Blob()), "Ultimatum Trialmaster tether");
        }
        live.Boss = live.Boss! with { Zones = [.. live.Boss!.Zones ?? [], new BossZone(id, kind, at.X, at.Y, until, target, beam)] };
    }

    async Task TickBossZones(Player p, Live live, SpawnedMonster boss, double now)
    {
        foreach (var zone in (live.Boss!.Zones ?? []).ToArray())
        {
            var target = Challengers(p, live).FirstOrDefault(peer => peer.Id == zone.Target);
            bool snapped = zone.Kind == "TetherSpike" && target is not null
                && Distance((zone.X, zone.Y), target.Walk.Position(now)) > BossStats(p, "TrialmasterTetherSpike", live.Level).GetValueOrDefault(Stat.WallMaximumLength);
            if (zone.Kind == "TetherSpike" && target is not null)
            {
                if (snapped)
                {
                    var attack = BossAttack(p, boss, "TrialmasterTetherSpike", boss.Kit.Single(k => k.Effect == BossEffect("TrialmasterTetherSpike")).Attack.SkillId);
                    await ArenaHazards.Hit(target, live.Boss.Id, boss, attack, _ => true, () => !stopped && !boss.Dead);
                }
                else if (now < zone.Until)
                {
                    var native = BossStats(p, "TrialmasterTetherSpike", live.Level);
                    double distance = Distance((zone.X, zone.Y), target.Walk.Position(now));
                    await HoldPlayerDebuff(target, bossTetherOwner, BuffRows.Find("trialmaster_tether_debuff_display"), zone.Id,
                        distance > 25 ? new Dictionary<uint, int> { [Stat.GraspingVinesMovementSpeedPlusPctFinal] = native.GetValueOrDefault(Stat.GraspingVinesMovementSpeedPlusPctFinal) } : new Dictionary<uint, int>());
                }
            }
            if (zone.Kind == "GroundSpear" && now < zone.Until)
            {
                // Pulse admission is retained by advancing the zone's original next deadline.
                if (now >= zone.Next)
                {
                    var attack = BossAttack(p, boss, "GSTrialMasterBossGroundSpearNova", boss.Kit.Single(k => k.Effect == BossEffect("GSTrialMasterBossGroundSpearNova")).Attack.SkillId);
                    foreach (var peer in Challengers(p, live)) await ArenaHazards.Hit(peer, live.Boss.Id, boss, attack,
                        at => Distance(at, (zone.X, zone.Y)) <= 24, () => !stopped && !boss.Dead);
                    live.Boss = live.Boss with { Zones = [.. live.Boss.Zones!.Select(z => z.Id == zone.Id ? z with { Next = now + .5 } : z)] };
                }
            }
            if (now < zone.Until && !snapped) continue;
            if (zone.Kind is "ChaosShrine" or "VaalShrine")
            {
                var attack = BossAttack(p, boss, "TrialmasterChaosShrine", boss.Kit.Single(k => k.Effect == BossEffect("TrialmasterChaosShrine")).Attack.SkillId);
                foreach (var peer in Challengers(p, live)) await ArenaHazards.Hit(peer, live.Boss.Id, boss, attack,
                    at => Distance(at, (zone.X, zone.Y)) <= 19, () => !stopped && !boss.Dead);
            }
            if (target is not null) await ReleasePlayerDebuff(target, bossTetherOwner);
            live.Boss = live.Boss with { Zones = [.. live.Boss.Zones!.Where(z => z.Id != zone.Id)] };
            await SendWorldRemoval(p, zone.Id, "Ultimatum Trialmaster effect ended");
            if (zone.Beam != 0) await SendWorldRemoval(p, zone.Beam, "Ultimatum Trialmaster tether ended");
        }
    }

    async Task<bool> TakeBossCurrency(Player p, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (Of(p) is not { } live || live.Boss?.Zones?.FirstOrDefault(z => z.Id == use.TargetId) is not { Kind: "ChaosShrine" or "VaalShrine" } zone) return false;
        if (!Active(p, live) || p.PlayerLife == 0 || p.Paused || Distance(p.Walk.Position(AreaTime(p)), (zone.X, zone.Y)) > 8) return true;
        await live.Gate.WaitAsync();
        try
        {
            if (live.Run.Current != UltimatumRun.Stage.Fighting || live.Boss?.Zones?.Any(z => z.Id == zone.Id) != true) return true;
            live.Boss = live.Boss with { Zones = [.. live.Boss.Zones!.Where(z => z.Id != zone.Id)] }; Keep(p, live);
            var type = ItemsFor(p).Find(zone.Kind == "ChaosShrine" ? "Metadata/Items/Currency/CurrencyRerollRare" : "Metadata/Items/Currency/CurrencyCorrupt")!;
            var ground = new WorldItemObject(zone.X, zone.Y, ItemCatalog.Create(type));
            uint id = p.Instance.Ground.Add(ground, p, shared: false);
            await SendWorldRemoval(p, zone.Id, "Ultimatum hostile currency collected");
            await SendGroundItem(p, id, ground, "Ultimatum Trialmaster currency", justDropped: true);
        }
        finally { live.Gate.Release(); }
        return true;
    }

    async Task TickFrozenBoss(Player p, Live live)
    {
        if (live.Boss is not { FreezeSeconds: > 0 } state || !p.Area.Monsters.TryGetValue(state.Id, out var boss)) return;
        long tick = System.Diagnostics.Stopwatch.GetTimestamp();
        double remaining = Math.Max(0, state.FreezeSeconds - System.Diagnostics.Stopwatch.GetElapsedTime(live.BossTick, tick).TotalSeconds);
        live.BossTick = tick;
        var target = Challengers(p, live).FirstOrDefault(peer => peer.PlayerLife > 0);
        if (target is null) { await ClearTrialmaster(p, live); return; }
        int step = Math.Min(3, 1 + (int)((6 - remaining) / 2));
        var casts = (state.Casts ?? []).ToList();
        for (int i = state.FreezeStep; i < step; i++)
        {
            bool spell = state.Turn % 10 >= 4;
            string effect = spell ? "TrialmasterTimestopProjectile" : "TrialmasterTimestopSlam";
            var entry = boss.Kit.Single(k => k.Effect == BossEffect(effect));
            double angle = i * Math.Tau / 3;
            var here = p.Layout.Near((live.X + (int)(35 * Math.Cos(angle)), live.Y + (int)(35 * Math.Sin(angle))));
            var aim = target.Walk.Position(AreaTime(p));
            boss.Walk.Teleport(here.X, here.Y, AreaTime(p));
            foreach (var peer in Clients(p))
            {
                await SendPausedWorldPacket(peer, InstanceProtocol.Teleport(state.Id, here.X, here.Y), "Trialmaster frozen teleport");
                await SendPausedWorldPacket(peer, InstanceProtocol.ActionStarted(state.Id, here.X, here.Y, aim.X, aim.Y,
                    entry.Attack.SkillId, boss.NextSequence(), p.MonsterOrderFlags), "Trialmaster frozen attack");
            }
            casts.Add(new(BossEffect(spell ? "TrialMasterBossOmegaProjectile" : "GATrialMasterBossSlamShockwave"),
                AreaTime(p) + 1 + i * .6, here.X, here.Y, aim.X, aim.Y, spell ? 10 : 55, Width: spell ? 0 : 60));
        }
        live.Boss = state with { FreezeSeconds = remaining, FreezeStep = step, Casts = [.. casts] }; Keep(p, live);
        if (remaining > 0) return;
        boss.DamageImmune = false; boss.LifePhases?.Finish();
        live.Boss = live.Boss with { Phase = state.Phase + 1, Next = AreaTime(p) + 3 };
        Keep(p, live); await SetModulePause(p, BossPause, false);
    }

    async Task ClearTrialmaster(Player p, Live live)
    {
        if (live.Boss is { } state)
        {
            foreach (var zone in state.Zones ?? [])
            {
                await SendWorldRemoval(p, zone.Id, "Ultimatum Trialmaster ended");
                if (zone.Beam != 0) await SendWorldRemoval(p, zone.Beam, "Ultimatum Trialmaster tether ended");
            }
            if (p.Area.Monsters.TryGetValue(state.Id, out var body)) body.DamageImmune = false;
        }
        foreach (var peer in Clients(p)) await ReleasePlayerDebuff(peer, bossTetherOwner);
        live.Boss = null;
        await SetModulePause(p, BossPause, false);
    }
}
