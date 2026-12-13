using GameServer.Core;

namespace GameServer.Modules.Betrayal;

/// <summary>
/// The client tables a Betrayal mission reads, loaded once with the module (<see cref="LoadGameData"/>) and looked up by Id,
/// never by a row number.
/// </summary>
public static class BetrayalTables
{
    /// <summary>The map jobs as indexed by BetrayalJobs and the terrain-generation job mask.</summary>
    public enum Job { Unassigned = 0, Fortification = 1, Transportation = 2, Intervention = 3, Research = 4 }

    public const string LaboratoryFeature = "BetrayalLaboratory";

    /// <summary>A Syndicate member who leads a mission: the BetrayalTargets row (the board and the MakeChoice name it by
    /// row), its Id, its division (BetrayalJobsKey) and its monster (MonsterVarietiesKey).</summary>
    public sealed record Member(int Row, string Id, Job Job, ushort Variety)
    {
        public int Rank { get; init; }
        public int? WeaponClass { get; init; }
        public string? RewardRoom { get; init; }
        public bool OnInitialBoard { get; init; }
        public int[] Upgrades { get; init; } = [];
    }

    /// <summary>BetrayalDialogue cue categories (__col1).</summary>
    public const int CueStartFight = 0, CueReinforcementArrive = 1, CueDefeated = 5, CueInterrogated = 11;

    sealed record DialogueEntry(int? Job, int? PartnerRow, int[] Relationships, ushort NpcRow, ushort AudioRow);

    internal sealed record Upgrade(int Row, int Slot, int[] Mods, int? WeaponClass, int? Skill);
    internal static Upgrade[] Upgrades { get; private set; } = [];
    static int leagueRow = -1;
    static byte? assassinationRules;
    static IReadOnlyList<Member> members = [], targets = [], candidates = [];
    static IReadOnlyDictionary<int, int> lifeScaling = new Dictionary<int, int>();

    internal static int MoreLife(int level) => lifeScaling.GetValueOrDefault(level);
    static (ushort NpcRow, ushort AudioRow)? junArrivalFort, junArrivalCart, junArrivalIntervention, junGenericIntro,
        junChoicesCart, junChoicesLab, junChoicesIntervention, junInterrogate, lostConvoy, lostEvidence;
    static Dictionary<(int TargetRow, int Cue), DialogueEntry[]> dialogue = [];

    /// <summary>The CoreLeagues row of Betrayal, looked up by its Id (a bit of MapDisableLeagues).</summary>
    public static int LeagueRow => leagueRow;

    /// <summary>The Rulesets row JobAssassinationRules, the Intervention's (the 0x1f and the 0x2c9 name it).</summary>
    public static byte? AssassinationRules => assassinationRules;

    /// <summary>The BetrayalTargets with an assigned map division and a monster variety, in table order.</summary>
    public static IReadOnlyList<Member> Members => members;
    public static IReadOnlyList<Member> Targets => targets;
    public static IReadOnlyList<Member> Candidates => candidates;
    public static (ushort NpcRow, ushort AudioRow)? JunArrivalFortAudio => junArrivalFort;
    public static (ushort NpcRow, ushort AudioRow)? JunArrivalCartAudio => junArrivalCart;
    public static (ushort NpcRow, ushort AudioRow)? JunArrivalInterventionAudio => junArrivalIntervention;
    public static (ushort NpcRow, ushort AudioRow)? JunGenericIntroAudio => junGenericIntro;
    public static (ushort NpcRow, ushort AudioRow)? JunChoicesLabAudio => junChoicesLab;
    public static (ushort NpcRow, ushort AudioRow)? JunChoicesCartAudio => junChoicesCart;
    public static (ushort NpcRow, ushort AudioRow)? JunChoicesInterventionAudio => junChoicesIntervention;
    public static (ushort NpcRow, ushort AudioRow)? JunInterrogateAudio => junInterrogate;

    public static (ushort NpcRow, ushort AudioRow)? JunFailedCartAudio => lostConvoy;

    internal static (ushort NpcRow, ushort AudioRow)? FailureLine(Job job) => job switch
    {
        Job.Transportation => JunFailedCartAudio,
        Job.Research => lostEvidence,
        _ => null,
    };

