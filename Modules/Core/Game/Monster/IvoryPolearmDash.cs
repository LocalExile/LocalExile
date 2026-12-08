using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

internal static class IvoryPolearmDash
{
    internal const int Cast = 11673;
    const int Zap = 11674, Stab = 11677, LeftTrigger = 11680, RightTrigger = 11681;
    const double Leave = .5, Land = .733, StabContact = .80028;
    static readonly double[] TriggerContacts = [.42, .52, .62, .72];
    static readonly double[] ZapContacts = [.5, .55, .6, .65, .7];

    sealed record Ray((int X, int Y) From, (int X, int Y) To, int Art, double At);

    internal static bool Handles(MonsterCatalog.Variety? variety, int effect) =>
        variety?.Row == 8959 && effect is Cast or Zap or Stab or LeftTrigger or RightTrigger;

    internal static (int X, int Y) Landing(Player player, SpawnedMonster boss, (int X, int Y) from, (int X, int Y) aim)
    {
        var own = GolemData.Skill(SkillsFor(player), Cast, boss.Level).Stats;
        double distance = Math.Max(0, Dist(from, aim) + own.GetValueOrDefault(Stat.Of("walk_emerge_extra_distance")));
        return IvoryFlameWall.Landing(player, boss, from, ArenaHazards.Toward(from, aim, distance));
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster boss, MonsterAttack attack, int action,
        (int X, int Y) from, (int X, int Y) end, double start, double seconds, ushort sequence)
    {
        if (boss.Variety is not { } variety || end == from) return;
        var area = player.Area;
        var catalog = SkillsFor(player);
        double scale = seconds / 1.5;
        double At(double offset) => start + offset * scale;
        bool Current() => ReferenceEquals(player.Area, area) && MonsterActionCurrent(player, id, boss, action);
        var triggers = ClientTables.TableOrEmpty("GeometryTrigger").Where(row => row.Int("Id") is 216 or 217).ToArray();
        if (triggers.Length != 2) return;
        var rays = new List<Ray>();
        double facing = Math.Atan2(end.Y - from.Y, end.X - from.X);

        (int X, int Y) Along(double contact)
        {
            double progress = Math.Clamp((contact - Leave) / (Land - Leave), 0, 1);
            return ((int)Math.Round(from.X + (end.X - from.X) * progress),
                (int)Math.Round(from.Y + (end.Y - from.Y) * progress));
        }

        foreach (double contact in TriggerContacts)
        {
            var origin = Along(contact);
            foreach (var side in triggers)
            {
                double angle = facing + side.Int("__col12") * Math.PI / 180;
                int length = side.Int("__col7");
                int gap = side.Int("__col8");
                int count = Math.Clamp(side.Int("__col5"), 1, 8);
                double interval = side.Int("__col4") / 1000d;
                (int X, int Y) Offset(int distance) => (origin.X + (int)Math.Round(Math.Cos(angle) * distance),
                    origin.Y + (int)Math.Round(Math.Sin(angle) * distance));
                for (int step = 0; step < count; ++step)
                {
                    int near = gap * (step + 1);
                    rays.Add(new(Offset(near), Offset(near + length), 350 + step % 3, At(contact) + interval * step));
                }
            }
        }

        var lightning = BossKits.AttackFor(player, variety, boss.Level, triggers[0].Int("GrantedEffect"), attack.SkillId)
            with { Spell = true, Ranged = true };
        MonsterAttack PhysicalAndLightning(int effect)
        {
            var payload = BossKits.AttackFor(player, variety, boss.Level, effect, attack.SkillId);
            int conversion = GolemData.Skill(catalog, effect, boss.Level).Stats
                .GetValueOrDefault(Stat.SkillPhysicalDamagePctToConvertToLightning);
            return payload with { Damage = payload.Damage.Convert(new DamageConversion().AddSkill(DamageType.Physical,
                DamageType.Lightning, conversion)), AreaHitsAllPlayers = true };
        }
        var stab = PhysicalAndLightning(Stab);
        var zap = PhysicalAndLightning(Zap);
        double delay = GolemData.Skill(catalog, triggers[0].Int("GrantedEffect"), boss.Level).Stats
            .GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;

        var events = new List<(double At, Func<Task> Run)>
        {
            (At(Leave), () =>
            {
                using var mutation = ProjectileMutation(player);
                if (Current()) boss.Walk.Slide(end.X, end.Y, At(Land) - At(Leave), AreaTime(player));
                return Task.CompletedTask;
            }),
            (At(StabContact), () => MonsterAreaHit(player, id, boss, stab, action, end,
                BossKits.AreaRadius(catalog, Stab, boss.Level) ?? 12, sequence)),
        };
        foreach (double offset in ZapContacts)
            events.Add((At(offset), () => MonsterAreaHit(player, id, boss, zap, action, Along(offset),
                BossKits.AreaRadius(catalog, Zap, boss.Level) ?? 7, sequence)));

        var beams = new List<uint>();
        foreach (var ray in rays)
        {
            events.Add((ray.At, async () =>
            {
                uint beamId = player.TakeObjectId();
                var beam = new BeamEffectObject(ray.From.X, ray.From.Y, 0, ray.To.X * BeamEffectObject.WorldPerCell,
                    ray.To.Y * BeamEffectObject.WorldPerCell, 0, (ushort)ray.Art);
                if (await SendWorldCreate(player, beamId, () => InstanceEntities.CreateObject(beamId,
                    InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), beam.Blob()), "[Ivory Temple] polearm ray",
                    Current, awaitBirth: false)) beams.Add(beamId);
            }));
            events.Add((ray.At + delay, async () =>
            {
                foreach (var peer in player.Frames.Players())
                    if (ReferenceEquals(peer.Area, area))
                        await ArenaHazards.Hit(peer, id, boss, lightning,
                            p => ArakaaliLasers.LineDistance(p, ray.From, ray.To) <= 3, Current);
            }));
        }

        try
        {
            foreach (var entry in events.OrderBy(entry => entry.At))
            {
                if (!await WaitMonsterActionTime(player, id, boss, action, entry.At)) return;
                await entry.Run();
            }
            await WaitMonsterActionTime(player, id, boss, action, At(1.5));
        }
        finally
        {
            var runner = player.Frames.Players().FirstOrDefault(peer => ReferenceEquals(peer.Area, area) && !peer.Closed && !peer.LeavingArea);
            if (runner is not null)
                foreach (uint beam in beams) await SendWorldRemoval(runner, beam, null);
        }
    }
}
