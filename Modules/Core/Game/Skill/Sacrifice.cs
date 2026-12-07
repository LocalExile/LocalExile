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
            caster.EnergyShield.Gain(forShield);
            sacrificed += forShield;
        }
        return sacrificed;
    }

    // Owned by one original player cast, shared by its repeats/cascades; never created by a proxy executor.
    public sealed class SacrificeUse(Player caster, ushort skill, int effect, uint gem, int lifePaid, bool triggered = false)
    {
        public SacrificeUse(Player caster, ushort skill, int effect, uint gem, bool triggered = false)
            : this(caster, skill, effect, gem, lifePaid: 0, triggered) { }

        readonly int epoch = caster.ProjectileEpoch;
        readonly GameServer.Modding.IModuleLifetime? owner = CombatLifetime;
        int? added;
        readonly SupportedGem original = SupportedSkill(caster, skill);
        readonly (uint Host, int Socket, object Identity)[] sources = CaptureSources(caster, skill);

        static (uint, int, object)[] CaptureSources(Player player, ushort skill)
        {
            var supported = SupportedSkill(player, skill);
            var sockets = supported.Supports.Select(s => s.Gem.Socket).Where(s => s >= 0).ToHashSet();
            object? sourceId = supported.SourceGem is not null ? PlayerInventories.GemIdentity(supported.SourceGem) : null;
            return [.. ItemsOf(player).SocketedGemPlaces().Where(p => p.ItemId == supported.Host
                && ((sourceId is not null && ReferenceEquals(PlayerInventories.GemIdentity(p.Gem), sourceId)) || sockets.Contains(p.Socket)))
                .Select(p => (p.ItemId, p.Socket, PlayerInventories.GemIdentity(p.Gem)))];
        }

        bool OwnerCurrent => CurrentGameWork && ReferenceEquals(owner, CombatLifetime) && caster.ProjectileActive(epoch);
        internal bool Triggered => triggered;
        internal int CapturedAddedChaos => added.GetValueOrDefault();
        internal int LifePaid { get; } = lifePaid;
        internal bool Current => OwnerCurrent
            && (original.SourceGem is null || sources.Length > 0 && sources.All(source =>
                ItemsOf(caster).SocketedGemPlaces().Any(p => p.ItemId == source.Host && p.Socket == source.Socket
                    && ReferenceEquals(PlayerInventories.GemIdentity(p.Gem), source.Identity))))
            && SupportsCurrent()
            && GemSkillEffects(caster).Any(g => g.Id == skill && g.Effect == effect && g.Gem == gem)
            && GemSkillInstanceDisabled(caster, effect, skill, triggered: triggered) is null;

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
            var supported = SupportedSkill(caster, skill);
            int Get(uint key) => supported.Stats.GetValueOrDefault(key);
            int percent = Get(Stat.SupportSacrificeSacrificePctOfCurrentLife);
            int sacrificed = SkillsFor(caster).IsSpell(effect) && percent > 0 && caster.PlayerLife > 1
                ? (int)Math.Min((long)caster.PlayerLife - 1, (long)caster.PlayerLife * percent / 100) : 0;
            if (sacrificed > 0 && !RandomRolls.Chance(PlayerStatValues(caster).GetValueOrDefault(Stat.SkipLifeSacrificeChancePct),
                100, AreaRng(caster)))
            {
                caster.PlayerLife -= (uint)sacrificed;
                paid?.Invoke();
            }
            added = (int)((long)sacrificed * Get(Stat.SupportSacrificeGainPctOfSacrificedLifeAsAddedChaosDamage) / 100);
            return added.Value;
        }
    }
}
