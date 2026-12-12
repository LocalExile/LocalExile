using GameServer.Core;

namespace GameServer.Modules.Heist;

static partial class HeistWingGuards
{
    sealed record EquipmentAura(PlayerMinions.Aura? Allies, int Radius, int Min, int Max);
    sealed record CombatReady(BuffSpec Buff, double Duration, double Delay, double Cooldown);
    sealed record Support(byte Rogue, EquipmentAura? Aura, CombatReady? Huck);

    // The weapon suffix is exclusive. Resolve the signed crew's level, not the
    // level a monster of this area would have chosen for its innate abilities.
    static EquipmentAura? Equipment(Player p, HeistContractPlan plan, byte hired)
    {
        foreach (var row in ClientTables.Table("HeistNPCAuras"))
        {
            int level = HeistCrew.Bonus(p, plan, (uint)row.Int("Stat") + 1, hired);
            if (level <= 0) continue;
            int effect = row.Int("GrantedEffect");
            var skills = SkillsFor(p);
            if (skills.EffectId(effect) is not { } name || !AuraCatalog.Supported(name)) continue;
            ushort buff = AuraCatalog.BuffRow(name);
            var aura = new AuraCatalog.Aura(0, effect, name, name, 0, buff, 0, 0, Level: level);
            int radius = AuraRadius.Of(aura, 0, skills, Program.Stats);
            if (name == "Pride")
            {
                var (min, max) = AuraCatalog.PridePhysicalDamageTaken(aura, 0, skills, Program.Stats);
                return new(null, radius, min, max);
            }
            var stats = AuraCatalog.RawStats([aura], 0, skills, Program.Stats).ToArray();
            var allies = new PlayerMinions.Aura(name, buff, radius, stats)
            {
                SharesWithAllies = true,
                PoolBonus = AuraCatalog.Bonus([aura], 0, skills, Program.Stats),
            };
            return new(allies, radius, 0, 0);
        }
        return null;
    }

    static CombatReady? Huck(Player p, HeistContractPlan plan, byte hired)
    {
        if (HeistCrew.Bonus(p, plan, Stat.HeistNpcDisplayHuckCombat, hired) == 0) return null;
        var skills = SkillsFor(p);
        int effect = skills.EffectRow("HeistHuckGrantBuff");
        int duration = skills.EffectStats(effect, 1).FirstOrDefault(s => s.Item1 == Stat.BaseSkillEffectDuration).Item2;
        // The row names damage, attack, cast and movement speed but has no
        // BuffTemplates values. These four magnitudes are estimates.
        return new(BuffWithValues("master_buff_huck", [20, 10, 10, 10]), duration / 1000d,
            skills.CastTimeMs(effect) / 1000d, skills.CooldownMs(effect, 1) / 1000d);
    }

    static void SupportCrew(Player player, HeistContractPlan plan, Duty duty, double dt)
    {
        if ((duty.Refresh -= dt) > 0) return;
        duty.Refresh = 0.25;
        duty.Crew ??= duty.Hired.Select(hired => new Support(hired, Equipment(player, plan, hired),
            Huck(player, plan, hired))).Where(s => s.Aura != null || s.Huck != null).ToArray();
        double now = AreaTime(player);
        foreach (var support in duty.Crew)
        {
            uint id = CompanionId(player, plan, support.Rogue);
            if (!player.Area.Monsters.TryGetValue(id, out var ally) || ally.Dead) continue;
            if (support.Aura is { Allies: { } allies }) SyncAllyNpcAura(player, id, ally, allies, now);
            else if (support.Aura is { } aura) SyncAllyNpcPride(player, id, ally, aura.Radius, aura.Min, aura.Max, now);

            if (support.Huck is not { } ready || now < duty.NextBuff) continue;
            // A job takes precedence over a combat buff. Starting a new job
            // while Huck winds up postpones the cast until that job finishes.
            if (now < ally.BusyUntil || !ally.Aggro)
            {
                duty.Casting = false;
                continue;
            }
            if (!duty.Casting)
            {
                duty.NextBuff = now + ready.Delay;
                duty.Casting = true;
                continue;
            }
            duty.Casting = false;
            duty.NextBuff = now + ready.Cooldown;
            var at = ally.Walk.Position(now);
            foreach (var peer in player.Frames.Players())
            {
                if (peer.Closed || peer.LeavingArea || peer.PlayerLife == 0 || HeistTrip.WingAt(peer)?.WingIndex != plan.WingIndex)
                    continue;
                var pos = peer.Walk.Position(now);
                int dx = pos.X - at.X, dy = pos.Y - at.Y;
                if (dx * dx + dy * dy <= AuraCatalog.BaseRadius * AuraCatalog.BaseRadius)
                    GainTimedBuff(peer, ready.Buff, ready.Duration);
            }
        }
    }
}
