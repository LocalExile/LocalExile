using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

static partial class Game
{
    static uint SacrificeItemLifeLocked(Player caster, int effect, IReadOnlyDictionary<uint, int> stats)
    {
        if (!SkillsFor(caster).IsSpell(effect) || caster.PlayerLife <= 1) return 0;
        int percent = stats.GetValueOrDefault(Stat.SacrificePctLifeOnSpellSkill);
        uint sacrificed = (uint)Math.Min(caster.PlayerLife - 1, (long)caster.PlayerLife * Math.Max(0, percent) / 100);
        caster.PlayerLife -= sacrificed;
        int shieldPercent = stats.GetValueOrDefault(Stat.SacrificePctMaximumLifeToGainAsEsOnSpellCast);
        if (shieldPercent > 0 && caster.PlayerLife > 1)
        {
            uint forShield = (uint)Math.Min(caster.PlayerLife - 1, (long)caster.PlayerMaxLife * shieldPercent / 100);
            caster.PlayerLife -= forShield;
            caster.EnergyShield.Gain(forShield, EnergyShieldGainCeiling(caster, stats));
            sacrificed += forShield;
        }
        return sacrificed;
    }

    static uint SupportedLifeSacrifice(uint life, int percent) =>
        percent > 0 && life > 1 ? (uint)Math.Min((long)life - 1, (long)life * percent / 100) : 0;

    static int SacrificeSupportChaos(uint sacrificed, IReadOnlyDictionary<uint, int> stats) =>
        ActorScale.Saturate((long)sacrificed * stats.GetValueOrDefault(Stat.SupportSacrificeGainPctOfSacrificedLifeAsAddedChaosDamage) / 100);

    static int SacrificeTotemLifeLocked(ProjectileSession session, TotemState.Totem totem, IReadOnlyDictionary<uint, int> stats)
    {
        uint sacrificed = SupportedLifeSacrifice(totem.Life, stats.GetValueOrDefault(Stat.SupportSacrificeSacrificePctOfCurrentLife));
        if (sacrificed == 0) return 0;
        totem.Life -= sacrificed;
        session.World(totem.Id, InstanceProtocol.LifeUpdate(totem.Id, totem.Life));
        return SacrificeSupportChaos(sacrificed, stats);
    }

    // Owned by one original player cast, shared by its repeats/cascades; never created by a proxy executor.
    public sealed class SacrificeUse(Player caster, ushort skill, int effect, uint gem, bool triggered = false)
    {
        readonly int epoch = caster.ProjectileEpoch;
        readonly GameServer.Modding.IModuleLifetime? owner = CombatLifetime;
        readonly PlayerInventories inventory = ItemsOf(caster);
        readonly long gemLayout = ItemsOf(caster).GemLayout;
        int? added;
        readonly SupportedGem original = SupportedSkill(caster, skill);
        (uint Host, int Socket, object Identity)[]? sources;

        static (uint, int, object)[] CaptureSources(Player player, SupportedGem supported)
        {
            if (supported.SourceGem is null) return [];
            var sockets = supported.Supports.Select(s => s.Gem.Socket).Where(s => s >= 0).ToHashSet();
            object? sourceId = PlayerInventories.GemIdentity(supported.SourceGem);
            return [.. ItemsOf(player).SocketedGemPlaces().Where(p => p.ItemId == supported.Host
                && ((sourceId is not null && ReferenceEquals(PlayerInventories.GemIdentity(p.Gem), sourceId)) || sockets.Contains(p.Socket)))
                .Select(p => (p.ItemId, p.Socket, PlayerInventories.GemIdentity(p.Gem)))];
        }

        bool OwnerCurrent => CurrentGameWork && ReferenceEquals(owner, CombatLifetime) && caster.ProjectileActive(epoch);
        internal bool Triggered => triggered;
        internal int CapturedAddedChaos => added.GetValueOrDefault();
        internal bool Current
        {
            get
            {
                if (!OwnerCurrent) return false;
                // O(1) fast path when the player's socketed gem layout has not changed since cast start.
                var currentItems = ItemsOf(caster);
                if (!ReferenceEquals(currentItems, inventory) || currentItems.GemLayout != gemLayout)
                {
                    var captured = sources ??= CaptureSources(caster, original);
                    if (original.SourceGem is not null)
                    {
                        if (captured.Length == 0) return false;
                        var places = currentItems.SocketedGemPlaces();
                        for (int i = 0; i < captured.Length; i++)
                        {
                            var src = captured[i];
                            bool matched = false;
                            for (int j = 0; j < places.Count; j++)
                            {
                                var p = places[j];
                                if (p.ItemId == src.Host && p.Socket == src.Socket
                                    && ReferenceEquals(PlayerInventories.GemIdentity(p.Gem), src.Identity))
                                { matched = true; break; }
                            }
                            if (!matched) return false;
                        }
                    }
                    if (!SupportsCurrent()) return false;
                }
                bool hasGem = false;
                foreach (var g in GemSkillEffects(caster))
                    if (g.Id == skill && g.Effect == effect && g.Gem == gem) { hasGem = true; break; }
                return hasGem && GemSkillInstanceDisabled(caster, effect, skill, triggered: triggered) is null;
            }
        }

        bool SupportsCurrent()
        {
            var current = SupportedSkill(caster, skill);
            return original.Supports.All(s => current.Supports.Any(c => c.Gem.Socket == s.Gem.Socket
                && c.Gem.Effect == s.Gem.Effect));
        }

        internal int AddedChaos(Action? paid = null)
        {
            if (!Current) return 0;
            if (added is int captured) return captured;
            var stats = SupportedSkill(caster, skill).Stats;
            uint sacrificed = SkillsFor(caster).IsSpell(effect)
                ? SupportedLifeSacrifice(caster.PlayerLife, stats.GetValueOrDefault(Stat.SupportSacrificeSacrificePctOfCurrentLife)) : 0;
            if (sacrificed > 0 && !RandomRolls.Chance(PlayerStatValues(caster).GetValueOrDefault(Stat.SkipLifeSacrificeChancePct),
                100, AreaRng(caster)))
            {
                caster.PlayerLife -= sacrificed;
                paid?.Invoke();
            }
            added = SacrificeSupportChaos(sacrificed, stats);
            return added.Value;
        }
    }
}
