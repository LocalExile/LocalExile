using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

internal static class JanaarAttacks
{
    const int DashCast = 11291, FirstGeometry = 11234, SecondGeometry = 11236, DashBolt = 11231;
    const ushort DashBeamArt = 275;
    const double DashMove = 2.50243, FirstContact = 2.52891, SecondContact = 3.02783;

    internal static bool IsDash(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row == 8656 && effect == DashCast;

    internal static bool IsDashChild(MonsterCatalog.Variety variety, int effect) =>
        variety.Row == 8656 && effect is FirstGeometry or SecondGeometry or DashBolt;

    internal static async Task Dash(Player player, uint id, SpawnedMonster boss, int action, (int X, int Y) origin,
        (int X, int Y) end, double start, double seconds)
    {
        if (boss.Variety is not { } variety || end == origin) return;
        var triggers = ClientTables.TableOrEmpty("GeometryTrigger").Where(row => row.Int("Id") is 177 or 178)
            .OrderBy(row => row.Int("Id")).ToArray();
        if (triggers.Length != 2 || triggers.Any(row => row.Int("GrantedEffect") != DashBolt)) return;
        var instance = player.Instance;
        bool Current() => ReferenceEquals(player.Instance, instance) && MonsterActionCurrent(player, id, boss, action);
        var native = GolemData.Skill(SkillsFor(player), DashBolt, boss.Level);
        var (min, max) = Monsters.BaseDamage(variety, boss.Level) ?? (1, 1);
        var hit = BossKits.AttackFor(player, variety, boss.Level, DashBolt, 0) with
        {
            Damage = DamagePacket.Of(DamageType.Lightning, min, max).Scale(native.Multiplier),
            Spell = true, Ranged = true, Use = null,
        };
        double At(double offset) => start + seconds * offset / 4;
        if (!await WaitMonsterActionTime(player, id, boss, action, At(DashMove))) return;
        using (ProjectileMutation(player))
        {
            if (!Current()) return;
            double now = AreaTime(player);
            boss.ClientActionWalkStop = null;
            boss.Walk.Slide(end.X, end.Y, Math.Max(.01, At(SecondContact) - now), now);
        }

        double heading = Math.Atan2(end.Y - origin.Y, end.X - origin.X);
        var waves = new List<Task>();
        for (int contact = 0; contact < triggers.Length; ++contact)
        {
            double at = At(contact == 0 ? FirstContact : SecondContact);
            if (!await WaitMonsterActionTime(player, id, boss, action, at)) break;
            var anchor = boss.Walk.Position(at);
            var rule = triggers[contact];
            double facing = heading + rule.Int("__col12") * Math.PI / 180;
            var direction = (X: Math.Cos(facing), Y: Math.Sin(facing));
            waves.Add(Wave(rule, anchor, direction, at));
        }
        await Task.WhenAll(waves);

        async Task Wave(ClientRow rule, (int X, int Y) anchor, (double X, double Y) direction, double at)
        {
            (int X, int Y) Offset(double distance) => (anchor.X + (int)Math.Round(direction.X * distance),
                anchor.Y + (int)Math.Round(direction.Y * distance));
            int count = Math.Clamp(rule.Int("__col5"), 1, 8);
            double spacing = rule.Int("__col8"), length = rule.Int("__col7"), halfWidth = rule.Int("__col3");
            double interval = rule.Int("__col4") / 1000d;
            for (int step = 0; step < count; ++step)
            {
                if (!await WaitMonsterActionTime(player, id, boss, action, at + step * interval)) return;
                double offset = spacing * (step + 1);
                var from = Offset(offset);
                var to = Offset(offset + length);
                uint beam = player.TakeObjectId();
                var art = new BeamEffectObject(from.X, from.Y, 0, to.X * BeamEffectObject.WorldPerCell,
                    to.Y * BeamEffectObject.WorldPerCell, 0, DashBeamArt);
                if (!await SendWorldCreate(player, beam, () => InstanceEntities.CreateObject(beam,
                    InstanceEntities.ObjectTypeHash(BeamEffectObject.TypePath), art.Blob()), null,
                    still: Current, wake: true, awaitBirth: false)) return;
                SendAfter(player, .4, () =>
                {
                    var viewer = instance.PlayersExcept(player.Id).Prepend(player).FirstOrDefault(peer =>
                        ReferenceEquals(peer.Instance, instance) && !peer.Closed && !peer.LeavingArea);
                    return viewer is null ? Task.CompletedTask : SendWorldRemoval(viewer, beam);
                });
                foreach (var peer in instance.PlayersExcept(player.Id).Prepend(player))
                    if (ReferenceEquals(peer.Instance, instance))
                        await ArenaHazards.Hit(peer, id, boss, hit,
                            point => KitavaActTen.LineDistance(point, from, to) <= halfWidth, Current);
            }
        }
    }
}
