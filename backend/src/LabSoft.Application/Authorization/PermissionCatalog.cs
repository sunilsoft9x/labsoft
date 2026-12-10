using LabSoft.Domain;

namespace LabSoft.Application.Authorization;

public enum Perm
{
    DepartmentsManage,
    TransferApprove,
    LabsManage,
    StaffManage,
    SettingsEdit,
    PermissionsOverride,
    ItemsEdit,
    IssueHourly,
    IssueDaysRequest,
    IssueDaysApprove,
    ReturnProcess,
    IncidentReport,
    IncidentApprove,
    PoRequest,
    PoApprove,
    PoReceive,
    AuditStocktake,
    CostView,
    ReportsExport,
    HoldsManage
}

public enum PermissionMode
{
    None,
    View,
    Fallback,
    Full
}

public sealed record PermissionDecision(bool Allowed, bool IsFallback);

public static class PermissionCatalog
{
    private static readonly Perm[] DepartmentHeadFull =
    [
        Perm.LabsManage, Perm.StaffManage, Perm.TransferApprove, Perm.SettingsEdit,
        Perm.PermissionsOverride, Perm.CostView, Perm.ReportsExport, Perm.HoldsManage
    ];

    private static readonly Perm[] DepartmentHeadView =
    [
        Perm.ItemsEdit, Perm.IssueHourly, Perm.IssueDaysRequest, Perm.ReturnProcess,
        Perm.IncidentReport, Perm.PoRequest, Perm.PoReceive, Perm.AuditStocktake
    ];

    private static readonly Perm[] DepartmentHeadFallback =
    [
        Perm.IssueDaysApprove, Perm.IncidentApprove, Perm.PoApprove
    ];

    private static readonly Perm[] Instructor =
    [
        Perm.IssueHourly, Perm.IssueDaysRequest, Perm.ReturnProcess, Perm.IncidentReport,
        Perm.PoRequest, Perm.PoReceive, Perm.AuditStocktake, Perm.HoldsManage
    ];

    private static readonly Perm[] Attendant =
    [
        Perm.IssueHourly, Perm.ReturnProcess, Perm.IncidentReport, Perm.AuditStocktake
    ];

    private static readonly IReadOnlyDictionary<Perm, string> Keys = new Dictionary<Perm, string>
    {
        [Perm.DepartmentsManage] = "departments.manage",
        [Perm.TransferApprove] = "transfer.approve",
        [Perm.LabsManage] = "labs.manage",
        [Perm.StaffManage] = "staff.manage",
        [Perm.SettingsEdit] = "settings.edit",
        [Perm.PermissionsOverride] = "permissions.override",
        [Perm.ItemsEdit] = "items.edit",
        [Perm.IssueHourly] = "issue.hourly",
        [Perm.IssueDaysRequest] = "issue.days.request",
        [Perm.IssueDaysApprove] = "issue.days.approve",
        [Perm.ReturnProcess] = "return.process",
        [Perm.IncidentReport] = "incident.report",
        [Perm.IncidentApprove] = "incident.approve",
        [Perm.PoRequest] = "po.request",
        [Perm.PoApprove] = "po.approve",
        [Perm.PoReceive] = "po.receive",
        [Perm.AuditStocktake] = "audit.stocktake",
        [Perm.CostView] = "cost.view",
        [Perm.ReportsExport] = "reports.export",
        [Perm.HoldsManage] = "holds.manage"
    };

    public static IReadOnlyCollection<Perm> All => Keys.Keys.ToArray();

    public static string Key(this Perm permission) =>
        Keys.TryGetValue(permission, out var key)
            ? key
            : throw new ArgumentOutOfRangeException(nameof(permission), permission, "Unknown permission.");

    public static Perm ParseKey(string key) =>
        TryParseKey(key, out var permission)
            ? permission
            : throw new InvalidOperationException($"Unknown permission key '{key}' in the database.");

    public static bool TryParseKey(string key, out Perm permission)
    {
        foreach (var pair in Keys)
        {
            if (string.Equals(pair.Value, key, StringComparison.Ordinal))
            {
                permission = pair.Key;
                return true;
            }
        }

        permission = default;
        return false;
    }

    public static Dictionary<Perm, PermissionMode> CreateDefaults(
        bool isSuperAdmin,
        bool isDepartmentHead,
        LabRole? labRole)
    {
        var modes = Keys.Keys.ToDictionary(permission => permission, _ => PermissionMode.None);

        if (isSuperAdmin)
        {
            Add(modes, Keys.Keys, PermissionMode.Full);
        }

        if (isDepartmentHead)
        {
            Add(modes, DepartmentHeadFull, PermissionMode.Full);
            Add(modes, DepartmentHeadView, PermissionMode.View);
            Add(modes, DepartmentHeadFallback, PermissionMode.Fallback);
        }

        switch (labRole)
        {
            case LabRole.LabIncharge:
                Add(modes, Keys.Keys.Except([Perm.DepartmentsManage, Perm.LabsManage]), PermissionMode.Full);
                break;
            case LabRole.LabInstructor:
                Add(modes, Instructor, PermissionMode.Full);
                break;
            case LabRole.LabAttendant:
                Add(modes, Attendant, PermissionMode.Full);
                break;
            case null:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(labRole), labRole, "Unknown lab role.");
        }

        return modes;
    }

    public static bool IsGrantable(LabRole role, Perm permission) =>
        (role, permission) switch
        {
            (LabRole.LabInstructor, Perm.ItemsEdit or Perm.CostView or Perm.ReportsExport) => true,
            (LabRole.LabAttendant, Perm.ItemsEdit or Perm.PoReceive) => true,
            _ => false
        };

    public static void ApplyOverride(
        IDictionary<Perm, PermissionMode> permissions,
        LabRole? role,
        Perm permission,
        PermissionEffect effect)
    {
        if (effect == PermissionEffect.Deny)
        {
            permissions[permission] = PermissionMode.None;
            return;
        }

        if (role is null || !IsGrantable(role.Value, permission))
        {
            throw new InvalidOperationException(
                $"Permission '{permission.Key()}' cannot be granted to the assigned role.");
        }

        permissions[permission] = PermissionMode.Full;
    }

    private static void Add(
        IDictionary<Perm, PermissionMode> permissions,
        IEnumerable<Perm> additions,
        PermissionMode mode)
    {
        foreach (var permission in additions)
        {
            if (Rank(mode) > Rank(permissions[permission]))
            {
                permissions[permission] = mode;
            }
        }
    }

    private static int Rank(PermissionMode mode) => mode switch
    {
        PermissionMode.Full => 3,
        PermissionMode.Fallback => 2,
        PermissionMode.View => 1,
        _ => 0
    };
}
