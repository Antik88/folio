using System.Globalization;

namespace Folio.Data;

/// <summary>Goals, streaks and totals, computed from reading time per day.</summary>
public sealed class Tracker(IReadOnlyDictionary<DateOnly, double> days, TrackerConfig cfg, DateOnly today)
{
    public double GoalSeconds { get; } = Math.Max(0, cfg.DailyGoalMinutes) * 60.0;
    public double Today => On(today);
    public double On(DateOnly d) => days.GetValueOrDefault(d);

    /// <summary>A day counts for the streak when it reaches the goal (any reading, when there is no goal).</summary>
    public bool Met(DateOnly d) => On(d) > 0 && On(d) >= GoalSeconds;

    public DateOnly WeekStart(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek - (int)cfg.WeekStart + 7) % 7));

    public double Between(DateOnly from, DateOnly to) => days.Where(x => x.Key >= from && x.Key <= to).Sum(x => x.Value);

    /// <summary>Days in a row up to now. Today does not break the streak until it is over.</summary>
    public int Streak
    {
        get
        {
            int n = 0;
            for (var d = Met(today) ? today : today.AddDays(-1); Met(d); d = d.AddDays(-1)) n++;
            return n;
        }
    }

    public int BestStreak
    {
        get
        {
            int best = 0, run = 0;
            DateOnly prev = default;
            foreach (var d in days.Keys.Where(Met).Order())
            {
                run = run > 0 && d == prev.AddDays(1) ? run + 1 : 1;
                best = Math.Max(best, run);
                prev = d;
            }
            return best;
        }
    }

    /// <summary>One row per weekday, one column per week, darker = more reading.</summary>
    public List<string> Calendar(int weeks)
    {
        weeks = Math.Clamp(weeks, 1, 53);
        var first = WeekStart(today).AddDays(-7 * (weeks - 1));
        double full = GoalSeconds > 0 ? GoalSeconds : Math.Max(1, days.Values.DefaultIfEmpty(0).Max());

        var months = new char[weeks * 2 + 4];
        Array.Fill(months, ' ');
        int free = 0;
        for (int w = 0; w < weeks; w++)
        {
            var d = first.AddDays(7 * w);
            if ((w > 0 && d.Month == d.AddDays(-7).Month) || w * 2 < free) continue;
            d.ToString("MMM", CultureInfo.InvariantCulture).CopyTo(0, months, w * 2, 3);
            free = w * 2 + 4;
        }
        var lines = new List<string> { "     " + new string(months).TrimEnd() };
        for (int r = 0; r < 7; r++)
        {
            var row = Enumerable.Range(0, weeks).Select(w => first.AddDays(7 * w + r)).Select(d => d > today ? ' ' : Shade(On(d) / full));
            lines.Add(first.AddDays(r).ToString("ddd", CultureInfo.InvariantCulture) + "  " + string.Join(' ', row).TrimEnd());
        }
        return lines;
    }

    static char Shade(double part) => part <= 0 ? '·' : part < 0.34 ? '░' : part < 0.67 ? '▒' : part < 1 ? '▓' : '█';
}
