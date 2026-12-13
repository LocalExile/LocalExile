using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    // maloney_smoke_bomb_01 emits 'hide' at 1413 ms of 2133. Follow the actual
    // swing so a flinch, kneel or interruption cannot leave Riker invisible.
    static Task Smoke(Player p, uint id, SpawnedMonster body, double now)
    {
        double duration = body.BusyUntil - body.SwingOrderedAt - p.LockstepActionTail;
        double elapsed = now - body.SwingOrderedAt;
        bool hide = body.Attack?.Effect == 1922 && body.SwingGeneration == body.ActionGeneration
            && !body.ScriptHeld && elapsed >= duration * (1413d / 2133) && elapsed < duration;
        return SetMonsterStateAsync(p, id, body, "hidden", hide ? 1 : 0);
    }

    internal sealed record Rage(bool Angry, double Ready, int Action = 0, double? Start = null, double Duration = 0);

    // ThaneEnrage and ThaneCalmDown change the stance of the same actor.
    // Alternate on the shared 13 s cadence (estimate). The .ao events apply and
    // clear wild_rage.epk during the cast. The .act changes gait after the clip.
    async Task AdvanceRage(Player p, Live live, SpawnedMonster body, double now)
    {
        uint id = live.Run.Member;
        var rage = live.Rage ??= new(false, now);
        if (rage.Start is double start)
        {
            if (unchecked(body.ActionGeneration - body.RecipientDeathInvalidations) != rage.Action)
            {
                await SetMonsterStateAsync(p, id, body, "angry", rage.Angry ? 1 : 0);
                live.Rage = new(rage.Angry, rage.Ready);
                Persist(p, live);
                return;
            }
            double elapsed = now - start;
            if (elapsed >= rage.Duration * (rage.Angry ? .522 : .661) / 1.5)
                await SetMonsterStateAsync(p, id, body, "angry", rage.Angry ? 0 : 1);
            if (elapsed < rage.Duration) return;
            await ActorStance(p, id, rage.Angry ? (byte)0 : (byte)2, "Jorgin");
            double scale = rage.Angry ? 435d / 653 : 653d / 435;
            body.Walk.SetSpeed(body.Walk.Speed * scale, now);
            body.WalkSpeedAtZeroFactor *= scale;
            live.Rage = new(!rage.Angry, rage.Ready);
        }
        else
        {
            if (now < rage.Ready || body.Asleep || !body.Aggro || now < body.BusyUntil || now < body.FlinchUntil
                || body.ClientSwingAt != null || body.ScriptHeld || !body.Hostile) return;
            double speed = MonsterActionFactor(body, now);
            if (speed <= 0) return;
            var skills = SkillsFor(p);
            int effect = skills.EffectRow(rage.Angry ? "ThaneCalmDown" : "ThaneEnrage");
            double duration = skills.CastTimeMs(effect) / 1000d / speed;
            double ready = now + skills.CooldownMs(effect, skills.MaxLevelAt(effect, body.Level)) / 1000d;
            body.Walk.StopAt(now);
            body.SwingGeneration = ++body.ActionGeneration;
            body.BusyUntil = now + duration;
            live.Rage = new(rage.Angry, ready, unchecked(body.ActionGeneration - body.RecipientDeathInvalidations), now, duration);
            await SendWorldRecord(p, id, InstanceProtocol.ActorAnimation(id, (float)duration,
                rage.Angry ? (byte)63 : (byte)65), rage.Angry ? "0x01d1 ThaneCalmDown" : "0x01d1 ThaneEnrage");
        }
        Persist(p, live);
    }
}
