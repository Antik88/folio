using Folio.Data;

namespace Folio.Tests;

public class TrackerTests
{
    static readonly DateOnly Wed = new(2026, 12, 23);

    static Tracker T(TrackerConfig cfg, params (int daysAgo, int minutes)[] days) =>
        new(days.ToDictionary(x => Wed.AddDays(-x.daysAgo), x => x.minutes * 60.0), cfg, Wed);

    [Fact]
    public void Streak_needs_the_goal_and_today_is_still_open()
    {
        var goal = new TrackerConfig { DailyGoalMinutes = 20 };
        Assert.Equal(2, T(goal, (0, 5), (1, 20), (2, 30), (3, 10), (4, 60)).Streak);
        Assert.Equal(3, T(goal, (0, 25), (1, 20), (2, 30), (3, 10)).Streak);
        Assert.Equal(0, T(goal, (2, 30)).Streak);
        Assert.Equal(5, T(new TrackerConfig { DailyGoalMinutes = 0 }, (0, 1), (1, 1), (2, 1), (3, 1), (4, 1)).Streak);
        Assert.Equal(3, T(goal, (1, 20), (10, 20), (11, 20), (12, 20)).BestStreak);
    }

    [Fact]
    public void Week_and_calendar()
    {
        var t = T(new TrackerConfig { DailyGoalMinutes = 20 }, (0, 20), (2, 5), (3, 60));
        Assert.Equal(new DateOnly(2026, 12, 21), t.WeekStart(Wed));
        Assert.Equal(25 * 60, t.Between(t.WeekStart(Wed), Wed));
        Assert.Equal(new DateOnly(2026, 12, 20), T(new TrackerConfig { WeekStart = DayOfWeek.Sunday }).WeekStart(Wed));
        var cal = t.Calendar(2);
        Assert.Equal(8, cal.Count);
        Assert.Equal("Mon  · ░", cal[1]);
        Assert.Equal("Wed  · █", cal[3]);
        Assert.Equal("Thu  ·", cal[4]); // tomorrow is empty
        Assert.Equal("Sun  █", cal[7]);
    }
}
