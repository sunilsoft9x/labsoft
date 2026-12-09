using LabSoft.Domain.Entities;

namespace LabSoft.Domain;

public enum DueResultKind { Success, LabClosed, ExtensionNotPossible }

public readonly record struct DueResult(DueResultKind Kind, DateTime? DueAt)
{
    public static DueResult Success(DateTime dueAt) => new(DueResultKind.Success, dueAt);
}

public static class DueCalculator
{
    private static readonly TimeZoneInfo LabTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");

    public static LabSettings ResolveSettings(LabSettings? labSettings, LabSettings globalSettings) =>
        labSettings ?? globalSettings ?? throw new ArgumentNullException(nameof(globalSettings));

    public static DueResult Compute(
        IssueType type, DateTime issuedAt, int? durationMinutes, int? durationDays, LabSettings settings)
    {
        ValidateSettings(settings);
        var local = Local(issuedAt);
        if (!IsWorkingDay(DateOnly.FromDateTime(local), settings) ||
            TimeOnly.FromDateTime(local) < settings.OpenTime ||
            TimeOnly.FromDateTime(local) >= settings.CloseTime)
            return new(DueResultKind.LabClosed, null);

        if (type == IssueType.Hourly)
        {
            var minutes = durationMinutes ?? settings.HourlyDefaultMin;
            Positive(minutes);
            return DueResult.Success(Utc(Min(local.AddMinutes(minutes), Close(DateOnly.FromDateTime(local), settings))));
        }

        if (type == IssueType.Days)
        {
            var days = durationDays ?? settings.DaysDefault;
            ValidateDays(days, settings);
            return DueResult.Success(DaysDue(DateOnly.FromDateTime(local).AddDays(days), settings));
        }

        throw new DomainException("Unknown issue type.");
    }

    public static DueResult ExtendHourly(DateTime currentDue, int requestedMinutes, int previousExtensionMinutes, LabSettings settings)
    {
        ValidateSettings(settings);
        Positive(requestedMinutes);
        if (previousExtensionMinutes < 0 || (long)previousExtensionMinutes + requestedMinutes > settings.HourlyMaxExtensionMin)
            throw new DomainException("Hourly extension exceeds the permitted total.");
        var local = Local(currentDue);
        var due = Min(local.AddMinutes(requestedMinutes), Close(DateOnly.FromDateTime(local), settings));
        return due <= local
            ? new(DueResultKind.ExtensionNotPossible, null)
            : DueResult.Success(Utc(due));
    }

    public static DueResult ExtendDays(DateTime issuedAt, DateTime currentDue, int requestedDays, LabSettings settings)
    {
        ValidateSettings(settings);
        Positive(requestedDays);
        var issuedDate = DateOnly.FromDateTime(Local(issuedAt));
        var dueDate = DateOnly.FromDateTime(Local(currentDue));
        var nominalDate = dueDate.AddDays(requestedDays);
        if (dueDate < issuedDate || nominalDate.DayNumber - issuedDate.DayNumber > settings.DaysMax)
            throw new DomainException("Days extension exceeds the maximum loan length.");
        return DueResult.Success(DaysDue(nominalDate, settings));
    }

    private static DateTime DaysDue(DateOnly date, LabSettings settings)
    {
        while (!IsWorkingDay(date, settings)) date = date.AddDays(1);
        return Utc(Close(date, settings));
    }

    private static bool IsWorkingDay(DateOnly date, LabSettings settings) =>
        settings.WorkingDays.Contains(date.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)date.DayOfWeek);

    private static DateTime Close(DateOnly date, LabSettings settings) => date.ToDateTime(settings.CloseTime);
    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
    private static DateTime Utc(DateTime local) => TimeZoneInfo.ConvertTimeToUtc(local, LabTimeZone);

    private static DateTime Local(DateTime utc)
    {
        if (utc.Kind != DateTimeKind.Utc) throw new DomainException("Timestamp must be UTC.");
        return TimeZoneInfo.ConvertTimeFromUtc(utc, LabTimeZone);
    }

    private static void Positive(int value)
    {
        if (value <= 0) throw new DomainException("Duration must be positive.");
    }

    private static void ValidateDays(int days, LabSettings settings)
    {
        Positive(days);
        if (days > settings.DaysMax) throw new DomainException("Days duration exceeds the maximum.");
    }

    private static void ValidateSettings(LabSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.OpenTime >= settings.CloseTime || settings.WorkingDays is not { Length: > 0 } ||
            settings.WorkingDays.Any(day => day is < 1 or > 7))
            throw new DomainException("Invalid lab working hours or working days.");
    }
}
