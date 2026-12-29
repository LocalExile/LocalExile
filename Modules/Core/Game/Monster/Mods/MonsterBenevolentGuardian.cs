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
            if (BenevolentGrants.TryGetValue(area, out var grants))
                EndBenevolentGrants(grants, grant => now >= grant.Until);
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
                    if (grants.Any(grant => ReferenceEquals(grant.Ally, ally))) continue;
                    ally.SetTemporaryStats(BenevolentStatsKey, BenevolentStats);
                    area.Buffs.Set(id, BuffRows.Spec(BenevolentAllyBuff, owner.ObjectId, BenevolentStats,
                        BenevolentDuration));
                    uint allyId = id, ownerId = owner.ObjectId;
                    var end = new StagedAttack(area, world =>
                    {
                        ally.RemoveTemporaryStats(BenevolentStatsKey);
                        world.Buffs.Clear(allyId, BenevolentAllyBuff, ownerId);
                    });
                    var grant = new BenevolentGrant(owner, ally, now + BenevolentDuration, end);
                    grants.Add(grant);
                    // The step only comes every 15 frames: end the stat when the buff runs out. The step's own
                    // expiry backs this delayed end up.
                    var held = grants;
                    MonsterAreaAfter(player, area, BenevolentDuration, () =>
                    {
                        lock (area.Monsters)
                            EndBenevolentGrants(held, other => ReferenceEquals(other, grant));
                        return Task.CompletedTask;
                    });
                }
            }
        }
    }

    static bool BenevolentCanPulse(SpawnedMonster owner) =>
        owner.Hostile && owner.Aggro && !owner.Dead && owner.Life > 0 && !owner.EntranceGrace
        && owner.OnNonLethalZero is null && owner.Effects[Stat.MonsterAlliesCannotTakeDamagePulseOwner] != 0;

    static void EndBenevolentGrants(List<BenevolentGrant> grants, Func<BenevolentGrant, bool> ended)
    {
        for (int i = grants.Count - 1; i >= 0; i--)
        {
            var grant = grants[i];
            if (!ended(grant)) continue;
            grants.RemoveAt(i);
            grant.End.Dispose();
        }
    }

    // A dead or retired monster, as the carrier or as the ally.
    static void ClearBenevolentGuardianLocked(GameArea area, SpawnedMonster m)
    {
        lock (area.Monsters)
            if (BenevolentGrants.TryGetValue(area, out var grants))
                EndBenevolentGrants(grants,
                    grant => ReferenceEquals(grant.Owner, m) || ReferenceEquals(grant.Ally, m));
    }
}
