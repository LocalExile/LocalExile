public static partial class Game
{
    const string StaticDischargeArt = "Metadata/Effects/Spells/static_strike/staticstrike.ao",
        StaticShockwaveArt = "Metadata/Effects/Spells/static_strike/staticstrike_shockwave.ao";

    // The old exploding-stack Static Strike kept by monsters (ActiveSkills static_strike_old, ActionType StaticStrike;
    // the player's current gem is StaticStrikeNew). No client table holds its radius now: the old gem's was 20.
    const int StaticDischargeRadius = 20;
    const double StaticDischargeArtSeconds = 1.5;
    // Static Strike's old charge is BuffDefinitions 383 static_weapon_buff ("Static Strike deals damage around you as
    // each stack expires"), not the current gem's 1172 static_strike_buff.
    const ushort OldStaticStrikeBuffRow = 383;

    /// <summary>The Static Strike gems had before 3.4 (the exploding-stack form, which monsters kept; ActionTypes
    /// <c>StaticStrike</c>; the current gem's is <c>StaticStrikeNew</c>): the hit leaves static energy on the attacker,
    /// and the energy damages everyone around it when its time is over.</summary>
    internal static bool MonsterStaticStrike(int? effect) =>
        effect is int row && SkillCatalog.ActionTypeId(row) == "StaticStrike";

    /// <summary>A landed Static Strike. The client draws the charge on the attacker from the hit itself (action 1414f0670);
    /// of the discharge it only loads the art, so that is the server's to show.</summary>
    static void GainStaticEnergy(Player player, uint id, SpawnedMonster monster, MonsterAttack attack)
    {
        if (!MonsterStaticStrike(attack.Effect) || !CurrentGameWork) return;
        var stats = GolemData.Skill(SkillsFor(player), attack.Effect!.Value, monster.Level).Stats;
        int Get(uint key) => stats.GetValueOrDefault(key);
        double seconds = SkillDurationModifiers.Seconds(Get(Stat.BaseSkillEffectDuration), key => monster.Effects[key], Get);
        if (seconds <= 0) return;
        double radius = SkillArea.Radius(StaticDischargeRadius, Get, spell: false) * monster.Effects.AreaScaleFactor;
        // It cannot be evaded, and it is an area hit around the attacker (players' area-damage defences apply).
        var discharge = attack with
        {
            Damage = attack.Damage.Scale(Math.Max(0, 1 + Get(Stat.StaticStrikeExplosionDamagePlusPctFinal) / 100d)),
            GuaranteedAccuracy = true,
            AreaRadius = radius,
            AreaAtSelf = true,
        };
        var (instance, area) = (player.Instance, player.Area);
        ushort energy = player.NextBuff++;
        area.Buffs.Set(id, global::BuffRows.Spec(OldStaticStrikeBuffRow, id, new Dictionary<uint, int>(), seconds, tag: energy));
        StagedAttack.After(player, seconds, async () =>
        {
            area.Buffs.Clear(id, OldStaticStrikeBuffRow, id, tag: energy);
            // Whoever was struck may have left since; the energy dies with the attacker.
            if (StagedAttack.Viewer(player, instance, area) is not { } viewer || !MonsterPresent(viewer, id, monster)) return;
            var at = monster.Walk.Position(AreaTime(viewer));
            await PresentEffectArt(viewer, StaticDischargeArt, at, seconds: StaticDischargeArtSeconds);
            await PresentEffectArt(viewer, StaticShockwaveArt, at, seconds: StaticDischargeArtSeconds);
            await StagedAttack.HitPlayers(instance, id, monster, discharge,
                point => ArenaHazards.Distance(point, at) <= radius, () => !monster.Dead);
        });
    }
}
