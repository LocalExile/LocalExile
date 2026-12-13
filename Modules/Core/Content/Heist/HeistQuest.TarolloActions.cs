using GameServer.Core;

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    const int TarolloMelee = 420, MortarCast = 8197, FirstMortar = 4531, Leap = 10527,
        LeapSwing = 7218, LeapSmash = 7219, BloodSuck = 9713, Barrage = 9348,
        CorpseBlast = 9394, LeapImpact = 10442, AttackSlam = 7220, BloodSlash = 7221;

    // Use MonsterVarieties' order for the Actor. Geometry, GEAL, ground and mortar
    // payloads only execute on their parent events. Ordinary AI still chases and strikes.
    static MonsterKitSkill[] TarolloActions(Player p, MonsterCatalog.Variety type, byte level)
    {
        var actions = ScriptedKit(p, type, level, TarolloMelee);
        Strike(p, type, actions, enraged: false);
        return actions;
    }

    static void Strike(Player p, MonsterCatalog.Variety type, IList<MonsterKitSkill> kit, bool enraged)
    {
        if (kit is not [{ Effect: TarolloMelee } melee, ..]) return;
        var catalog = SkillsFor(p);
        var clip = enraged ? SkillAnimations.StanceClip(type.Id, "stance4", "Melee", 0)
            : catalog.MonsterContact(type.Id, "Melee", 0);
        int effect = enraged ? BloodSlash : AttackSlam;
        if (clip is not { ContactMs: int ms, ContactFraction: double fraction }
            || kit.FirstOrDefault(k => k.Effect == effect) is not { } child) return;
        kit[0] = melee with { Attack = melee.Attack with
        {
            Range = Geometry(catalog, effect).Int("__col6"), Seconds = clip.LengthMs / 1000d,
            Release = new(clip.Animation, fraction, clip.Point, false),
            ComboSteps = [new("contact", ms, fraction, effect, child.Attack, MonsterComboDispatch.TriggeredAction, clip.Point)],
        }};
    }
}