    /// <summary>Reads the module's tables; called from the module's <c>Load</c>.</summary>
    public static void LoadGameData()
    {
        leagueRow = RowOf("CoreLeagues", "Betrayal");
        assassinationRules = RowOf("Rulesets", "JobAssassinationRules") is int rules and >= 0 and <= byte.MaxValue ? (byte)rules : null;
        targets = [.. ClientTables.TableOrEmpty("BetrayalTargets")
            .Where(r => r.Index > 0 && r.IntOrNull("MonsterVarietiesKey") is >= 0 and <= ushort.MaxValue)
            .Select(r => new Member(r.Index, r.TextOrNull("Id") ?? "", (Job)(r.IntOrNull("BetrayalJobsKey") ?? 0),
                (ushort)r.Int("MonsterVarietiesKey"))
                {
                    Rank = r.IntOrNull("BetrayalRanksKey") ?? 0,
                    WeaponClass = r.IntOrNull("ItemClasses"),
                    RewardRoom = r.TextOrNull("Safehouse_ARMFile"),
                    OnInitialBoard = r.IntOrNull("BetrayalJobsKey") is >= 0 and <= 4,
                })];
        members = [.. targets.Where(m => m.Job is >= Job.Fortification and <= Job.Research)];
        candidates = [.. targets.Where(m => m.OnInitialBoard)];
        // Mods without a primary stat can instead grant a daemon through MonsterMetadata.
        var mods = ClientTables.TableOrEmpty("Mods");
        var abilities = ClientTables.TableOrEmpty("GrantedEffects");
        var daemons = ClientTables.TableOrEmpty("MonsterVarieties")
            .Where(r => r.TextOrNull("Id")?.Contains("/BetrayalUpgrades/BetrayalDaemon", StringComparison.Ordinal) == true)
            .ToDictionary(r => r.Text("Id")!, r => r.Ints("GrantedEffectsKeys").Where(i =>
                abilities.Row(i)?.TextOrNull("Id") is "BetrayalModSummonUnholySentinel" or "BetrayalModSummonUnholyRelic"
                    or "BetrayalModUpgradeDevour" or "BetrayalUpgradeModPetrificationStatue"
                    or "MonsterDetonateDeadBetrayalUpgrade" or "BetrayalModUpgradeVinesExplode").Cast<int?>().FirstOrDefault());
        int? Skill(int row) => mods.Row(row)?.TextOrNull("MonsterMetadata") is { } path ? daemons.GetValueOrDefault(path) : null;
        Upgrades = [.. ClientTables.TableOrEmpty("BetrayalUpgrades")
            .Where(r => r.Index is > 0 and <= byte.MaxValue && r.IntOrNull("BetrayalUpgradeSlotsKey") is >= 0 and < 5)
            .Select(r =>
            {
                var rows = r.Ints("ModsKey");
                return new Upgrade(r.Index, r.Int("BetrayalUpgradeSlotsKey"), rows, r.IntOrNull("ItemClassesKey"),
                    rows.Length == 1 ? Skill(rows[0]) : null);
            })
            .Where(u => u.Skill != null || u.Mods.Length > 0 && u.Mods.All(row => mods.Row(row)?.IntOrNull("StatsKey1") is int primary
                && (MonsterModCatalog.Modelled.Contains((uint)primary + 1) || (uint)primary + 1 is
                    Stat.CannotBeKnockedBack or Stat.BaseAvoidChillPct or Stat.GlobalMaimOnHit
                    or Stat.AddEnduranceChargeOnSkillHitPct or Stat.AdditionalBlockPct
                    or Stat.LifeLeechFromPhysicalAttackDamagePermyriad or Stat.SpellsChanceToHinderOnHitPct
                    or Stat.UniqueGainOnslaughtWhenHitDurationMs or Stat.BaseChanceToStunPct
                    or Stat.MonsterReversePointBlankDamageMinusPctAtMinimumRange or Stat.KeystonePointBlank
                    or Stat.ActiveSkillAttackDamagePlusPctFinal or Stat.ActiveSkillElementalDamagePlusPctFinal
                    or Stat.ChanceToFortifyOnMeleeHitPlusPct or Stat.GainArcaneSurgeOnSpellHitByYouOrYourTotems)))];
        lifeScaling = ClientTables.TableOrEmpty("BetrayalTargetLifeScalingPerLevel")
            .Where(row => row.IntOrNull("Level") is > 0)
            .ToDictionary(row => row.Int("Level"), row => row.Int("MoreLife"));
        junArrivalFort = junArrivalCart = junArrivalIntervention = junGenericIntro = null;
        lostConvoy = lostEvidence = null;
        junChoicesCart = junChoicesLab = junChoicesIntervention = junInterrogate = null;
        foreach (var r in ClientTables.TableOrEmpty("NPCTextAudio"))
        {
            string? id = r.TextOrNull("Id");
            if (id is not ("JunOrtoiCloseToFort" or "JunOrtoiOnCompletionLab" or "JunOrtoiOnFailureLab" or "JunOrtoiOnFailureCart"
                or "JunOrtoiCloseToCart" or "JunOrtoiAssassinationOngoingArrival" or "JunOrtoiGenericMissionIntro"
                or "JunOrtoiOnCompletionCart" or "JunOrtoiAssassinationOverArrival" or "JunOrtoiIfRelease"))
                continue;
            int[] npcs = r.Ints("NPCs");
            if (npcs.Length == 0 || npcs[0] is < 0 or > ushort.MaxValue || r.Index is < 0 or > ushort.MaxValue) continue;
            var entry = ((ushort)npcs[0], (ushort)r.Index);
            switch (id)
            {
                case "JunOrtoiOnFailureLab": lostEvidence = entry; break;
                case "JunOrtoiOnFailureCart": lostConvoy = entry; break;
                case "JunOrtoiCloseToFort": junArrivalFort = entry; break;
                case "JunOrtoiOnCompletionLab": junChoicesLab = entry; break;
                case "JunOrtoiCloseToCart": junArrivalCart = entry; break;
                case "JunOrtoiAssassinationOngoingArrival": junArrivalIntervention = entry; break;
                case "JunOrtoiGenericMissionIntro": junGenericIntro = entry; break;
                case "JunOrtoiOnCompletionCart": junChoicesCart = entry; break;
                case "JunOrtoiAssassinationOverArrival": junChoicesIntervention = entry; break;
                case "JunOrtoiIfRelease": junInterrogate = entry; break;
            }
        }
        dialogue = LoadDialogue(junArrivalCart?.NpcRow ?? junGenericIntro?.NpcRow);
    }

