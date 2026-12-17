public static partial class Game
{
    const string StaticDischargeArt = "Metadata/Effects/Spells/static_strike/staticstrike.ao",
        StaticShockwaveArt = "Metadata/Effects/Spells/static_strike/staticstrike_shockwave.ao";

    // No client table holds it: the gem's radius when it last had this form (3.1.0 to 3.11.0).
    const int StaticDischargeRadius = 20;
    const double StaticDischargeArtSeconds = 1.5;

    /// <summary>The Static Strike gems had before 3.11.0, which monsters kept (ActionTypes <c>StaticStrike</c>; the gem's
    /// is <c>StaticStrikeNew</c>): the hit leaves static energy on the attacker, and the energy damages everyone around
    /// it when its time is over.</summary>
    internal static bool MonsterStaticStrike(int? effect) =>
        effect is int row && SkillCatalog.ActionTypeId(row) == "StaticStrike";

    /// <summary>A landed Static Strike. The client draws the charge on the attacker from the hit itself (action 1414f0670);
    /// of the discharge it only loads the art, so that is the server's to show.</summary>
    static void GainStaticEnergy(Player player, uint id, SpawnedMonster monster, MonsterAttack attack)
    {
        if (!MonsterStaticStrike(attack.Effect) || !CurrentGameWork) return;
        var stats = GolemData.Skill(SkillsFor(player), attack.Effect!.Value, monster.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        double seconds = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), _ => 0, Get);
        if (seconds <= 0) return;
        double radius = SkillArea.Radius(StaticDischargeRadius, Get, spell: false) * monster.Effects.AreaScaleFactor;
        // It cannot be evaded.
        var discharge = attack with
        {
            Damage = attack.Damage.Scale(Math.Max(0, 1 + Get(Stat.StaticStrikeExplosionDamagePlusPctFinal) / 100d)),
            GuaranteedAccuracy = true,
        };
        var (instance, area) = (player.Instance, player.Area);
        ushort energy = player.NextBuff++;
        area.Buffs.Set(id, global::BuffRows.Spec(StaticStrikeBuffRow, id, new Dictionary<uint, int>(), seconds, tag: energy));
        StagedAttack.After(player, seconds, async () =>
        {
            // Whoever was struck may have left since; the energy dies with the attacker.
            if (StagedAttack.Viewer(player, instance, area) is not { } viewer || !MonsterPresent(viewer, id, monster)) return;
            area.Buffs.Clear(id, StaticStrikeBuffRow, id, tag: energy);
            var at = monster.Walk.Position(AreaTime(viewer));
            await PresentEffectArt(viewer, StaticDischargeArt, at, seconds: StaticDischargeArtSeconds);
            await PresentEffectArt(viewer, StaticShockwaveArt, at, seconds: StaticDischargeArtSeconds);
            await StagedAttack.HitPlayers(instance, id, monster, discharge,
                point => ArenaHazards.Distance(point, at) <= radius, () => !monster.Dead);
        });
    }
}
