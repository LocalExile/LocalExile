using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const string ArsonistFirestorm = "TormentDaemonFirestorm";
    const string ArsonistFirestormBolt = "Metadata/Effects/Spells/Firestorm_02/firestorm_bolt.ao";
    const double ArsonistBoltContact = 0.309;
    // The daemon's server AI owns its repeat interval, and GE 1395 does not specify a bolt cadence.
    const double ArsonistRepeat = 5;
    const int ArsonistBoltDelayMs = 200;

    sealed class ArsonistStormClock
    {
        public double NextAt;
        public Task Cast = Task.CompletedTask;
    }

    static readonly RuleTable<SpawnedMonster, ArsonistStormClock> ArsonistStorms = new();

    internal static void StartArsonistFirestorm(Player player, uint id, SpawnedMonster monster)
    {
        if (!MonsterPresent(player, id, monster) || monster is { Invulnerable: true } || !monster.Hostile
            || monster.Variety is not { } variety) return;
        double now = AreaTime(player);
        var clock = ArsonistStorms.GetOrCreateValue(monster);
        if (clock.NextAt > now || !clock.Cast.IsCompleted) return;
        clock.NextAt = now + ArsonistRepeat;
        var world = player.Area;
        var from = monster.Walk.Position(now);
        var target = AreaPlayers(player)
            .Where(peer => peer.PlayerLife > 0 && !InGracePeriod(peer) && peer.Connection.PlayerSent
                && !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Area, world))
            .MinBy(peer => Dist(from, peer.Walk.Position(AreaTime(peer))));
        if (target is null) return;
        var aim = target.Walk.Position(AreaTime(target));
        if (Dist(from, aim) > variety.AggroRange) return;

        var skills = SkillsFor(player);
        int effect = skills.EffectRow(ArsonistFirestorm);
        if (effect < 0) return;
        var native = GolemData.Skill(skills, effect, monster.Level);
        var attack = BossKits.AttackFor(player, variety, monster.Level, effect, SkillCatalog.FirstSkillId);
        int duration = native.Stats.GetValueOrDefault(Stat.BaseSkillEffectDuration);
        int baseRadius = native.Stats.GetValueOrDefault(Stat.ActiveSkillBaseAreaOfEffectRadius);
        if (duration <= 0 || baseRadius <= 0 || attack.Damage.IsZero) return;

        int delay = native.Stats.GetValueOrDefault(Stat.FireStormFireballDelayMs);
        if (delay <= 0) delay = ArsonistBoltDelayMs;
        int increasedArea = native.Stats.GetValueOrDefault(Stat.FirestormBaseAreaOfEffectPlusPct);
        double impact = baseRadius * monster.Effects.AreaScaleFactor;
        var storm = new SkillCatalog.StormInfo(duration, delay, impact * Math.Sqrt(Math.Max(0, 1 + increasedArea / 100d)),
            attack.Damage);
        ushort sequence = player.NextActionSequence();
        bool Present() => ReferenceEquals(player.Area, world) && MonsterPresent(player, id, monster);
        clock.Cast = CastArsonistFirestorm();
        return;

        async Task CastArsonistFirestorm()
        {
            try
            {
                await AreaDelay(player, attack.Seconds);
                if (!Present()) return;
                var falls = StormFalls(storm, 0, aim, id, sequence);
                await Task.WhenAll(falls.Select(fall => DropBolt(fall.At, fall.Cell)));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Console.WriteLine($"[torment] Arsonist Firestorm 0x{id:x}: {ex.Message}");
            }
        }

        async Task DropBolt(double delaySeconds, (int X, int Y) spot)
        {
            if (delaySeconds > 0) await AreaDelay(player, delaySeconds);
            if (!Present()) return;
            uint bolt = player.TakeObjectId();
            _ = SendWorldCreate(player, bolt, () => InstanceEntities.CreateObject(bolt,
                InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                new EffectObject(spot.X, spot.Y, ArsonistFirestormBolt).Blob()), still: Present, awaitBirth: false,
                afterCreation: () => [InstanceProtocol.EnterWakeZone(bolt), InstanceProtocol.AnimationUpdate(bolt, 0, 0, 1)]);
            try
            {
                await AreaDelay(player, ArsonistBoltContact);
                if (!Present()) return;
                await Task.WhenAll(AreaPlayers(player).Where(peer => peer.PlayerUpdatesState is PlayerUpdatesState
                    && peer.Connection.PlayerSent && !peer.Closed && !peer.LeavingArea).Select(Hit));
                int burn = native.Stats.GetValueOrDefault(Stat.BaseFireDamageToDealPerMinute);
                int burnMs = native.Stats.GetValueOrDefault(Stat.FirestormDropBurningGroundDurationMs);
                if (Present() && burn > 0 && burnMs > 0)
                    await LeaveSkillGround(player, id, attack with
                    {
                        Ground = new("Fire", 0, new Dictionary<uint, int> { [Stat.BaseFireDamageToDealPerMinute] = burn },
                            impact, burnMs / 1000d),
                    }, spot);
            }
            finally
            {
                if (ReferenceEquals(player.Area, world) && !player.Closed && !player.LeavingArea)
                    await SendWorldRemoval(player, bolt, null);
            }

            Task Hit(Player peer) => AsPlayer(peer, (PlayerUpdatesState)peer.PlayerUpdatesState!, () =>
                MonsterDetachedAreaHit(peer, id, monster, attack with { Ground = null }, spot, impact, sequence,
                    () => Present() && ReferenceEquals(peer.Area, world)));
        }
    }
}
