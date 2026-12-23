using System.Globalization;
using Folio.Data;
using Folio.Text;
using Lib = Folio.Data.Library;

namespace Folio.Browser;

/// <summary>The reading tracker as text, for the library window and for "folio --tracker".</summary>
public static class TrackerView
{
    public static Tracker Load(Lib lib, TrackerConfig cfg) => new(lib.DailySeconds(), cfg, DateOnly.FromDateTime(DateTime.Now));

    /// <summary>"12m/20m", or "12m" without a goal.</summary>
    public static string Today(Tracker t) =>
        (t.Today > 0 ? Fmt.Dur(t.Today) : "0m") + (t.GoalSeconds > 0 ? "/" + Fmt.Dur(t.GoalSeconds) : "");

    public static List<string> Lines(Lib lib, List<Book> books, TrackerConfig cfg)
    {
        var t = Load(lib, cfg);
        var today = DateOnly.FromDateTime(DateTime.Now);
        var lines = new List<string>
        {
            t.GoalSeconds > 0
                ? $"Today         {Fmt.Bar(Math.Min(1, t.Today / t.GoalSeconds), 20)} {Today(t)}{(t.Met(today) ? "  goal reached" : "")}"
                : $"Today         {Today(t)}",
            $"Streak        {t.Streak} day(s), best {t.BestStreak}",
            "",
            $"This week     {Fmt.Dur(t.Between(t.WeekStart(today), today))}",
            $"This month    {Fmt.Dur(t.Between(new(today.Year, today.Month, 1), today))}",
            $"This year     {Fmt.Dur(t.Between(new(today.Year, 1, 1), today))}",
        };
        int finished = books.Count(b => b.Status == Status.Finished && b.FinishedAt?.Year == today.Year);
        lines.Add($"Books in {today.Year} {finished} finished" + (cfg.YearlyGoalBooks > 0 ? $" of {cfg.YearlyGoalBooks}  {Fmt.Bar(finished / (double)cfg.YearlyGoalBooks, 12)}" : ""));
        lines.Add("");
        lines.AddRange(t.Calendar(cfg.CalendarWeeks));
        lines.Add(t.GoalSeconds > 0 ? "     · none   ░ ▒ ▓ part of the goal   █ goal reached" : "     · none   ░ ▒ ▓ █ more reading");

        lines.Add("");
        lines.Add("Last 14 days");
        var series = Enumerable.Range(-13, 14).Select(i => today.AddDays(i)).Select(d => (d, s: t.On(d))).ToList();
        double peak = Math.Max(1, series.Max(x => x.s));
        foreach (var (d, s) in series)
            lines.Add($"{d.ToString("ddd MMM dd", CultureInfo.InvariantCulture)}  {new string('█', (int)Math.Round(s / peak * 30)),-30}  {(s > 0 ? Fmt.Dur(s) : "")}".TrimEnd());

        lines.Add("");
        lines.Add("Library");
        lines.Add($"  {books.Count} books");
        lines.Add($"  {books.Count(b => b.Status == Status.Reading)} reading, {books.Count(b => b.Status == Status.Unread)} unread, {books.Count(b => b.Status == Status.Finished)} finished");
        lines.Add($"  {Fmt.Dur(books.Sum(b => b.TimeSpent))} read in total");
        var current = books.Where(b => b.Status == Status.Reading).OrderByDescending(b => b.LastRead ?? DateTime.MinValue).Take(10).ToList();
        if (current.Count == 0) return lines;
        lines.Add("");
        lines.Add("In progress");
        foreach (var b in current)
            lines.Add($"  {Fmt.Bar(b.Progress, 12)} {Fmt.Pct(b.Progress)}  {TextWidth.Fit(b.DisplayTitle, 40, pad: false)}{(b.EtaSeconds is { } e ? $"  ~{Fmt.Dur(e)} left" : "")}");
        return lines;
    }
}
