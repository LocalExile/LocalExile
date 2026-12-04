// Earned recipient debuffs outlive their emitting reservation; no Game callback is retained.
public sealed class SpiderWebState
{
    public sealed record Web(uint Caster, double From, double Until, int Taken, int Resistance, int Damage);
    public readonly List<Web> Webs = new();
    public ushort PresentedBuff, HinderBuff, ShroudBuff;
    public int PresentedCount;
    public double PresentedUntil;
    public readonly Dictionary<uint, int> PresentedStats = new();
    public double ExpiryRate = 1;

    public int Count(double now, uint? caster = null)
    {
        int count = 0;
        for (int i = 0; i < Webs.Count; i++)
        {
            var w = Webs[i];
            if (w.From <= now && w.Until > now && (caster is null || w.Caster == caster)) count++;
        }
        return count;
    }

    public double Until(double now)
    {
        double max = 0;
        bool any = false;
        for (int i = 0; i < Webs.Count; i++)
        {
            var w = Webs[i];
            if (w.From <= now && w.Until > now && (!any || w.Until > max))
            {
                max = w.Until;
                any = true;
            }
        }
        return max;
    }

    public int Taken(double now)
    {
        int count = Webs.Count;
        if (count == 0) return 0;
        int max = 0;
        bool any = false;
        for (int i = 0; i < count; i++)
        {
            var w = Webs[i];
            if (w.From > now || w.Until <= now) continue;
            uint caster = w.Caster;
            bool seen = false;
            for (int k = 0; k < i; k++)
            {
                var prev = Webs[k];
                if (prev.Caster == caster && prev.From <= now && prev.Until > now) { seen = true; break; }
            }
            if (seen) continue;
            int sum = w.Taken;
            for (int j = i + 1; j < count; j++)
            {
                var next = Webs[j];
                if (next.Caster == caster && next.From <= now && next.Until > now) sum += next.Taken;
            }
            if (!any || sum > max) { max = sum; any = true; }
        }
        return max;
    }

    public int Resistance(double now)
    {
        int min = 0;
        bool any = false;
        for (int i = 0; i < Webs.Count; i++)
        {
            var w = Webs[i];
            if (w.From <= now && w.Until > now && (!any || w.Resistance < min))
            {
                min = w.Resistance;
                any = true;
            }
        }
        return min;
    }

    public int Damage(double now)
    {
        int min = 0;
        bool any = false;
        for (int i = 0; i < Webs.Count; i++)
        {
            var w = Webs[i];
            if (w.From <= now && w.Until > now && (!any || w.Damage < min))
            {
                min = w.Damage;
                any = true;
            }
        }
        return min;
    }

    public static Func<double, double, double, double, double>? UntilFormula;

    public static double ComputeUntil(double now, double seconds, double expiryRate)
    {
        double code = now + seconds / expiryRate;
        return UntilFormula is { } f ? f(now, seconds, expiryRate, code) : code;
    }

    public void Apply(uint caster, double now, double seconds, int maximum, int taken, int resistance, int damage)
    {
        Expire(now);
        if (maximum <= 0 || seconds <= 0) return;
        while (true)
        {
            int casterCount = 0, earliest = -1;
            double earliestUntil = 0;
            for (int i = 0; i < Webs.Count; i++)
            {
                var w = Webs[i];
                if (w.Caster != caster) continue;
                casterCount++;
                if (earliest < 0 || w.Until < earliestUntil)
                {
                    earliest = i;
                    earliestUntil = w.Until;
                }
            }
            if (casterCount < maximum) break;
            Webs.RemoveAt(earliest);
        }
        Webs.Add(new(caster, now, ComputeUntil(now, seconds, ExpiryRate), taken, resistance, damage));
    }

    public void Expire(double now)
    {
        int write = 0;
        for (int i = 0; i < Webs.Count; i++)
        {
            if (!(Webs[i].Until <= now))
            {
                if (write != i) Webs[write] = Webs[i];
                write++;
            }
        }
        if (write < Webs.Count) Webs.RemoveRange(write, Webs.Count - write);
    }
    public void SetExpiryRate(double now, double rate)
    {
        rate = Math.Max(.25, rate);
        if (rate == ExpiryRate) return;
        for (int i = 0; i < Webs.Count; i++)
            Webs[i] = Webs[i] with { Until = RecipientEffectTime.RetimedDeadline(Webs[i].Until, now, ExpiryRate, rate) };
        ExpiryRate = rate;
    }
}
