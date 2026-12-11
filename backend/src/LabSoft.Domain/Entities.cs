using System.Net;
using System.Text.Json;

namespace LabSoft.Domain.Entities;

public sealed class Department
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? HodEmail { get; set; }
    public decimal? WriteoffEscalationValue { get; set; }
    public DepartmentStatus Status { get; set; } = DepartmentStatus.Active;
    public DateTime? ArchivedAt { get; set; }
    public Guid? ArchivedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class Lab
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid DepartmentId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string ShortCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Location { get; set; } = string.Empty;
    public LabStatus Status { get; set; } = LabStatus.Active;
    public DateTime? ArchivedAt { get; set; }
    public Guid? ArchivedBy { get; set; }
    public Guid? MergedIntoLabId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class LabSettings
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid? LabId { get; set; }
    public int HourlyDefaultMin { get; set; } = 120;
    public int HourlyMaxExtensionMin { get; set; } = 60;
    public int DaysDefault { get; set; } = 7;
    public int DaysMax { get; set; } = 60;
    public TimeOnly OpenTime { get; set; } = new(9, 0);
    public TimeOnly CloseTime { get; set; } = new(17, 0);
    public int[] WorkingDays { get; set; } = [1, 2, 3, 4, 5, 6];
    public Guid? UpdatedBy { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class Course
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string CourseCode { get; set; } = string.Empty;
    public string CourseName { get; set; } = string.Empty;
    public string Vertical { get; set; } = string.Empty;
    public Guid DepartmentId { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class LabCourseMapping
{
    public Guid LabId { get; set; }
    public Guid CourseId { get; set; }
    public bool IsPrimary { get; set; }
}

public sealed class StaffUser
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Email { get; set; } = string.Empty;
    public string? GoogleSub { get; set; }
    public string FullName { get; set; } = string.Empty;
    public bool IsSuperAdmin { get; set; }
    /// <summary>University-wide Admin: may import staff and run a full student registry sync (Spec 3.2a).</summary>
    public bool IsAdmin { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class StaffDepartmentRole
{
    public Guid UserId { get; set; }
    public Guid DepartmentId { get; set; }
    public DepartmentRole Role { get; set; }
}

public sealed class StaffLabRole
{
    public Guid UserId { get; set; }
    public Guid LabId { get; set; }
    public LabRole Role { get; set; }
    public DateTime? AbsentUntil { get; set; }
}

public sealed class StaffPermissionOverride
{
    public Guid UserId { get; set; }
    public Guid LabId { get; set; }
    public string Permission { get; set; } = string.Empty;
    public PermissionEffect Effect { get; set; }
    public Guid SetBy { get; set; }
    public DateTime SetAt { get; set; }
}

public sealed class Student
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string RollNo { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? GoogleSub { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string Program { get; set; } = string.Empty;
    public string Batch { get; set; } = string.Empty;
    public int? Semester { get; set; }
    public string? Phone { get; set; }
    public JsonDocument NotifyPrefs { get; set; } = JsonDocument.Parse("{}");
    public bool IsActive { get; set; } = true;
    public DateTime? RegistrySyncedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class StudentHold
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid StudentId { get; set; }
    public Guid? LabId { get; set; }
    public StudentHoldReason Reason { get; set; }
    public Guid? SourceIssueId { get; set; }
    public string? Notes { get; set; }
    public Guid? PlacedBy { get; set; }
    public DateTime PlacedAt { get; set; }
    public Guid? ClearedBy { get; set; }
    public DateTime? ClearedAt { get; set; }
}

public sealed class Unit
{
    public string Code { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public bool AllowsFraction { get; set; }
}

public sealed class StorageLocation
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid LabId { get; set; }
    public StorageLocationLevel Level { get; set; }
    public Guid? ParentId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class Item
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid LabId { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Category { get; set; } = string.Empty;
    public ItemKind Kind { get; set; }
    public ItemTracking Tracking { get; set; }
    public string UnitCode { get; set; } = string.Empty;
    public Guid? LocationId { get; set; }
    public decimal TotalQty { get; set; }
    public decimal AvailableQty { get; set; }
    public decimal MinThreshold { get; set; }
    public decimal? MaxQtyPerStudent { get; set; }
    public decimal AverageUnitCost { get; set; }
    public string? BatchNo { get; set; }
    public DateOnly? ExpiryDate { get; set; }
    public DateTime? BelowThresholdSince { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class AssetUnit
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid ItemId { get; set; }
    public Guid LabId { get; set; }
    public string AssetTag { get; set; } = string.Empty;
    public string? SerialNo { get; set; }
    public AssetUnitStatus Status { get; set; } = AssetUnitStatus.Available;
    public DateOnly? AcquiredOn { get; set; }
    public decimal? AcquisitionCost { get; set; }
    public string? Notes { get; set; }
}

public sealed class PurchaseOrder
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid LabId { get; set; }
    public string PoNumber { get; set; } = string.Empty;
    public string VendorName { get; set; } = string.Empty;
    public PurchaseOrderStatus Status { get; set; }
    public Guid RequestedBy { get; set; }
    public Guid? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string? InvoiceNumber { get; set; }
    public DateOnly? InvoiceDate { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class PurchaseOrderLine
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid PoId { get; set; }
    public Guid ItemId { get; set; }
    public decimal QuantityOrdered { get; set; }
    public decimal QuantityReceived { get; set; }
    public decimal UnitCost { get; set; }
}

public sealed class Issue
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public long ReferenceNumber { get; set; }
    public Guid LabId { get; set; }
    public Guid DepartmentId { get; set; }
    public Guid StudentId { get; set; }
    public Guid? CourseId { get; set; }
    public IssueType IssueType { get; set; }
    public IssueStatus Status { get; set; }
    public IdentificationMethod? IdentificationMethod { get; set; }
    public Guid? RequestedBy { get; set; }
    public Guid? ApprovedBy { get; set; }
    public bool IsFallback { get; set; }
    public Guid? IssuedBy { get; set; }
    public DateTime? RequestedAt { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public DateTime? IssuedAt { get; set; }
    public DateTime? DueAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public int? DurationDays { get; set; }
    public Guid[] RequestEditorIds { get; set; } = [];
    public string? Purpose { get; set; }
    public string? ProjectGuideEmail { get; set; }
    public string? DecisionNotes { get; set; }
    public string? IdempotencyKey { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class IssueRequestLine
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid IssueId { get; set; }
    public Guid LabId { get; set; }
    public Guid ItemId { get; set; }
    public decimal QuantityRequested { get; set; }
}

public sealed class IssueLine
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid IssueId { get; set; }
    public Guid LabId { get; set; }
    public Guid ItemId { get; set; }
    public Guid? AssetUnitId { get; set; }
    public decimal QuantityIssued { get; set; }
    public decimal QuantityReturned { get; set; }
    public decimal QuantityConsumed { get; set; }
    public decimal QuantityIncident { get; set; }
    public IssueLineStatus LineStatus { get; set; } = IssueLineStatus.Open;
}

public sealed class Incident
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid LabId { get; set; }
    public Guid IssueLineId { get; set; }
    public IncidentType Type { get; set; }
    public decimal Quantity { get; set; }
    public string Notes { get; set; } = string.Empty;
    public IncidentStatus Status { get; set; } = IncidentStatus.Reported;
    public Guid ReportedBy { get; set; }
    public DateTime ReportedAt { get; set; }
    public Guid? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? DecisionNotes { get; set; }
}

public sealed class LabTransfer
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid FromLabId { get; set; }
    public Guid ToLabId { get; set; }
    public Guid FromItemId { get; set; }
    public Guid ToItemId { get; set; }
    public Guid? AssetUnitId { get; set; }
    public decimal Quantity { get; set; }
    public string Reason { get; set; } = string.Empty;
    public Guid PerformedBy { get; set; }
    public DateTime PerformedAt { get; set; }
}

public sealed class Stocktake
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid LabId { get; set; }
    public Guid? LocationId { get; set; }
    public StocktakeStatus Status { get; set; } = StocktakeStatus.Draft;
    public Guid CountedBy { get; set; }
    public DateTime CountedAt { get; set; }
    public Guid? AppliedBy { get; set; }
    public DateTime? AppliedAt { get; set; }
    public string? Reason { get; set; }
    public string? Notes { get; set; }
}

public sealed class StocktakeLine
{
    public Guid StocktakeId { get; set; }
    public Guid ItemId { get; set; }
    public decimal CountedQty { get; set; }
    public decimal ExpectedAvailable { get; set; }
    public long SnapshotSequence { get; set; }
    public Guid[] CountedAssetUnitIds { get; set; } = [];
    public Guid[] ExpectedAssetUnitIds { get; set; } = [];
}

public sealed class StockLedgerEntry
{
    public long Sequence { get; set; }
    public Guid LabId { get; set; }
    public Guid DepartmentId { get; set; }
    public Guid ItemId { get; set; }
    public Guid? AssetUnitId { get; set; }
    public StockAction Action { get; set; }
    public decimal DeltaTotal { get; set; }
    public decimal DeltaAvailable { get; set; }
    public decimal TotalAfter { get; set; }
    public decimal AvailableAfter { get; set; }
    public decimal? AvgCostAfter { get; set; }
    public string ReferenceType { get; set; } = string.Empty;
    public Guid ReferenceId { get; set; }
    public Guid? ActorId { get; set; }
    public IPAddress? ClientIp { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
    public byte[] PreviousHash { get; set; } = [];
    public byte[] RowHash { get; set; } = [];
}

public sealed class ReportExportJob
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid OwnerId { get; set; }
    public string ReportType { get; set; } = string.Empty;
    public string Format { get; set; } = string.Empty;
    public string FiltersJson { get; set; } = string.Empty;
    public Guid[] LabIds { get; set; } = [];
    public Guid[] CostLabIds { get; set; } = [];
    public string Status { get; set; } = "Pending";
    public DateTime CreatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public byte[]? FileContents { get; set; }
}

public sealed class AdminAuditLogEntry
{
    public long Sequence { get; set; }
    public Guid? ActorId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string Entity { get; set; } = string.Empty;
    public Guid? EntityId { get; set; }
    public JsonDocument? Before { get; set; }
    public JsonDocument? After { get; set; }
    public IPAddress? ClientIp { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class NotificationOutboxMessage
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string DedupeKey { get; set; } = string.Empty;
    public string Template { get; set; } = string.Empty;
    public string ToAddress { get; set; } = string.Empty;
    public string[] CcAddresses { get; set; } = [];
    public JsonDocument Payload { get; set; } = JsonDocument.Parse("{}");
    public NotificationStatus Status { get; set; } = NotificationStatus.Pending;
    public int Attempts { get; set; }
    public DateTime NextAttemptAt { get; set; }
    public DateTime? SentAt { get; set; }
    public string? LastError { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class RefreshToken
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public Guid FamilyId { get; set; }
    public byte[] TokenHash { get; set; } = [];
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public string? DeviceLabel { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class IdempotencyRecord
{
    public string Key { get; set; } = string.Empty;
    public Guid UserId { get; set; }
    public byte[] RequestHash { get; set; } = [];
    public int ResponseStatus { get; set; }
    public JsonDocument ResponseBody { get; set; } = JsonDocument.Parse("{}");
    public DateTime CreatedAt { get; set; }
}

public sealed class BackupDestinationStatus
{
    public string Destination { get; set; } = string.Empty;
    public bool LastAttemptOk { get; set; }
    public long LastAttemptSizeBytes { get; set; }
    public string? LastAttemptError { get; set; }
    public DateTime LastAttemptAt { get; set; }
    public string? LastSuccessFileName { get; set; }
    public long? LastSuccessSizeBytes { get; set; }
    public DateTime? LastSuccessAt { get; set; }
}
