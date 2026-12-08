using GameServer.Core;
using GameServer.Core.World;
using static CampaignBossHelpers;
using static Game;

public static class EshEnergyEruption
{
    public const int Start = 12812;
    public const int Geometry = 10381;
    public const int Impact = 7666;
    public const double Duration = 6.733;
    internal const string Art = "Metadata/Effects/Spells/monsters_effects/Breach/TulAndAshBoss/energy_eruption.ao";

    public readonly record struct Plan(int Count, double First, int RadiusModifier)
    {
        public double Contact(int wave) => First + wave * (Duration - First) / (Count + 1);

        public static Plan Read()
        {
            var row = ClientTables.TableOrNull("GeometryTrigger")?.Row(465);
            return new(Math.Clamp(row?.Int("__col3") ?? 10, 1, 10),
                Math.Clamp((row?.Int("__col4") ?? 5500) / 1000d, 0, Duration),
                row?.Ints("StatValues").FirstOrDefault() ?? 80);
        }
    }
}

public static partial class MonsterSkills
{
    static async Task PlayEshEnergyEruption(Player player, uint id, SpawnedMonster esh, int action,
        double start, double seconds, ushort sequence)
    {
        if (esh.Kit.FirstOrDefault(entry => entry.Effect == EshEnergyEruption.Impact) is not { } entry) return;
        var plan = EshEnergyEruption.Plan.Read();
        var native = GolemData.Skill(SkillsFor(player), EshEnergyEruption.Impact, esh.Level);
        var (min, max) = Monsters.BaseDamage(esh.Variety!, esh.Level) ?? (1, 1);
        int chaos = Math.Clamp(native.Stats.GetValueOrDefault(Stat.BaseLightningDamagePctToConvertToChaos), 0, 100);
        var damage = DamagePacket.Of(DamageType.Lightning, min, max).Scale(native.Multiplier)
            .Convert(new DamageConversion().AddSkill(DamageType.Lightning, DamageType.Chaos, chaos));
        var attack = entry.Attack with { Damage = damage, AreaHitsAllPlayers = true, Spell = true };
        double radius = (BossKits.AreaRadius(SkillsFor(player), EshEnergyEruption.Impact, esh.Level) ?? 14)
            * Math.Max(0, 1 + plan.RadiusModifier / 100d) * esh.Effects.AreaScaleFactor;
        var at = esh.Walk.Position(start);
        var aim = player.Walk.Position(start);
        double facing = Math.Atan2(aim.Y - at.Y, aim.X - at.X);
        var effects = new List<TimedEffect>();
        try
        {
            for (int wave = 0; wave < plan.Count; wave++)
            {
                double when = start + seconds * plan.Contact(wave) / EshEnergyEruption.Duration;
                if (!await WaitMonsterActionTime(player, id, esh, action, when)) return;
                await SetMonsterStateAsync(player, id, esh, "music_EnergyEruption", wave + 1);
                await ExpireEffects(player, effects, AreaTime(player));
                double angle = facing + (wave / 2) * Math.Tau / ((plan.Count + 1) / 2);
                double distance = wave % 2 == 0 ? 16 : 47;
                var desired = ((int)Math.Round(at.X + distance * Math.Cos(angle)),
                    (int)Math.Round(at.Y + distance * Math.Sin(angle)));
                var spot = WalkableNear(player, desired);
                if (Dist(desired, spot) > 12) continue;
                await SpawnTimedEffect(player, effects, spot, EshEnergyEruption.Art, when + .45);
                await MonsterAreaHit(player, id, esh, attack, action, spot, radius, sequence);
            }
            await WaitMonsterActionTime(player, id, esh, action, start + seconds);
        }
        finally
        {
            await SetMonsterStateAsync(player, id, esh, "music_EnergyEruption", 0);
            await ClearAllEffects(player, effects);
        }
    }
}
