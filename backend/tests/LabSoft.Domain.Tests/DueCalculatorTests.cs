using LabSoft.Domain.Entities;

namespace LabSoft.Domain.Tests;

public sealed class DueCalculatorTests
{
    private static readonly LabSettings Settings = new()
    {
        OpenTime = new(9, 0), CloseTime = new(17, 0), WorkingDays = [1, 2, 3, 4, 5, 6],
        HourlyDefaultMin = 120, HourlyMaxExtensionMin = 60, DaysDefault = 7, DaysMax = 30
    };

    private static DateTime Utc(int day, int hour, int minute = 0) =>
        new(2026, 12, day, hour, minute, 0, DateTimeKind.Utc);

    [Fact]
    public void Rule1_UsesIstAndResolvesLabOrGlobalSettings()
    {
        var global = new LabSettings { OpenTime = new(8, 0), CloseTime = new(18, 0), WorkingDays = [1] };
        Assert.Same(global, DueCalculator.ResolveSettings(null, global));
        Assert.Same(Settings, DueCalculator.ResolveSettings(Settings, global));
        // Monday 09:00 IST is 03:30 UTC.
        Assert.Equal(Utc(7, 5, 30), DueCalculator.Compute(IssueType.Hourly, Utc(7, 3, 30), null, null, Settings).DueAt);
        Assert.Throws<DomainException>(() => DueCalculator.Compute(IssueType.Hourly, DateTime.SpecifyKind(Utc(7, 3, 30), DateTimeKind.Unspecified), null, null, Settings));
    }

    [Theory]
    [InlineData(6, 5, 0)]   // Sunday
    [InlineData(7, 3, 29)]  // 08:59 IST
    [InlineData(7, 11, 30)] // 17:00 IST
    [InlineData(7, 12, 0)]  // after closing
    public void Rule2_ClosedCounterBlocksBothHandoverTypes(int day, int hour, int minute)
    {
        foreach (var type in new[] { IssueType.Hourly, IssueType.Days })
            Assert.Equal(DueResultKind.LabClosed, DueCalculator.Compute(type, Utc(day, hour, minute), null, null, Settings).Kind);
    }

    [Fact]
    public void Rule3_HourlyDefaultsAndCapsAtSameDayClose()
    {
        Assert.Equal(Utc(7, 11, 30), DueCalculator.Compute(IssueType.Hourly, Utc(7, 11), null, null, Settings).DueAt);
        Assert.Equal(Utc(7, 11, 30), DueCalculator.Compute(IssueType.Hourly, Utc(7, 10), 720, null, Settings).DueAt);
        Assert.Throws<DomainException>(() => DueCalculator.Compute(IssueType.Hourly, Utc(7, 5), 0, null, Settings));
    }

    [Fact]
    public void Rule4_HourlyExtensionCapsAndRejectsNoOpOrExceededLimit()
    {
        Assert.Equal(Utc(7, 11, 30), DueCalculator.ExtendHourly(Utc(7, 11, 15), 30, 0, Settings).DueAt);
        Assert.Equal(DueResultKind.ExtensionNotPossible, DueCalculator.ExtendHourly(Utc(7, 11, 30), 10, 0, Settings).Kind);
        Assert.Throws<DomainException>(() => DueCalculator.ExtendHourly(Utc(7, 10), 31, 30, Settings));
    }

    [Fact]
    public void Rule5_DaysRollSundayToMondayCloseAndValidateDuration()
    {
        Assert.Equal(Utc(14, 11, 30), DueCalculator.Compute(IssueType.Days, Utc(12, 5), null, 1, Settings).DueAt);
        Assert.Equal(Utc(14, 11, 30), DueCalculator.Compute(IssueType.Days, Utc(7, 5), null, null, Settings).DueAt);
        Assert.Throws<DomainException>(() => DueCalculator.Compute(IssueType.Days, Utc(7, 5), null, 0, Settings));
        Assert.Throws<DomainException>(() => DueCalculator.Compute(IssueType.Days, Utc(7, 5), null, 31, Settings));
    }

    [Fact]
    public void Rule6_DaysExtensionRollsAndChecksMaximumBeforeRolling()
    {
        var settings = new LabSettings { WorkingDays = [1, 2, 3, 4, 5, 6], DaysMax = 2 };
        Assert.Equal(Utc(14, 11, 30), DueCalculator.ExtendDays(Utc(11, 5), Utc(12, 11, 30), 1, settings).DueAt);
        Assert.Throws<DomainException>(() => DueCalculator.ExtendDays(Utc(11, 5), Utc(12, 11, 30), 2, settings));
    }

    [Fact]
    public void Rule7_ChangingSettingsDoesNotChangeStoredDueDate()
    {
        var settings = new LabSettings();
        var issue = new Issue { DueAt = DueCalculator.Compute(IssueType.Hourly, Utc(7, 5), null, null, settings).DueAt };
        var originalDue = issue.DueAt;
        settings.CloseTime = new(12, 0);
        Assert.Equal(originalDue, issue.DueAt);
    }

    [Fact]
    public void InvalidWorkingDaysCannotCauseAnInfiniteRoll()
    {
        var settings = new LabSettings { WorkingDays = [] };
        Assert.Throws<DomainException>(() => DueCalculator.Compute(IssueType.Days, Utc(7, 5), null, 1, settings));
    }
}
