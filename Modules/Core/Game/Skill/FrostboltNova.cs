using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;

public static partial class Game
{
    const string FrostboltNovaEffect = "IceNovaAltX";

    sealed class FrostboltNovaUse(int epoch)
    {
        public long[] Bolts = [];
        public bool Attached => Bolts.Length > 0;
        public bool Current(Player player) => player.ProjectileActive(epoch) && player.PlayerLife > 0;
    }

    static List<(int X, int Y)>? FrostboltNovaCentres(AreaHitExecutionState state, int cap, double now)
    {
        var player = state.Player;
        var use = state.Overlay.FrostboltNova;
        var session = player.ProjectileRuntime;
        if (state.Context.Repeat > 0 && use is not null && !use.Attached) return null;
        if (session is not { Active: true }) return use is { Attached: true } ? [] : null;

        var frostbolts = session.Runtime.Projectiles.Where(p => p.Use.Owner.Id == player.Id
            && p.Use.Payload is ProjectileOffense { FromTotem: false, FromTrapOrMine: false } shot
            && SkillsFor(player).EffectId(shot.Effect) is "FrostBolt" or "FrostBoltAltX" or "FrostBoltAltY" or "FrostBoltRoyale");
        static (int X, int Y) Cell(ProjectileEntity bolt) =>
            ((int)Math.Round(bolt.Position.X), (int)Math.Round(bolt.Position.Y));

        if (state.Context.Repeat == 0 || use is null)
        {
            var chosen = frostbolts.Where(bolt => Dist(state.To, Cell(bolt)) <= Math.Max(60, state.Radius + 30))
                .OrderBy(bolt => Dist(state.To, Cell(bolt))).ThenBy(bolt => bolt.Id).Take(cap).ToArray();
            if (chosen.Length == 0) return null;
            if (use is not null)
            {
                use.Bolts = chosen.Select(bolt => bolt.Id).ToArray();
                EndFrostboltNovaCastHold(state, now);
            }
            TraceWave(chosen);
            return chosen.Select(Cell).ToList();
        }

        var retained = frostbolts.Where(bolt => use.Bolts.Contains(bolt.Id)).OrderBy(bolt => bolt.Id).ToArray();
        if (retained.Length > 0) TraceWave(retained);
        return retained.Select(Cell).ToList();

        void TraceWave(ProjectileEntity[] bolts)
        {
            if (ServerTrace.Projectiles)
                Console.WriteLine($"[gateway] {player.Connection.Remote} Frostbolt Nova wave {state.Context.Repeat + 1} "
                    + $"t={now:F4} bolts={string.Join(',', bolts.Select(bolt => bolt.Id).Order())}");
        }
    }

    static void EndFrostboltNovaCastHold(AreaHitExecutionState state, double now)
    {
        var player = state.Player;
        int effect = state.Gem.Effect;
        if (!player.Connection.LockstepClient || player.ActionCount != state.Action || player.LockstepBusyUntil <= now
            || SpellTimingFor(player, effect, state.SkillId)?.DurationSeconds is not double duration || duration <= 0) return;
        double single = duration / PlayerActionFactor(player);
        int repeats = SpellRepeats(player, state.SkillId, effect);
        double start = player.LockstepBusyUntil - single * (1 + repeats);
        if (start <= now)
            HoldLockstepSpell(player, state.SkillId, effect, state.Context.Sequence, start, single, animationRepeats: 0);
    }
}
