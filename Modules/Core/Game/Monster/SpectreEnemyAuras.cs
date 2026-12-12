public static partial class Game
{
    const int BloodDemonPrideEffect = 10687, DarkReaperAuraRadius = 60;
    const ushort DarkReaperRegenerationBuff = 2083;

    sealed class SpectreEnemyAura(Player owner, uint id, SpawnedMonster monster, GolemState.Golem? fighter, ushort row, int min, int max)
    {
        public Player Owner { get; set; } = owner;
        public GameArea Area { get; } = owner.Area;
        public uint Id { get; } = id;
        public SpawnedMonster Monster { get; } = monster;
        public GolemState.Golem? Fighter { get; } = fighter;
        public ushort Row { get; } = row;
        public int Min { get; } = min;
        public int Max { get; } = max;
        public readonly HashSet<uint> Recipients = [];
    }

    static readonly RuleTable<GolemState.Golem, SpectreEnemyAura> SpectreEnemyEmitters = new();
    static readonly RuleTable<SpawnedMonster, SpectreEnemyAura> AllyPrideEmitters = new();
    static readonly RuleTable<SpawnedMonster, Dictionary<SpectreEnemyAura, double>> SpectreEnemyRecipients = new();

    static bool TryReserveSpectrePrideLocked(Player player, GolemState.Golem fighter, (int X, int Y) at, double now)
    {
        if (fighter.Monster.Variety?.Row != 10204 || SpectreEnemyEmitters.TryGetValue(fighter, out _)
            || fighter.Abilities.FirstOrDefault(a => a.Effect == BloodDemonPrideEffect && GolemReady(fighter, a, now)) is not { } pride)
            return false;
        GolemReserveLocked(player, fighter, pride, 0, null, at, now);
        return true;
    }

    static bool ActivateSpectrePrideLocked(Player player, GolemState.Golem fighter, GolemState.Ability ability, double now)
    {
        if (fighter.Definition.Kind != "Spectre" || ability.Effect != BloodDemonPrideEffect) return false;
        int min = GolemStat(ability.Stats, Stat.PhysicalDamageAuraNearbyEnemiesPhysicalDamageTakenPlusPct);
        int max = GolemStat(ability.Stats, Stat.PhysicalDamageAuraNearbyEnemiesPhysicalDamageTakenPlusPctMax);
        int radius = Math.Max(0, AuraCatalog.BaseRadius + AuraCatalog.BaseRadius
            * GolemStat(ability.Stats, Stat.ActiveSkillAreaOfEffectRadiusPlusPctFinal) / 100);
        if (min > 0) PublishSpectreEnemyAura(player, fighter, AuraCatalog.PrideBuffRow, radius, min, Math.Max(min, max), now);
        return true;
    }

    static void SyncSpectreEnemyAuras(Player player, GolemState.Golem fighter, double now)
    {
        if (SpectreEnemyEmitters.TryGetValue(fighter, out var active))
        {
            if (!SpectreEnemyAuraActive(active) || InTown(player))
                ClearSpectreEnemyAura(player, fighter);
            return;
        }
        if (fighter.Monster.Variety?.Row is not (10244 or 10245)
            || player.PlayerLife == 0 || player.Closed || player.LeavingArea || InTown(player)
            || fighter.Monster.Dead || fighter.Monster.Life == 0 || !GolemCurrent(player, fighter))
            return;
        int reduction = fighter.Monster.Effects[Stat.LifeMasteryNearbyEnemyLifeRegenerationRatePlusPct];
        if (reduction < 0)
            PublishSpectreEnemyAura(player, fighter, DarkReaperRegenerationBuff, DarkReaperAuraRadius, reduction, reduction, now);
    }

    static void PublishSpectreEnemyAura(Player owner, GolemState.Golem source, ushort row, int radius, int min, int max, double now)
    {
        if (owner.Frames.Area is null || owner.PlayerLife == 0 || owner.Closed || owner.LeavingArea || InTown(owner)
            || source.Monster.Dead || source.Monster.Life == 0 || !GolemCurrent(owner, source)
            || SpectreEnemyEmitters.TryGetValue(source, out _)) return;
        var aura = new SpectreEnemyAura(owner, source.Id, source.Monster, source, row, min, max);
        SpectreEnemyEmitters.Add(source, aura);
        PublishEnemyAura(aura, radius, now);
    }

    // Instance allies have no player-owned golem. Keep the same hostile zone,
    // strongest-source rule and per-recipient ramp while the area's runner changes.
    public static void SyncAllyNpcPride(Player owner, uint id, SpawnedMonster monster, int radius, int min, int max, double now)
    {
        if (owner.Frames.Area is null || owner.Closed || owner.LeavingArea || InTown(owner)) return;
        if (AllyPrideEmitters.TryGetValue(monster, out var old))
        {
            if (old.Area == owner.Area && old.Id == id && old.Min == min && old.Max == max)
            {
                old.Owner = owner;
                if (SpectreEnemyAuraActive(old)) return;
            }
            AllyPrideEmitters.Remove(monster);
            ClearEnemyAura(owner, old);
        }
        if (min <= 0 || monster.Dead || monster.Life == 0 || monster.Hostile
            || owner.Area.Monsters.GetValueOrDefault(id) != monster) return;
        var aura = new SpectreEnemyAura(owner, id, monster, null, AuraCatalog.PrideBuffRow, min, Math.Max(min, max));
        AllyPrideEmitters.Add(monster, aura);
        PublishEnemyAura(aura, radius, now);
    }

    static void PublishEnemyAura(SpectreEnemyAura aura, int radius, double now)
    {
        var owner = aura.Owner;
        ushort row = aura.Row;
        int min = aura.Min, max = aura.Max;
        int areaPct = aura.Monster.Effects[Stat.BaseSkillAreaOfEffectPlusPct] + aura.Monster.Effects[Stat.BaseAuraAreaOfEffectPlusPct];
        radius = (int)Math.Round(radius * Math.Sqrt(Math.Max(0, 1 + areaPct / 100d)));
        if (row == AuraCatalog.PrideBuffRow)
            owner.Area.Buffs.Set(aura.Id, new(row, aura.Id, AuraSource: true));
        SyncZones(owner, aura.Id, ZoneKind.MinionEnemyAura, [(row, radius, aura.Monster.Walk.Position(now))],
            new(entity => aura.Area.Monsters.GetValueOrDefault(entity.Value) is { Dead: false, Life: > 0, Hostile: true } ? 0 : null, new(aura.Id), id =>
            {
                if (InZone(aura.Owner, aura.Id, ZoneKind.MinionEnemyAura, row, id.Value)
                    && aura.Area.Monsters.TryGetValue(id.Value, out var target) && SpectreEnemyAuraActive(aura))
                {
                    aura.Recipients.Add(id.Value);
                    SpectreEnemyRecipients.GetOrCreateValue(target).TryAdd(aura, AreaTime(aura.Owner));
                    aura.Area.Buffs.Set(id.Value, row == AuraCatalog.PrideBuffRow
                        ? new(row, aura.Id, List: [(uint)Math.Max(0, min), (uint)Math.Max(0, max)])
                        : new(row, aura.Id, Values: [unchecked((uint)min)]));
                }
                else ClearSpectreEnemyRecipient(aura, id.Value);
            }));
    }

    static void ClearSpectreEnemyRecipient(SpectreEnemyAura aura, uint id)
    {
        aura.Recipients.Remove(id);
        aura.Area.Buffs.Clear(id, aura.Row, aura.Id);
        if (aura.Area.Monsters.TryGetValue(id, out var target)
            && SpectreEnemyRecipients.TryGetValue(target, out var auras) && auras.Remove(aura) && auras.Count == 0)
            SpectreEnemyRecipients.Remove(target);
    }

    static void ClearSpectreEnemyAura(Player player, GolemState.Golem fighter)
    {
        if (!SpectreEnemyEmitters.TryGetValue(fighter, out var aura)) return;
        SpectreEnemyEmitters.Remove(fighter);
        ClearEnemyAura(player, aura);
    }

    static void ClearEnemyAura(Player player, SpectreEnemyAura aura)
    {
        foreach (uint target in aura.Recipients.ToArray()) ClearSpectreEnemyRecipient(aura, target);
        DropZones(player, aura.Id, ZoneKind.MinionEnemyAura);
        if (aura.Row == AuraCatalog.PrideBuffRow)
            aura.Area.Buffs.Clear(aura.Id, aura.Row, aura.Id, auraSource: true);
    }

    static void ClearSpectreSpecialAuras(Player player, GolemState.Golem fighter)
    {
        if (fighter.Definition.Kind != "Spectre") return;
        ClearSpectreEnemyAura(player, fighter);
        ClearSpectreOvercharge(fighter);
    }

    internal static void RetireSpectreSpecialAuras()
    {
        foreach (var aura in SpectreEnemyEmitters.Select(e => e.Value).Concat(AllyPrideEmitters.Select(e => e.Value)))
            InArea(aura.Area, () =>
            {
                foreach (uint target in aura.Recipients) aura.Area.Buffs.Clear(target, aura.Row, aura.Id);
                if (aura.Row == AuraCatalog.PrideBuffRow)
                    aura.Area.Buffs.Clear(aura.Id, aura.Row, aura.Id, auraSource: true);
            });
        foreach (var (area, emitters) in SharedMinionAuraEmitters)
            InArea(area, () =>
            {
                foreach (var (id, emitter) in emitters)
                    if (emitter.PublishedSpectreBuffs is { } buffs)
                        foreach (var (recipient, row) in buffs) area.Buffs.Clear(recipient, row, id);
            });
        RetireSpectreOvercharges(InArea);

        static void InArea(GameArea area, Action clear)
        {
            if (area.Driven && !area.Owned) area.Defer(_ => clear());
            else clear();
        }
    }

    static bool SpectreEnemyAuraActive(SpectreEnemyAura aura) =>
        !aura.Owner.Closed && !aura.Owner.LeavingArea && !aura.Monster.Dead && aura.Monster.Life > 0
        && (aura.Fighter is { } fighter ? aura.Owner.PlayerLife > 0 && GolemCurrent(aura.Owner, fighter)
            : aura.Owner.Area == aura.Area && aura.Area.Monsters.GetValueOrDefault(aura.Id) == aura.Monster);

    static double SpectrePrideTaken(SpawnedMonster monster, double now, double strongest)
    {
        if (!SpectreEnemyRecipients.TryGetValue(monster, out var auras)) return strongest;
        foreach (var (aura, entered) in auras)
            if (aura.Row == AuraCatalog.PrideBuffRow && SpectreEnemyAuraActive(aura))
                strongest = Math.Max(strongest, AuraCatalog.PridePhysicalMore(aura.Min, aura.Max,
                    (double.IsNaN(now) ? AreaTime(aura.Owner) : now) - entered));
        return strongest;
    }

    static int DarkReaperRegenerationTaken(SpawnedMonster monster, int strongest)
    {
        if (!SpectreEnemyRecipients.TryGetValue(monster, out var auras)) return strongest;
        foreach (var aura in auras.Keys)
            if (aura.Row == DarkReaperRegenerationBuff && SpectreEnemyAuraActive(aura))
                strongest = Math.Min(strongest, aura.Min);
        return strongest;
    }
}
