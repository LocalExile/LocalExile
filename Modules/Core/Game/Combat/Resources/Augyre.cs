public static partial class Game
{
    const double AugyreInterval = 16, AugyreDuration = 8;

    sealed record AugyreRotation(GameArea Area, int Epoch, double Started)
    {
        public bool Current(Player player) =>
            Epoch == player.ProjectileEpoch && ReferenceEquals(Area, player.Area);

        public bool ActiveAt(double now)
        {
            double elapsed = Math.Max(0, now - Started);
            return elapsed >= AugyreInterval && elapsed % AugyreInterval < AugyreDuration;
        }
    }

    static readonly RuleTable<Player, AugyreRotation> AugyreRotations = new();

    static bool AugyreWindowActive(Player player) =>
        AugyreRotations.TryGetValue(player, out var rotation) && rotation.Current(player)
            && rotation.ActiveAt(ResourceEffectsTime(player));

    static void AddAugyreStats(Player player, Dictionary<uint, int> sources)
    {
        if (sources.GetValueOrDefault(Stat.ElementalOverloadRotationActive) == 0
            || player.Closed || player.LeavingArea || player.PlayerLife == 0)
        {
            AugyreRotations.Remove(player);
        }
        else
        {
            double now = ResourceEffectsTime(player);
            if (!AugyreRotations.TryGetValue(player, out var rotation) || !rotation.Current(player))
            {
                rotation = new(player.Area, player.ProjectileEpoch, now);
                AugyreRotations.AddOrUpdate(player, rotation);
            }
            bool active = rotation.ActiveAt(now);
            double within = Math.Max(0, now - rotation.Started) % AugyreInterval;
            double next = now + ((active ? AugyreDuration : AugyreInterval) - within);
            StatsChangeAt(next, () => ResourceEffectsTime(player));
            if (active) sources[Stat.KeystoneElementalOverload] = 1;
        }

        if (sources.GetValueOrDefault(Stat.GainResoluteTechniqueWhileDoNotHaveElementalOverload) != 0
            && !HasElementalOverload(sources))
        {
            sources[Stat.ResoluteTechnique] = 1;
            sources[Stat.GlobalCannotCrit] = 1;
        }
        if (sources.GetValueOrDefault(Stat.ResoluteTechnique) != 0
            && sources.GetValueOrDefault(Stat.PhysicalDamagePlusPctWhileYouHaveResoluteTechnique) is int physical and not 0)
            sources[Stat.PhysicalDamagePlusPct] = ActorScale.Saturate((long)sources.GetValueOrDefault(Stat.PhysicalDamagePlusPct)
                + physical);
    }
}
