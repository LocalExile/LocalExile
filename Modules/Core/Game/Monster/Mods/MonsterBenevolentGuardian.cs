using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

// Benevolent (MonsterModBenevolentGuardian; stat monster_allies_cannot_take_damage_pulse_owner): the mod's daemon
// PulseAlliesTakeNoDamageDaemon casts NemesisAlliesCannotBeHarmedPulse (GrantedEffectsPerLevel 70141: 6 s cooldown),
// whose ExecuteGEAL row 109 (radius 50) gives damage_immune_while_owner_lives for 5 s to the allies without that stat.
// An ally holds one carrier's immunity at a time, and loses it when the carrier dies.
public static partial class Game
{
    internal const ushort BenevolentAllyBuff = 1848; // damage_immune_while_owner_lives (RemoveOnOwnerDeath)
    internal const double BenevolentRadius = 50.0, BenevolentCooldown = 6.0, BenevolentDuration = 5.0;
    const string BenevolentStatsKey = "monster_benevolent_immunity";
    internal static readonly IReadOnlyDictionary<uint, int> BenevolentStats =
        new Dictionary<uint, int> { [Stat.BaseCannotBeDamaged] = 1 };

    // Unload takes the immunity off: the tables empty with the module, and nothing would end the stat after that.
    sealed record BenevolentGrant(SpawnedMonster Owner, SpawnedMonster Ally, double Until, StagedAttack End);
    sealed class BenevolentPulse { public double Next; }

    static readonly RuleTable<GameArea, List<BenevolentGrant>> BenevolentGrants = new();
    static readonly RuleTable<SpawnedMonster, BenevolentPulse> BenevolentPulses = new();

    static void StepBenevolentGuardiansLocked(GameArea area, Player? player,
        IReadOnlyList<(uint Id, SpawnedMonster Monster)> living, double now)
    {
        // The grant lists are read and changed under lock (area.Monsters): here, at a death and at the delayed end.
        lock (area.Monsters)
        {
            // No lambda here or at a death: a captured argument is allocated on every call, carriers or not.
            if (BenevolentGrants.TryGetValue(area, out var grants))
                for (int i = grants.Count - 1; i >= 0; i--)
                    if (now >= grants[i].Until) EndBenevolentGrant(grants, i);
            for (int i = 0; i < living.Count; i++)
            {
                var owner = living[i].Monster;
                if (owner.Rarity == MonsterRarity.Normal || !BenevolentCanPulse(owner)) continue;
                var pulse = BenevolentPulses.GetOrCreateValue(owner);
                if (now < pulse.Next) continue;
                pulse.Next = now + BenevolentCooldown;
                var at = owner.Walk.Position(now);
                for (int j = 0; j < living.Count; j++)
                {
                    var (id, ally) = living[j];
                    if (ReferenceEquals(ally, owner) || !ally.Hostile || ally.Dead || ally.Life == 0
                        || ally.EntranceGrace || ally.OnNonLethalZero is not null
                        || ally.Effects[Stat.MonsterAlliesCannotTakeDamagePulseOwner] != 0) continue;
                    var to = ally.Walk.Position(now);
                    double dx = to.X - at.X, dy = to.Y - at.Y;
                    if (dx * dx + dy * dy > BenevolentRadius * BenevolentRadius) continue;
                    grants ??= BenevolentGrants.GetValue(area, static _ => []);
                    if (!HasBenevolentGrant(grants, ally))
                        GrantBenevolentLocked(area, player, grants, owner, id, ally, now);
                }
            }
        }
    }

    static bool HasBenevolentGrant(List<BenevolentGrant> grants, SpawnedMonster ally)
    {
        foreach (var grant in grants)
            if (ReferenceEquals(grant.Ally, ally)) return true;
        return false;
    }

    // Its own method, so that the closures below are only allocated for a grant that is made.
    static void GrantBenevolentLocked(GameArea area, Player? player, List<BenevolentGrant> grants,
        SpawnedMonster owner, uint allyId, SpawnedMonster ally, double now)
    {
        ally.SetTemporaryStats(BenevolentStatsKey, BenevolentStats);
        area.Buffs.Set(allyId, BuffRows.Spec(BenevolentAllyBuff, owner.ObjectId, BenevolentStats,
            BenevolentDuration));
        uint ownerId = owner.ObjectId;
        var end = new StagedAttack(area, world =>
        {
            ally.RemoveTemporaryStats(BenevolentStatsKey);
            world.Buffs.Clear(allyId, BenevolentAllyBuff, ownerId);
        });
        var grant = new BenevolentGrant(owner, ally, now + BenevolentDuration, end);
        grants.Add(grant);
        // The step only comes every 15 frames: end the stat when the buff runs out. The step's own expiry backs this
        // delayed end up.
        MonsterAreaAfter(player, area, BenevolentDuration, () =>
        {
            lock (area.Monsters)
            {
                int held = grants.IndexOf(grant);
                if (held >= 0) EndBenevolentGrant(grants, held);
            }
            return Task.CompletedTask;
        });
    }

    static bool BenevolentCanPulse(SpawnedMonster owner) =>
        owner.Hostile && owner.Aggro && !owner.Dead && owner.Life > 0 && !owner.EntranceGrace
        && owner.OnNonLethalZero is null && owner.Effects[Stat.MonsterAlliesCannotTakeDamagePulseOwner] != 0;

    static void EndBenevolentGrant(List<BenevolentGrant> grants, int index)
    {
        var grant = grants[index];
        grants.RemoveAt(index);
        grant.End.Dispose();
    }

    // A dead or retired monster, as the carrier or as the ally.
    static void ClearBenevolentGuardianLocked(GameArea area, SpawnedMonster m)
    {
        lock (area.Monsters)
            if (BenevolentGrants.TryGetValue(area, out var grants))
                for (int i = grants.Count - 1; i >= 0; i--)
                    if (ReferenceEquals(grants[i].Owner, m) || ReferenceEquals(grants[i].Ally, m))
                        EndBenevolentGrant(grants, i);
    }
}
