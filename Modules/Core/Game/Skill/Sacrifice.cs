using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

static partial class Game
{
    static uint SacrificeItemLifeLocked(Player caster, int effect, IReadOnlyDictionary<uint, int> stats, bool triggered = false)
    {
        if (!SkillsFor(caster).IsSpell(effect) || caster.PlayerLife <= 1) return 0;
        int percent = stats.GetValueOrDefault(Stat.SacrificePctLifeOnSpellSkill);
        uint sacrificed = (uint)Math.Min(caster.PlayerLife - 1, (long)caster.PlayerLife * Math.Max(0, percent) / 100);
        caster.PlayerLife -= sacrificed;
        int shieldPercent = triggered ? 0 : stats.GetValueOrDefault(Stat.SacrificePctMaximumLifeToGainAsEsOnSpellCast);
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
    public sealed class SacrificeUse
    {
        readonly Player caster;
        readonly ushort skill;
        readonly int effect;
        readonly uint gem;
        readonly bool triggered;
        readonly int epoch;
        readonly GameServer.Modding.IModuleLifetime? owner;
        int? added;
        readonly SupportedGem original;
        readonly (uint Host, int Socket, object Identity)[] sources;

        public SacrificeUse(Player caster, ushort skill, int effect, uint gem, bool triggered = false,
            SupportedGem? captured = null)
        {
            this.caster = caster;
            this.skill = skill;
            this.effect = effect;
            this.gem = gem;
            this.triggered = triggered;
            epoch = caster.ProjectileEpoch;
            owner = CombatLifetime;
            original = captured ?? SupportedSkill(caster, skill);
            sources = CaptureSources(caster, original);
        }

        static (uint, int, object)[] CaptureSources(Player player, SupportedGem supported)
        {
            // Current ignores sources when the skill has no source gem (item/passive grants).
            if (supported.SourceGem is null) return [];
            var sockets = supported.Supports
                .Select(s => s.Gem.Socket >= ImbuedSocketBase ? s.Gem.Socket - ImbuedSocketBase : s.Gem.Socket)
                .Where(s => s >= 0 && s < OffhandSocketBase)
                .ToHashSet();
            object? sourceId = PlayerInventories.GemIdentity(supported.SourceGem);
            return [.. ItemsOf(player).SocketedGemPlaces().Where(p => p.ItemId == supported.Host
                && (ReferenceEquals(PlayerInventories.GemIdentity(p.Gem), sourceId) || sockets.Contains(p.Socket)))
                .Select(p => (p.ItemId, p.Socket, PlayerInventories.GemIdentity(p.Gem)))];
        }

        bool OwnerCurrent => CurrentGameWork && ReferenceEquals(owner, CombatLifetime) && caster.ProjectileActive(epoch);
        internal bool Triggered => triggered;
        internal int CapturedAddedChaos => added.GetValueOrDefault();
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
