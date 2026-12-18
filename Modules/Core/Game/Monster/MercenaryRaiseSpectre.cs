using GameServer.Core;
using GameServer.Core.World;
using static Game;
using static Program;

using GameServer.Core.Protocol.Instance;

public static partial class MonsterSkills
{
    const int MercenaryRaiseSpectre = 983;

    static readonly RuleTable<SpawnedMonster, List<SpawnedMonster>> MercenarySpectres = new();

    static bool MercenarySpectreCorpse(SpawnedMonster corpse, MonsterSkillUse use) =>
        corpse.Hostile && corpse.Dead && !corpse.CorpseConsumed && !corpse.Ailments.Shattered
        && corpse.Rarity != MonsterRarity.Unique && corpse.SummonerId is null
        && corpse.Effects[Stat.CannotBeUsedAsMinion] == 0
        && corpse.Variety is { Supported: true }
        && CorpseTypeAllowsUse(corpse, minionSkill: true,
            cannotUseSpectreCorpses: use.Stats.GetValueOrDefault(Stat.CannotUseSpectreCorpses) != 0);

    static bool CanRaiseMercenarySpectre(SpawnedMonster caster, MonsterSkillUse use, double now)
    {
        int limit = use.Stats.GetValueOrDefault(Stat.BaseNumberOfSpectresAllowed);
        if (limit <= 0) return false;
        if (!MercenarySpectres.TryGetValue(caster, out var spectres)) return true;
        spectres.RemoveAll(body => body.Dead || body.Life == 0 || body.ExpiresAt <= now);
        return spectres.Count < limit;
    }

    static async Task RaiseMercenarySpectre(Player player, uint id, SpawnedMonster caster, int action, uint corpseId,
        MonsterSkillUse use)
    {
        var area = player.Area;
        if (!area.Monsters.TryGetValue(corpseId, out var corpse) || !MercenarySpectreCorpse(corpse, use)
            || RaisedSpectreVariety(corpse.Variety!) is not { Supported: true } variety) return;
        int Get(uint stat) => use.Stats.GetValueOrDefault(stat);
        double duration = SkillDurationModifiers.Seconds(Get(Stat.SpectresHaveBaseDurationMs), key => caster.Effects[key], Get);
        if (duration <= 0) return;
        byte level = (byte)Math.Clamp(Get(Stat.RaisedSpectreLevel), 1, 100);
        int resistance = Get(Stat.MinionElementalResistancePct);
        var modifiers = MonsterModSet.None with
        {
            Effects = new MonsterModEffects(new Dictionary<uint, int>
            {
                [Stat.MonsterRarityDamagePlusPctFinal] = Get(Stat.ActiveSkillMinionDamagePlusPctFinal),
                [Stat.CriticalStrikeChancePlusPct] = Get(Stat.MinionCriticalStrikeChancePlusPct),
                [Stat.BaseMovementVelocityPlusPct] = Get(Stat.ActiveSkillMinionMovementVelocityPlusPctFinal),
                [Stat.BaseFireDamageResistancePct] = resistance,
                [Stat.BaseColdDamageResistancePct] = resistance,
                [Stat.BaseLightningDamageResistancePct] = resistance,
            }),
        };
        var summon = new SkillCatalog.MonsterSummonInfo(variety.Row, 1, 0, true, 0, 0)
            { DiesWithParent = true, DiesWhenParentDeleted = true };
        bool Current() => ReferenceEquals(player.Area, area) && MonsterActionCurrent(player, id, caster, action);
        var at = corpse.Walk.Position(AreaTime(player));
        await SpawnMonster(player, variety, level, MonsterRarity.Normal, at.X, at.Y,
            unrisen: false, extraMods: modifiers, ownedCurrent: Current, extraKit: BossKits.SummonKit(player, variety, level),
            ownedAdmission: () => Current() && CanRaiseMercenarySpectre(caster, use, AreaTime(player))
                && ReferenceEquals(area.Monsters.GetValueOrDefault(corpseId), corpse) && MercenarySpectreCorpse(corpse, use),
            owned: (childId, child) =>
            {
                RegisterMonsterSummonLocked(child, id, caster, summon);
                child.ExpiresAt = AreaTime(player) + duration;
                MercenarySpectres.GetValue(caster, _ => []).Add(child);
                corpse.CorpseConsumed = true;
                area.Monsters.Remove(corpseId);
                player.Instance.World.MonsterOrigins.TryRemove(corpseId, out _);
                SendAfter(player, 0, async () =>
                {
                    bool CurrentViewer(Player peer) => !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Area, area);
                    var viewer = CurrentViewer(player) ? player : Program.InGame.Keys.FirstOrDefault(CurrentViewer);
                    if (viewer is not null)
                        await SendWorldRemoval(viewer, corpseId, $"0x02bd corpse 0x{corpseId:x} raised as spectre by 0x{id:x}",
                            still: () => CurrentViewer(viewer) && !area.Monsters.ContainsKey(corpseId));
                });
            });
    }
}
