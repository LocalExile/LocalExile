using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using static Game;

/// <summary>Chayula's mass Flicker Strike (BreachMassFlickerStrike): mass_flicker_strike_number_of_teleports strikes
/// in a row, each after a teleport beside a player, at flicker_strike_more_attack_speed_+%_final. The order of the
/// targets (the players in the area in turn that it may strike: not paused, not immune, out of their Grace Period and
/// within ArenaReach) is our choice. A strike with no player to strike, or whose landing is blocked, is left
/// out.</summary>
static class BreachMassFlicker
{
    const int Effect = 6377;
    const int ArenaReach = 45;
    static readonly uint Teleports = Stat.Of("mass_flicker_strike_number_of_teleports");
    static readonly uint MoreSpeed = Stat.Of("flicker_strike_more_attack_speed_+%_final");

    // The data's count, bounded as in AukunaFlickerThrust.
    static int Strikes(IReadOnlyDictionary<uint, int> stats) => Math.Clamp(stats.GetValueOrDefault(Teleports), 1, 12);

    internal static bool Handles(MonsterCatalog.Variety? variety, int? effect) =>
        variety?.Row is 5443 or 5444 && effect == Effect;

    internal static MonsterAttack Build(Player player, MonsterCatalog.Variety variety, byte level, ushort skill)
    {
        var attack = BossKits.AttackFor(player, variety, level, Effect, skill);
        var stats = GolemData.Skill(SkillsFor(player), Effect, level).Stats;
        int count = Strikes(stats);
        double speed = Math.Max(.01, 1 + stats.GetValueOrDefault(MoreSpeed) / 100d);
        return attack with
        {
            Effect = Effect, Stationary = true, Use = null, Projectile = null, Range = ArenaReach,
            Seconds = attack.Seconds * count / speed, AreaRadius = attack.Range, AreaHitsAllPlayers = true,
        };
    }

    internal static async Task Play(Player player, uint id, SpawnedMonster boss, MonsterAttack attack,
        int action, double start, double seconds, ushort sequence)
    {
        var stats = GolemData.Skill(SkillsFor(player), Effect, boss.Level).Stats;
        int count = Strikes(stats);
        double segment = seconds / count;
        for (int strike = 0; strike < count; strike++)
        {
            // The strikes outlast a runner who dies or leaves: another living player's view carries them on.
            double blink = start + segment * (strike + .25);
            if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, boss, action, blink)))
                return;
            var center = (X: 0, Y: 0);
            bool landed = true, built = false;
            byte[]? Blink()
            {
                built = true;
                double now = AreaTime(player);
                var targets = (player.Instance?.PlayersExcept(player.Id).Prepend(player) ?? [player])
                    .Where(peer => ReferenceEquals(peer.Area, player.Area) && !peer.Closed && !peer.LeavingArea
                        && peer.PlayerLife > 0 && !peer.Paused && !peer.Immune && !InGracePeriod(peer)
                        && Dist(peer.Walk.Position(now), boss.Walk.Position(now)) <= ArenaReach).ToArray();
                if (targets.Length == 0)
                {
                    landed = false;
                    return null;
                }
                center = targets[strike % targets.Length].Walk.Position(now);
                var from = boss.Walk.Position(now);
                var landing = CampaignBossHelpers.WalkableNear(player,
                    ArenaHazards.Toward(center, from, LivingCollision.Size(boss) + 2));
                if (player.Barrier.Contains(landing)
                    || !player.Layout.WalkableFor(landing.X, landing.Y, Math.Max(0, LivingCollision.Size(boss))))
                {
                    landing = from;
                    landed = false;
                }
                boss.Walk.Teleport(landing.X, landing.Y, now);
                return MonsterPositionCorrection(id, boss, landing);
            }
            while (true)
            {
                try
                {
                    if (await SendMonsterAction(player, id, boss, action, Blink) || !landed) break;
                }
                // Leaving cancels a wait that comes before the send; a blink already built is never built again.
                catch (OperationCanceledException) when (!built
                    && AreaUpdateContext.Value?.Stop.IsCancellationRequested == true) { }
                // Unsent because the runner dropped out after the wait: send it through another one.
                var gone = player;
                if (built || !ContinueMonsterAction(ref player,
                        await WaitSharedMonsterAction(player, id, boss, action, blink))
                    || ReferenceEquals(gone, player)) return;
            }
            // No player to strike, or a blocked landing: only this strike is left out.
            if (!landed) continue;
            if (!ContinueMonsterAction(ref player, await WaitSharedMonsterAction(player, id, boss, action,
                    start + segment * (strike + .75)))) return;
            try
            {
                await MonsterAreaHit(player, id, boss, attack, action, center,
                    attack.AreaRadius * boss.Effects.AreaScaleFactor, sequence);
            }
            // Leaving cancels a wait inside the contact. It is not sent again (no second damage): the next strike's
            // wait hands the rest on.
            catch (OperationCanceledException) when (AreaUpdateContext.Value?.Stop.IsCancellationRequested == true) { }
        }
    }
}