    /// <summary>Picks a matching Syndicate member voice line from <c>BetrayalDialogue</c>, preferring partner- and
    /// job-specific lines when available.</summary>
    public static (ushort NpcRow, ushort AudioRow)? PickDialogue(int targetRow, int cue, Job job, int? partnerRow = null, Random? rng = null)
        => PickDialogue(targetRow, cue, job, partnerRow, null, rng);

    internal static (ushort NpcRow, ushort AudioRow)? PickDialogue(int targetRow, int cue, Job job, int? partnerRow,
        BetrayalBoard.Relationship? link, Random? rng)
    {
        if (!dialogue.TryGetValue((targetRow, cue), out var pool) || pool.Length == 0) return null;
        int jobId = (int)job;
        var filtered = pool.Where(d => (d.Job is null || d.Job == jobId)
            && (d.PartnerRow is null || d.PartnerRow == partnerRow)
            && (d.Relationships.Length == 0 || link is { } relation && d.Relationships.Contains((int)relation))).ToArray();
        if (filtered.Length == 0) return null;
        if (partnerRow is int pr)
        {
            var partnerMatches = filtered.Where(d => d.PartnerRow == pr).ToArray();
            if (partnerMatches.Length > 0) filtered = partnerMatches;
        }
        var jobMatches = filtered.Where(d => d.Job == jobId).ToArray();
        if (jobMatches.Length > 0) filtered = jobMatches;
        var related = filtered.Where(d => d.Relationships.Length != 0).ToArray();
        if (related.Length > 0) filtered = related;
        var pick = filtered[(rng ?? Random.Shared).Next(filtered.Length)];
        return (pick.NpcRow, pick.AudioRow);
    }

    static Dictionary<(int TargetRow, int Cue), DialogueEntry[]> LoadDialogue(ushort? junNpcRow)
    {
        var audioTable = ClientTables.TableOrEmpty("NPCTextAudio");
        var grouped = new Dictionary<(int TargetRow, int Cue), List<DialogueEntry>>();
        foreach (var r in ClientTables.TableOrEmpty("BetrayalDialogue"))
        {
            if (r.IntOrNull("Id") is not int targetRow || r.IntOrNull("__col1") is not int cue
                || cue is not (CueStartFight or CueReinforcementArrive or CueDefeated or CueInterrogated)
                || r.IntOrNull("NPCTextAudioKey") is not int audioRow || audioRow is < 0 or > ushort.MaxValue)
                continue;
            // For an arriving secondary the partner is the primary defender. Other cues
            // need their own context before we can select relationship-specific lines.
            int[] relationships = r.Has("Relationship") && !r.IsNull("Relationship") ? r.Ints("Relationship") : [];
            if (HasInts(r, "__col3") || (cue != CueReinforcementArrive && relationships.Length != 0)
                || r.IntOrNull("BetrayalUpgradesKey") is not null
                || HasInts(r, "__col10") || HasInts(r, "PossibleChoices"))
                continue;
            if (audioTable.Row(audioRow) is not { } audio) continue;
            int[] npcs = audio.Has("NPCs") && !audio.IsNull("NPCs") ? audio.Ints("NPCs") : [];
            if (npcs.Length == 0 || npcs[0] is < 0 or > ushort.MaxValue) continue;
            ushort npcRow = (ushort)npcs[0];
            if (junNpcRow is ushort jun && npcRow == jun) continue;
            var key = (targetRow, cue);
            if (!grouped.TryGetValue(key, out var list)) grouped[key] = list = [];
            list.Add(new DialogueEntry(r.IntOrNull("Job"), r.IntOrNull("BetrayalTargetsKey"), relationships, npcRow, (ushort)audioRow));
        }
        return grouped.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray());
    }

    static bool HasInts(ClientRow row, string column) => row.Has(column) && !row.IsNull(column) && row.Ints(column).Length > 0;

    /// <summary>The row of <paramref name="table"/> whose Id is <paramref name="id"/>, or −1.</summary>
    static int RowOf(string table, string id) =>
        ClientTables.TableOrEmpty(table).Where(r => r.TextOrNull("Id") == id).Select(r => r.Index).DefaultIfEmpty(-1).First();
}
