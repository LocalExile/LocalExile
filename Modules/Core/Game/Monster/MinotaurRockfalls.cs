using GameServer.Core.World;

public static partial class Game
{
    internal const int MinotaurSlamEffect = 6088;
    const string MinotaurRockArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Minotaur/rockafall/";
    // The contact keys in rockdrop_v01_01..04.amd, in seconds.
    static readonly double[] MinotaurRockContacts = [1.199, 1.099, 1.133, 1.233];
    static readonly RuleTable<GameArea, MinotaurRockfallField> MinotaurRockfalls = new();

    sealed class MinotaurRockfallField
    {
        public readonly List<CampaignBossHelpers.TimedEffect> Effects = [];
        public readonly List<MinotaurRockfall> Zones = [];
    }

    sealed record MinotaurRockfall(uint OwnerId, SpawnedMonster Owner, MonsterAttack Impact,
        (int X, int Y) At, double Radius, double Expires, uint Visual)
    {
        public double NextFall;
    }

    static async Task StartMinotaurRockfall(Player player, uint id, SpawnedMonster boss, MonsterAttack attack,
        (int X, int Y) centre, double radius)
    {
        var area = player.Area;
        if (guardianArenasUnloading || !MonsterPresent(player, id, boss)) return;
        var gate = GuardianArenaGates.GetValue(area, _ => new(1, 1));
        await gate.WaitAsync();
        try
        {
            if (guardianArenasUnloading || !ReferenceEquals(area, player.Area) || !MonsterPresent(player, id, boss)) return;
            await AddMinotaurRockfall(player, id, boss, attack, centre, radius);
        }
        finally { gate.Release(); }
    }

    static async Task AddMinotaurRockfall(Player player, uint id, SpawnedMonster boss, MonsterAttack attack,
        (int X, int Y) centre, double radius)
    {
        var area = player.Area;
        bool Current() => !guardianArenasUnloading && ReferenceEquals(player.Area, area) && MonsterPresent(player, id, boss);
        if (!Current()) return;
        var stats = GolemData.Skill(SkillsFor(player), MinotaurSlamEffect, boss.Level).Stats;
        double duration = stats.GetValueOrDefault(Stat.BaseSkillEffectDuration) / 1000d;
        if (duration <= 0 || radius <= 0) return;
        double now = AreaTime(player);
        var zones = MinotaurRockfalls.GetValue(area, _ => new());
        const string areaArt = MinotaurRockArt + "instability_zone.ao";
        uint visual = await CampaignBossHelpers.SpawnTimedEffect(player, zones.Effects, centre, areaArt,
            now + duration, AreaArtScale(radius, areaArt), still: Current);
        if (visual == 0 || !Current())
        {
            if (visual != 0 && guardianArenasUnloading)
                OnGuardianArea(area, world => { if (world.Objects.Has(visual)) RemoveGuardianObject(world, visual); });
            else if (visual != 0)
            {
                int index = zones.Effects.FindIndex(effect => effect.Id == visual);
                if (index >= 0) zones.Effects[index] = zones.Effects[index] with { Ends = now };
            }
            return;
        }
        var impact = new MonsterAttack(attack.SkillId, 0, 0, attack.Damage.Scale(.65))
        {
            Effect = MinotaurSlamEffect,
            AreaRadius = 5 * boss.Effects.AreaScaleFactor,
            Secondary = true,
        };
        zones.Zones.Add(new(id, boss, impact, centre, radius, now + duration, visual) { NextFall = now + .75 });
    }

    internal static async Task TickMinotaurRockfalls(Player player)
    {
        var area = player.Area;
        if (!MinotaurRockfalls.TryGetValue(area, out var field)) return;
        double now = AreaTime(player);
        foreach (var zone in field.Zones.ToArray())
        {
            if (guardianArenasUnloading || !ReferenceEquals(player.Area, area) || !GuardianRunner(player)) return;
            if (now >= zone.Expires || !MonsterPresent(player, zone.OwnerId, zone.Owner))
            {
                field.Zones.Remove(zone);
                int visual = field.Effects.FindIndex(effect => effect.Id == zone.Visual);
                if (visual >= 0)
                    field.Effects[visual] = field.Effects[visual] with { Ends = now };
                continue;
            }
            if (now < zone.NextFall) continue;
            zone.NextFall = now + .85;
            var random = AreaRng(player);
            int variant = random.Next(MinotaurRockContacts.Length);
            double contact = MinotaurRockContacts[variant];
            if (now + contact >= zone.Expires) continue;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                double angle = random.NextDouble() * Math.Tau;
                double distance = Math.Sqrt(random.NextDouble()) * zone.Radius;
                var at = (X: zone.At.X + (int)Math.Round(Math.Cos(angle) * distance),
                    Y: zone.At.Y + (int)Math.Round(Math.Sin(angle) * distance));
                if (at.X < 0 || at.Y < 0 || at.X >= player.Layout.GridW || at.Y >= player.Layout.GridH
                    || player.Barrier.Contains(at) || !player.Layout.WalkableFor(at.X, at.Y, 0)) continue;
                var strike = new MonsterDelayedStrike(contact, MinotaurRockArt + $"rockdrop_{variant + 1:00}.ao",
                    MinotaurRockArt + "ground_slam.ao", .7, false);
                await PlaceMonsterMarker(player, zone.OwnerId, zone.Owner, zone.Impact, strike, at);
                break;
            }
        }
        await CampaignBossHelpers.ExpireEffects(player, field.Effects, now);
    }
}
