public static partial class Game
{
    internal const int BreachExpandingNovaEffect = 4890;

    /// <summary>Radius of the nova the clip's contact <paramref name="contact"/> releases: the skill gains its area per
    /// contact point, none on the first (assumed, as is the player's Shock Nova radius as the base).</summary>
    internal static int ExpandingNovaRadius(Func<uint, int> stat, int contact) =>
        SkillArea.Radius(ShockNovaRadius, key => key == SkillArea.Increase
            ? stat(key) + contact * stat(Stat.ShockNovaSkillAreaOfEffectPlusPctPerContactPoint)
            : stat(key), spell: true);

    // BreachShockNovaExpanding: one cast, one nova on each contact of breach_nova, each larger than the last. The ring
    // Shock Nova casts before its nova deals newshocknova_first_ring_damage_+%_final -100 here, so only the novas hit.
    static async Task RunBreachExpandingNova(Player player, uint id, SpawnedMonster monster, MonsterAttack attack,
        int action, ushort sequence, double startedAt, double seconds)
    {
        if (player.Instance is not { } instance) return;
        var area = player.Area;
        var stats = GolemData.Skill(SkillsFor(player), BreachExpandingNovaEffect, monster.Level).Stats;
        var clip = monster.Variety is { } variety
            ? SkillsFor(player).MonsterContact(variety.Id, "SpellAreaOfEffectLightning", sequence) : null;
        double[] contacts = clip is { Contacts: { Count: > 0 } frames, LengthMs: > 0 }
            ? [.. frames.Select(frame => Math.Clamp((double)frame.Ms, 0, clip.LengthMs) / clip.LengthMs)]
            : [clip?.ContactFraction ?? .5];
        bool Current() => MonsterActionRunning(area, id, monster, action);
        async Task PeerHit(Player peer, (int X, int Y) centre, double radius, MonsterAttack hit)
        {
            try
            {
                await MonsterPeerAreaHit(peer, area, id, monster, hit, centre, radius, sequence,
                    current: Current,
                    minionDamageFactor: Math.Max(0, 1 + stats.GetValueOrDefault(
                        Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions) / 100d));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[monster] Breach expanding nova hit on {peer.Id} failed: {ex}");
            }
        }
        for (int contact = 0; contact < contacts.Length; contact++)
        {
            double due = startedAt + seconds * contacts[contact];
            if (!ContinueMonsterAction(ref player,
                await WaitSharedMonsterAction(player, id, monster, action, due))) return;
            var centre = monster.Walk.Position(area.Driven && area.Frame > 0 ? area.Time : AreaTime(player));
            double radius = ExpandingNovaRadius(stats.GetValueOrDefault, contact) * monster.Effects.AreaScaleFactor;
            if (!double.IsFinite(radius) || radius < 0) continue;
            var hit = attack with { AreaRadius = radius, Projectile = null, Release = null };
            // the players of the action's own area: the driver may have moved since it began
            await Task.WhenAll(AreaPlayersIn(instance, area).Select(peer => PeerHit(peer, centre, radius, hit)));
        }
    }
}
