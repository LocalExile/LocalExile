/// <summary>What each skill contributed to a damage-over-time set's ticks, so one tick's reported total can be split among the
/// skills whose applications actually dealt it (the strongest ignite, every live poison stack). Weights are raw damage
/// (rate times seconds); they only matter relative to each other. Allocates only when a set tracks them.</summary>
public sealed class DamageShares
{
    readonly List<(string? Skill, double Weight)> shares = [];

    public bool Empty => shares.Count == 0;

    public void Add(string? skill, double weight)
    {
        if (!(weight > 0)) return;
        for (int i = 0; i < shares.Count; i++)
            if (shares[i].Skill == skill) { shares[i] = (skill, shares[i].Weight + weight); return; }
        shares.Add((skill, weight));
    }

    public void Clear() => shares.Clear();

    public void MoveTo(DamageShares target)
    {
        foreach (var (skill, weight) in shares) target.Add(skill, weight);
        shares.Clear();
    }

    /// <summary>Splits <paramref name="total"/> among the recorded skills in proportion to their weights, the parts summing
    /// to it exactly (the last takes the rounding remainder), and clears the record. A total with no record is one part
    /// of unknown skill (null).</summary>
    public void Take(int total, List<(string? Skill, int Damage)> parts)
    {
        parts.Clear();
        double sum = 0;
        foreach (var (_, weight) in shares) sum += weight;
        if (total <= 0) { shares.Clear(); return; }
        if (shares.Count == 0 || !(sum > 0)) { parts.Add((null, total)); shares.Clear(); return; }
        double acc = 0;
        int given = 0;
        for (int i = 0; i < shares.Count; i++)
        {
            acc += shares[i].Weight;
            int through = i == shares.Count - 1 ? total : (int)Math.Round(total * (acc / sum));
            int part = through - given;
            given = through;
            if (part > 0) parts.Add((shares[i].Skill, part));
        }
        shares.Clear();
    }
}
