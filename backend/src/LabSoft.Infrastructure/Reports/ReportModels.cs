using System.Globalization;

namespace LabSoft.Infrastructure.Reports;

/// <summary>Filters applied to a report and its exports.</summary>
public sealed record ReportFilters(
    Guid? DepartmentId = null,
    Guid? LabId = null,
    Guid? CourseId = null,
    Guid? ItemId = null,
    string? Category = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    string? Session = null,
    string? AcademicYear = null);

/// <summary>A report with ordered columns and rows.</summary>
public sealed record ReportResponse(
    string Type,
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows);

public readonly record struct ReportPeriod(DateTime? Start, DateTime End, bool Empty);

public static class AcademicSession
{
    public static readonly TimeZoneInfo Ist = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

    public static (DateTime Start, DateTime End) Range(string year, string term)
    {
        if (year.Length != 7 || year[4] != '-' ||
            !int.TryParse(year.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var first) ||
            !int.TryParse(year.AsSpan(5, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var second) ||
            first is < 1 or > 9998 || second != (first + 1) % 100)
            throw new ReportValidationException("invalid_session", "Academic year must be YYYY-YY.");

        var (start, end) = term switch
        {
            "Odd" => (new DateTime(first, 7, 1), new DateTime(first + 1, 1, 1)),
            "Even" => (new DateTime(first + 1, 1, 1), new DateTime(first + 1, 7, 1)),
            _ => throw new ReportValidationException("invalid_session", "Session must be Odd or Even.")
        };
        return (TimeZoneInfo.ConvertTimeToUtc(start, Ist), TimeZoneInfo.ConvertTimeToUtc(end, Ist));
    }

    public static ReportPeriod Period(ReportFilters filters, DateTime now)
    {
        var start = filters.From?.UtcDateTime;
        var end = filters.To?.UtcDateTime ?? now;
        if ((filters.Session is null) != (filters.AcademicYear is null))
            throw new ReportValidationException("invalid_session", "Session and academic year must be supplied together.");
        if (filters.Session is not null && filters.AcademicYear is not null)
        {
            var session = Range(filters.AcademicYear, filters.Session);
            start = start is null || session.Start > start ? session.Start : start;
            end = session.End < end ? session.End : end;
        }
        return new ReportPeriod(start, end, start >= end);
    }

    public static int Days(DateTime start, DateTime end)
    {
        var first = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(start, Ist));
        var last = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(end, Ist));
        return Math.Max(1, last.DayNumber - first.DayNumber + 1);
    }
}

public sealed class ReportValidationException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public static class ReportTypes
{
    public static readonly string[] All =
        ["stock-register", "item-ledger", "defaulters", "consumption", "incidents", "procurement"];

    public static void Validate(string type, ReportFilters filters)
    {
        if (!All.Contains(type, StringComparer.Ordinal))
            throw new ReportValidationException("unknown_report", "Unknown report type.");
        if (filters.CourseId.HasValue && type is "stock-register" or "item-ledger" or "procurement")
            throw new ReportValidationException("filter_not_supported", "This report does not support a course filter.");
        if (type == "item-ledger" && !filters.ItemId.HasValue)
            throw new ReportValidationException("item_required", "The item ledger requires an item id.");
        if (filters.From > filters.To)
            throw new ReportValidationException("invalid_period", "From must not be later than to.");
    }
}
