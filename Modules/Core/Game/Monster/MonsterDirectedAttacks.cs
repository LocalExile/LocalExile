using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.World;
using GameServer.Core.Protocol.Instance;
using static Game;

internal static class MonsterDirectedAttacks
{
    internal const int BeastCleave = 7307;
    internal const int DjinnWaterBeam = 11694;

    internal static bool Handles(int effect) => effect is BeastCleave or DjinnWaterBeam;

    internal static async Task Run(Player player, uint id, SpawnedMonster monster, MonsterAttack attack, int action,
        double startsAt, double duration, (int X, int Y) origin, (int X, int Y) aim, ushort sequence)
    {
        if (GhorrAttacks.Handles(monster.Variety, attack.Effect))
        {
            if (attack.Effect == GhorrAttacks.Field)
                await GhorrAttacks.RunField(player, id, monster, action, startsAt, duration, aim);
            else if (attack.Effect == GhorrAttacks.MortarCast)
                await GhorrAttacks.RunMortar(player, id, monster, action, startsAt, duration, origin, aim, sequence);
            else
                await GhorrAttacks.GrabWithHooks(player, id, monster, action, startsAt, duration, origin, aim);
            return;
        }
        if (attack.Effect == KtashTeeth && monster.Variety?.Row == 9377)
        {
            await KtashSpitTeeth(player, id, monster, action, startsAt, duration, origin, aim, sequence);
            return;
        }
        if (attack.Effect == KtashFissureSlam && monster.Variety?.Row == 9377)
        {
            await KtashFissures(player, id, monster, attack, action, startsAt, duration, origin, aim);
            return;
        }
        if (attack.Effect == OriathEnforcerSunder)
        {
            await Sunder(player, id, monster, attack, action, startsAt, duration, origin, aim);
            return;
        }
        if (attack.Effect == AmarissaLance)
        {
            await CracklingLance(player, id, monster, attack, action, startsAt, duration, origin, aim);
            return;
        }
        if (attack.Effect == AmbrosiaIncinerate)
        {
            await FireCone(player, id, monster, attack, action, startsAt, duration, origin, aim);
            return;
        }
        if (attack.Effect is BroodWaterWave or MalachaiWave)
        {
            await Wave(player, id, monster, attack, action, startsAt, duration, origin, aim, sequence);
            return;
        }
        bool beam = attack.Effect == DjinnWaterBeam;
        double dx = aim.X - origin.X, dy = aim.Y - origin.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        if (length <= 0) return;
        dx /= length;
        dy /= length;
        double scale = monster.Effects.AreaScaleFactor;
        bool Inside((int X, int Y) point)
        {
            double x = point.X - origin.X, y = point.Y - origin.Y;
            double along = x * dx + y * dy;
            if (along < 0) return false;
            return beam ? along <= 85 * scale && Math.Abs(x * dy - y * dx) <= 5 * scale
                : x * x + y * y <= 15 * scale * (15 * scale);
        }

        // The djinn's three waterjet_01 contact keys, relative to its 3-second base cast.
        double[] fractions = beam ? [1.495 / 3, 1.795 / 3, 2.108 / 3] : [0.5];
        foreach (double fraction in fractions)
        {
            if (!await WaitMonsterActionTime(player, id, monster, action, startsAt + duration * fraction)) return;
            var peers = player.Instance.Presence.PlayersExcept(player.Id);
            await Task.WhenAll(peers.Prepend(player)
                .Where(target => !target.Closed && !target.LeavingArea && ReferenceEquals(target.Instance, player.Instance))
                .Select(target => ArenaHazards.Hit(target, id, monster, attack, Inside,
                    () => MonsterActionCurrent(player, id, monster, action))));
        }
    }
}
