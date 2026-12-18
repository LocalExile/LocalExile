using GameServer.Core.World;
using static CampaignBossHelpers;

public static partial class Game
{
    internal static void RemoveTentaclePortalsOnUnload()
    {
        foreach (var (area, state) in MapExtras)
            state.Tentacles?.Retire(area);
    }

    sealed class MaddeningTentacles
    {
        const int Skill = 10467; // EDSElderSlammingTentacles
        const int Range = 21; // EffectDrivenSkill[66]
        const string Portal = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Elder/tentacle_portal/tentacle_portal_supporter.ao";
        const double ContactSeconds = 1.2; // Match the existing Elder contact until the supporter clip is measured.
        readonly List<TimedEffect> portals = [];
        readonly List<(uint Id, (int X, int Y) At)> strikes = [];
        double next = -1, contactAt;
        SpawnedMonster? source;
        MonsterAttack? attack;

        internal void Retire(GameArea area)
        {
            ArenaHazards.RetireObjects(area, [.. portals.Select(portal => portal.Id)]);
            portals.Clear();
            strikes.Clear();
        }

        internal async Task Step(Player runner, double now)
        {
            var area = runner.Area;
            var instance = runner.Instance;
            bool Current() => CurrentGameWork && !runner.Closed && !runner.LeavingArea
                && ReferenceEquals(runner.Instance, instance) && ReferenceEquals(runner.Area, area);
            await ExpireEffects(runner, portals, now);
            var peers = ActivePlayers(runner).Where(p => ReferenceEquals(p.Area, area)).ToArray();
            if (strikes.Count != 0 && now >= contactAt && source is { } caster && attack is { } slam)
            {
                var due = strikes.ToArray();
                strikes.Clear();
                foreach (var (id, at) in due)
                    foreach (var peer in peers)
                        await ArenaHazards.Hit(peer, id, caster, slam, spot => Distance(spot, at) <= Range,
                            () => Current() && ReferenceEquals(peer.Area, area), actorSource: false);
            }

            if (!Current() || now < next) return;
            var living = peers.Where(p => p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p)).ToArray();
            if (living.Length == 0) return;
            var skills = SkillsFor(runner);
            if (source is null)
            {
                if (MapRunOf(runner) is not { } map || Monsters.Find(6435) is not { } variety) return;
                byte level = (byte)Math.Clamp(map.Area.Level, 1, 100);
                var origin = living[0].Walk.Position(now);
                source = new(variety.Name, new(origin.X, origin.Y, 0), 0, 0, 1)
                    { Variety = variety, Level = level, Life = 1, Hostile = true, NoRewards = true };
                attack = BossKits.AttackFor(runner, variety, level, Skill, 0) with
                    { AreaRadius = Range, Scripted = true };
            }

            if (next < 0)
            {
                next = now + 3;
                return;
            }

            var rng = AreaRng(runner);
            var target = living[rng.Next(living.Length)].Walk.Position(now);
            double angle = rng.NextDouble() * Math.Tau;
            contactAt = now + ContactSeconds;
            next = now + Math.Max(1, skills.CooldownMs(Skill, 1) / 1000d);
            for (int i = 0; i < 2 && Current(); i++)
            {
                var at = RingSpot(runner, target, angle + i * Math.PI, 12);
                if (strikes.Any(strike => strike.At == at)) continue;
                uint id = await SpawnTimedEffect(runner, portals, at, Portal, now + 2.4, still: Current);
                if (id != 0 && Current()) strikes.Add((id, at));
            }
        }
    }
}
