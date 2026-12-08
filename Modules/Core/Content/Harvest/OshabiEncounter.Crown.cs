using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Harvest;

public static partial class OshabiEncounter
{
    const ushort CrownSuffering = 1603;
    const double CrownWindup = 1.25, CrownStageSeconds = 2, CrownRecovery = .5;
    const double CrownBaseRadius = 24, CrownInterval = 16;
    const int CrownStackLimit = 10;

    sealed class CrownCast((int X, int Y) centre, double started)
    {
        public readonly (int X, int Y) Centre = centre;
        public readonly double Started = started;
        public readonly Dictionary<Player, (int Count, double Next)> Suffering = [];
        public uint Visual;
        public int Stage;
        public double Radius;
    }

    internal static int CrownStageAt(double elapsed) => elapsed < CrownWindup ? 0
        : Math.Min(4, 1 + (int)((elapsed - CrownWindup) / CrownStageSeconds));

    internal static double CrownRadius(Player player, byte level, int stage) =>
        CrownBaseRadius * (1 + ArenaHazards.Stat(player, 11353 + stage, level,
            Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal) / 100d);

    static async Task StepCrown(Player player, Encounter encounter, Saved state, SpawnedMonster boss, double now)
    {
        if (double.IsNaN(encounter.NextCrown)) encounter.NextCrown = now + 6;
        if (encounter.Crown is not { } crown)
        {
            if (now < encounter.NextCrown || now < boss.BusyUntil || !boss.Hostile || boss.Invulnerable
                || SacredGrove.Members(player).FirstOrDefault(m => m.PlayerLife > 0) is not { } target)
                return;
            if (GroundKindOf("CrownOfThorns") is null) return;
            // SpawnObject 57 uses a server-only facing marker. Keep the marked position for all three radii.
            var centre = target.Walk.Position(now);
            encounter.Crown = new(player.Layout.Near(centre), now);
            encounter.NextCrown = now + CrownInterval;
            boss.BusyUntil = now + CrownWindup + 3 * CrownStageSeconds + CrownRecovery;
            await BossStates(player, state.Boss, ("in_channel_state", 1));
            return;
        }

        int stage = CrownStageAt(now - crown.Started);
        if (stage == 4)
        {
            if (crown.Stage < 4)
            {
                crown.Stage = 4;
                await ClearCrownGround(player, state.Boss, crown);
                await ReleaseCrownSuffering(crown);
                await BossStates(player, state.Boss, ("in_channel_state", 3));
            }
            if (now >= crown.Started + CrownWindup + 3 * CrownStageSeconds + CrownRecovery)
                await ClearCrown(player, encounter, state.Boss);
            return;
        }
        if (stage == 0 || GroundKindOf("CrownOfThorns") is not { } ground) return;

        if (stage != crown.Stage)
        {
            await ClearCrownGround(player, state.Boss, crown);
            crown.Stage = stage;
            crown.Radius = CrownRadius(player, boss.Level, stage);
            double end = crown.Started + CrownWindup + stage * CrownStageSeconds;
            // The ground buff names both damage types. Its ranks do not expose rates,
            // so scale the local rate to the encounter's own monster damage.
            int perMinute = Monsters.BaseDamage(boss.Variety!, boss.Level) is { } baseline
                ? (int)Math.Min(int.MaxValue, Math.Max(1L, (long)baseline.Max * 12)) : 60;
            Dictionary<uint, int> damage = new()
            {
                [Stat.BasePhysicalDamageTakenPerMinute] = perMinute,
                [Stat.BaseFireDamageTakenPerMinute] = perMinute,
            };
            uint visual = crown.Visual = player.TakeObjectId();
            PlaceEncounterGround(player, visual, state.Boss, ground, damage, crown.Centre, crown.Radius, end);
            var obj = new GroundEffectObject(crown.Centre.X, crown.Centre.Y, ground.ArtRow, ground.Art, (float)(end - now))
            {
                Scale = (float)(crown.Radius / Math.Max(1, ground.ArtCells)),
                Team = 1,
            };
            await SendWorldCreate(player, visual, () => InstanceEntities.CreateObject(visual,
                InstanceEntities.ObjectTypeHash(GroundEffectObject.TypePath), obj.Blob()), null, wake: true, awaitBirth: false);
            if (stage == 1) await BossStates(player, state.Boss, ("in_channel_state", 2));
        }

        var members = SacredGrove.Members(player).Where(member => member.PlayerLife > 0 && !InGracePeriod(member)
            && ArenaHazards.Distance(member.Walk.Position(now), crown.Centre) <= crown.Radius).ToHashSet();
        foreach (var prior in crown.Suffering.Keys.Where(member => !members.Contains(member)).ToArray())
        {
            crown.Suffering.Remove(prior);
            await ReleasePlayerDebuff(prior, crown);
        }
        foreach (var member in members)
        {
            var prior = crown.Suffering.GetValueOrDefault(member);
            if (prior.Count >= CrownStackLimit || prior.Next > now) continue;
            int stacks = prior.Count + 1;
            crown.Suffering[member] = (stacks, now + 1);
            await HoldPlayerDebuff(member, crown, CrownSuffering, state.Boss, new Dictionary<uint, int>
            {
                [Stat.BaseAdditionalPhysicalDamageReductionPct] = -stacks,
                [Stat.AdditionalMaximumAllResistancesPct] = -stacks,
            });
        }
    }

    static async Task ClearCrownGround(Player player, uint boss, CrownCast crown)
    {
        if (crown.Visual == 0) return;
        ClearEncounterGrounds(player, boss);
        uint visual = crown.Visual;
        crown.Visual = 0;
        await SendWorldRemoval(player, visual, null);
    }

    static async Task ClearCrown(Player player, Encounter encounter, uint boss)
    {
        if (encounter.Crown is not { } crown) return;
        encounter.Crown = null;
        await ClearCrownGround(player, boss, crown);
        await ReleaseCrownSuffering(crown);
        await BossStates(player, boss, ("in_channel_state", 0));
    }

    static async Task ReleaseCrownSuffering(CrownCast crown)
    {
        foreach (var member in crown.Suffering.Keys.ToArray())
            await ReleasePlayerDebuff(member, crown);
        crown.Suffering.Clear();
    }
}
