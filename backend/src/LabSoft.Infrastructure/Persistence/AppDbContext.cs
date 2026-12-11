using System.Linq.Expressions;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace LabSoft.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Lab> Labs => Set<Lab>();
    public DbSet<LabSettings> LabSettings => Set<LabSettings>();
    public DbSet<Course> Courses => Set<Course>();
    public DbSet<LabCourseMapping> LabCourseMappings => Set<LabCourseMapping>();
    public DbSet<StaffUser> StaffUsers => Set<StaffUser>();
    public DbSet<StaffDepartmentRole> StaffDepartmentRoles => Set<StaffDepartmentRole>();
    public DbSet<StaffLabRole> StaffLabRoles => Set<StaffLabRole>();
    public DbSet<StaffPermissionOverride> StaffPermissionOverrides => Set<StaffPermissionOverride>();
    public DbSet<Student> Students => Set<Student>();
    public DbSet<StudentHold> StudentHolds => Set<StudentHold>();
    public DbSet<Unit> Units => Set<Unit>();
    public DbSet<StorageLocation> StorageLocations => Set<StorageLocation>();
    public DbSet<Item> Items => Set<Item>();
    public DbSet<AssetUnit> AssetUnits => Set<AssetUnit>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();
    public DbSet<Issue> Issues => Set<Issue>();
    public DbSet<IssueRequestLine> IssueRequestLines => Set<IssueRequestLine>();
    public DbSet<IssueLine> IssueLines => Set<IssueLine>();
    public DbSet<Incident> Incidents => Set<Incident>();
    public DbSet<LabTransfer> LabTransfers => Set<LabTransfer>();
    public DbSet<Stocktake> Stocktakes => Set<Stocktake>();
    public DbSet<StocktakeLine> StocktakeLines => Set<StocktakeLine>();
    public DbSet<StockLedgerEntry> StockLedger => Set<StockLedgerEntry>();
    public DbSet<ReportExportJob> ReportExportJobs => Set<ReportExportJob>();
    public DbSet<AdminAuditLogEntry> AdminAuditLog => Set<AdminAuditLogEntry>();
    public DbSet<NotificationOutboxMessage> NotificationOutbox => Set<NotificationOutboxMessage>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<BackupDestinationStatus> BackupDestinationStatuses => Set<BackupDestinationStatus>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ConfigureOrganisation(modelBuilder);
        ConfigurePeople(modelBuilder);
        ConfigureInventory(modelBuilder);
        ConfigureTransactions(modelBuilder);
        ConfigureAuditAndSessions(modelBuilder);
    }

    private static void ConfigureOrganisation(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Department>(e =>
        {
            e.ToTable("departments", t =>
            {
                t.HasCheckConstraint("ck_departments_status", "status IN ('Active','Archived')");
                t.HasCheckConstraint("ck_departments_hod_email", "hod_email LIKE '%@chitkara.edu.in'");
            });
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.HasIndex(x => x.Code).IsUnique();
            e.Property(x => x.Status).HasConversion<string>().HasDefaultValue(DepartmentStatus.Active);
            e.Property(x => x.WriteoffEscalationValue).HasPrecision(14, 2);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");
        });

        modelBuilder.Entity<Lab>(e =>
        {
            e.ToTable("labs", t => t.HasCheckConstraint(
                "ck_labs_status", "status IN ('Active','Archived')"));
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.ShortCode).IsUnique();
            e.Property(x => x.Status).HasConversion<string>().HasDefaultValue(LabStatus.Active);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");
            ConfigureNoAction<Lab, Department, Guid>(e, x => x.DepartmentId);
            ConfigureNoAction<Lab, Lab, Guid?>(e, x => x.MergedIntoLabId);
        });

        modelBuilder.Entity<LabSettings>(e =>
        {
            e.ToTable("lab_settings", t =>
            {
                t.HasCheckConstraint(
                    "ck_lab_settings_hourly_default_min", "hourly_default_min BETWEEN 15 AND 720");
                t.HasCheckConstraint(
                    "ck_lab_settings_hourly_max_extension_min", "hourly_max_extension_min BETWEEN 0 AND 480");
                t.HasCheckConstraint("ck_lab_settings_days_default", "days_default BETWEEN 1 AND 180");
                t.HasCheckConstraint("ck_lab_settings_days_max", "days_max BETWEEN 1 AND 180");
                t.HasCheckConstraint("ck_lab_settings_days_order", "days_default <= days_max");
                t.HasCheckConstraint("ck_lab_settings_time_order", "open_time < close_time");
            });
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.HasIndex(x => x.LabId).IsUnique().AreNullsDistinct(false).HasDatabaseName("uq_lab_settings");
            e.Property(x => x.HourlyDefaultMin).HasDefaultValue(120);
            e.Property(x => x.HourlyMaxExtensionMin).HasDefaultValue(60);
            e.Property(x => x.DaysDefault).HasDefaultValue(7);
            e.Property(x => x.DaysMax).HasDefaultValue(60);
            e.Property(x => x.OpenTime).HasDefaultValue(new TimeOnly(9, 0));
            e.Property(x => x.CloseTime).HasDefaultValue(new TimeOnly(17, 0));
            e.Property(x => x.WorkingDays).HasColumnType("integer[]").HasDefaultValue(new[] { 1, 2, 3, 4, 5, 6 });
            e.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");
            ConfigureCascade<LabSettings, Lab, Guid?>(e, x => x.LabId);
        });

        modelBuilder.Entity<Course>(e =>
        {
            e.ToTable("courses");
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.HasIndex(x => x.CourseCode).IsUnique();
            e.Property(x => x.IsActive).HasDefaultValue(true);
            ConfigureNoAction<Course, Department, Guid>(e, x => x.DepartmentId);
        });

        modelBuilder.Entity<LabCourseMapping>(e =>
        {
            e.ToTable("lab_course_mappings");
            e.HasKey(x => new { x.LabId, x.CourseId });
            e.Property(x => x.IsPrimary).HasDefaultValue(false);
            ConfigureCascade<LabCourseMapping, Lab, Guid>(e, x => x.LabId);
            ConfigureCascade<LabCourseMapping, Course, Guid>(e, x => x.CourseId);
        });
    }

    private static void ConfigurePeople(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<StaffUser>(e =>
        {
            e.ToTable("staff_users", t => t.HasCheckConstraint(
                "ck_staff_users_email", "email LIKE '%@chitkara.edu.in'"));
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.HasIndex(x => x.Email).IsUnique();
            e.HasIndex(x => x.GoogleSub).IsUnique();
            e.Property(x => x.IsSuperAdmin).HasDefaultValue(false);
            e.Property(x => x.IsAdmin).HasDefaultValue(false);
            e.Property(x => x.IsActive).HasDefaultValue(true);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");
        });

        modelBuilder.Entity<StaffDepartmentRole>(e =>
        {
            e.ToTable("staff_department_roles", t => t.HasCheckConstraint(
                "ck_staff_department_roles_role", "role IN ('DepartmentHead')"));
            e.HasKey(x => new { x.UserId, x.DepartmentId });
            e.Property(x => x.Role).HasConversion<string>();
            ConfigureCascade<StaffDepartmentRole, StaffUser, Guid>(e, x => x.UserId);
            ConfigureCascade<StaffDepartmentRole, Department, Guid>(e, x => x.DepartmentId);
        });

        modelBuilder.Entity<StaffLabRole>(e =>
        {
            e.ToTable("staff_lab_roles", t => t.HasCheckConstraint(
                "ck_staff_lab_roles_role", "role IN ('LabIncharge','LabInstructor','LabAttendant')"));
            e.HasKey(x => new { x.UserId, x.LabId });
            e.Property(x => x.Role).HasConversion<string>();
            e.Property(x => x.AbsentUntil);
            ConfigureCascade<StaffLabRole, StaffUser, Guid>(e, x => x.UserId);
            ConfigureCascade<StaffLabRole, Lab, Guid>(e, x => x.LabId);
        });

        modelBuilder.Entity<StaffPermissionOverride>(e =>
        {
            e.ToTable("staff_permission_overrides", t => t.HasCheckConstraint(
                "ck_staff_permission_overrides_effect", "effect IN ('grant','deny')"));
            e.HasKey(x => new { x.UserId, x.LabId, x.Permission });
            e.Property(x => x.Effect).HasConversion(
                new ValueConverter<PermissionEffect, string>(
                    value => value == PermissionEffect.Grant ? "grant" : "deny",
                    value => value == "grant" ? PermissionEffect.Grant : PermissionEffect.Deny));
            e.Property(x => x.SetAt).HasDefaultValueSql("now()");
            e.HasOne<StaffLabRole>().WithMany()
                .HasForeignKey(x => new { x.UserId, x.LabId })
                .OnDelete(DeleteBehavior.Cascade);
            ConfigureNoAction<StaffPermissionOverride, StaffUser, Guid>(e, x => x.SetBy);
        });

        modelBuilder.Entity<Student>(e =>
        {
            e.ToTable("students", t =>
            {
                t.HasCheckConstraint("ck_students_roll_no", "roll_no ~ '^[0-9]{10}$'");
                t.HasCheckConstraint("ck_students_email", "email LIKE '%@chitkara.edu.in'");
                t.HasCheckConstraint("ck_students_semester", "semester BETWEEN 1 AND 12");
                t.HasCheckConstraint("ck_students_phone", "phone ~ '^\\+[1-9][0-9]{7,14}$'");
            });
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.HasIndex(x => x.RollNo).IsUnique();
            e.HasIndex(x => x.Email).IsUnique();
            e.HasIndex(x => x.GoogleSub).IsUnique();
            e.Property(x => x.NotifyPrefs).HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
            e.Property(x => x.IsActive).HasDefaultValue(true);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");
        });

        modelBuilder.Entity<StudentHold>(e =>
        {
            e.ToTable("student_holds", t => t.HasCheckConstraint(
                "ck_student_holds_reason", "reason IN ('Overdue','Damage','Manual')"));
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.Property(x => x.Reason).HasConversion<string>();
            e.Property(x => x.PlacedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => x.StudentId)
                .HasDatabaseName("ix_holds_active")
                .HasFilter("cleared_at IS NULL");
            ConfigureNoAction<StudentHold, Student, Guid>(e, x => x.StudentId);
            ConfigureNoAction<StudentHold, Lab, Guid?>(e, x => x.LabId);
        });
    }

    private static void ConfigureInventory(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Unit>(e =>
        {
            e.ToTable("units");
            e.HasKey(x => x.Code);
        });

        modelBuilder.Entity<StorageLocation>(e =>
        {
            e.ToTable("storage_locations", t =>
            {
                t.HasCheckConstraint(
                    "ck_storage_locations_level", "level IN ('Almirah','Shelf','Box')");
                t.HasCheckConstraint(
                    "ck_storage_locations_parent", "(level = 'Almirah') = (parent_id IS NULL)");
            });
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.HasIndex(x => x.Code).IsUnique();
            e.Property(x => x.Level).HasConversion<string>();
            e.Property(x => x.IsActive).HasDefaultValue(true);
            ConfigureNoAction<StorageLocation, Lab, Guid>(e, x => x.LabId);
            ConfigureNoAction<StorageLocation, StorageLocation, Guid?>(e, x => x.ParentId);
        });

        modelBuilder.Entity<Item>(e =>
        {
            e.ToTable("items", t =>
            {
                t.HasCheckConstraint("ck_items_min_threshold", "min_threshold >= 0");
                t.HasCheckConstraint("ck_items_max_qty_per_student", "max_qty_per_student > 0");
                t.HasCheckConstraint("ck_items_avg_unit_cost", "avg_unit_cost >= 0");
                t.HasCheckConstraint("ck_qty", "available_qty >= 0 AND available_qty <= total_qty");
                t.HasCheckConstraint(
                    "ck_serialised", "tracking = 'Bulk' OR (kind = 'Returnable' AND unit_code = 'pcs')");
                t.HasCheckConstraint(
                    "ck_items_kind", "kind IN ('Consumable','Returnable')");
                t.HasCheckConstraint(
                    "ck_items_tracking", "tracking IN ('Bulk','Serialised')");
            });
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.HasIndex(x => new { x.LabId, x.Sku }).IsUnique().HasDatabaseName("uq_item_sku");
            e.Property(x => x.Kind).HasConversion<string>();
            e.Property(x => x.Tracking).HasConversion<string>();
            e.Property(x => x.AverageUnitCost).HasColumnName("avg_unit_cost").HasPrecision(14, 4);
            e.Property(x => x.TotalQty).HasPrecision(12, 3);
            e.Property(x => x.AvailableQty).HasPrecision(12, 3);
            e.Property(x => x.MinThreshold).HasPrecision(12, 3);
            e.Property(x => x.MaxQtyPerStudent).HasPrecision(12, 3);
            e.Property(x => x.TotalQty).HasDefaultValue(0m);
            e.Property(x => x.AvailableQty).HasDefaultValue(0m);
            e.Property(x => x.MinThreshold).HasDefaultValue(0m);
            e.Property(x => x.AverageUnitCost).HasDefaultValue(0m);
            e.Property(x => x.IsActive).HasDefaultValue(true);
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");
            ConfigureNoAction<Item, Lab, Guid>(e, x => x.LabId);
            ConfigureNoAction<Item, Unit, string>(e, x => x.UnitCode);
            ConfigureNoAction<Item, StorageLocation, Guid?>(e, x => x.LocationId);
        });

        modelBuilder.Entity<AssetUnit>(e =>
        {
            e.ToTable("asset_units", t => t.HasCheckConstraint(
                "ck_asset_units_status", "status IN ('Available','Issued','UnderRepair','WrittenOff')"));
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.HasIndex(x => x.AssetTag).IsUnique();
            e.Property(x => x.Status).HasConversion<string>().HasDefaultValue(AssetUnitStatus.Available);
            e.Property(x => x.AcquisitionCost).HasPrecision(14, 2);
            ConfigureNoAction<AssetUnit, Item, Guid>(e, x => x.ItemId);
            ConfigureNoAction<AssetUnit, Lab, Guid>(e, x => x.LabId);
        });
    }

    private static void ConfigureTransactions(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PurchaseOrder>(e =>
        {
            e.ToTable("purchase_orders", t =>
            {
                t.HasCheckConstraint(
                    "ck_purchase_orders_status",
                    "status IN ('Draft','Requested','Approved','PartiallyReceived','Received','Cancelled')");
                t.HasCheckConstraint(
                    "ck_purchase_orders_approver", "approved_by IS NULL OR approved_by <> requested_by");
            });
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.HasIndex(x => x.PoNumber).IsUnique();
            e.Property(x => x.Status).HasConversion<string>();
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            ConfigureNoAction<PurchaseOrder, Lab, Guid>(e, x => x.LabId);
            ConfigureNoAction<PurchaseOrder, StaffUser, Guid>(e, x => x.RequestedBy);
            ConfigureNoAction<PurchaseOrder, StaffUser, Guid?>(e, x => x.ApprovedBy);
        });

        modelBuilder.Entity<PurchaseOrderLine>(e =>
        {
            e.ToTable("purchase_order_lines", t =>
            {
                t.HasCheckConstraint("ck_purchase_order_lines_qty_ordered", "qty_ordered > 0");
                t.HasCheckConstraint(
                    "ck_purchase_order_lines_qty_received", "qty_received >= 0 AND qty_received <= qty_ordered");
                t.HasCheckConstraint("ck_purchase_order_lines_unit_cost", "unit_cost >= 0");
            });
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.Property(x => x.QuantityOrdered).HasColumnName("qty_ordered").HasPrecision(12, 3);
            e.Property(x => x.QuantityReceived).HasColumnName("qty_received").HasPrecision(12, 3).HasDefaultValue(0m);
            e.Property(x => x.UnitCost).HasPrecision(14, 4);
            ConfigureCascade<PurchaseOrderLine, PurchaseOrder, Guid>(e, x => x.PoId);
            ConfigureNoAction<PurchaseOrderLine, Item, Guid>(e, x => x.ItemId);
        });

        modelBuilder.Entity<Issue>(e =>
        {
            e.ToTable("issues", t =>
            {
                t.HasCheckConstraint("ck_issues_issue_type", "issue_type IN ('Hourly','Days')");
                t.HasCheckConstraint(
                    "ck_issues_status",
                    "status IN ('Requested','Approved','Rejected','Cancelled','Issued','PartiallyReturned','Closed')");
                t.HasCheckConstraint(
                    "ck_issues_identification_method",
                    "identification_method IN ('IdCardScan','RollNoTyped')");
                t.HasCheckConstraint(
                    "ck_issues_days_status",
                    "issue_type = 'Days' OR status NOT IN ('Requested','Approved','Rejected')");
                t.HasCheckConstraint(
                    "ck_issues_approver", "approved_by IS NULL OR approved_by <> requested_by");
                t.HasCheckConstraint(
                    "ck_issues_issued_due",
                    "status NOT IN ('Issued','PartiallyReturned','Closed') OR (issued_at IS NOT NULL AND due_at > issued_at)");
            });
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.Property(x => x.ReferenceNumber).HasColumnName("ref_no").UseIdentityAlwaysColumn();
            e.HasIndex(x => x.ReferenceNumber).IsUnique();
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
            e.HasIndex(x => new { x.LabId, x.DueAt })
                .HasDatabaseName("ix_issues_open")
                .HasFilter("status IN ('Issued','PartiallyReturned')");
            e.HasIndex(x => new { x.StudentId, x.Status }).HasDatabaseName("ix_issues_student");
            e.Property(x => x.IssueType).HasConversion<string>();
            e.Property(x => x.Status).HasConversion<string>();
            e.Property(x => x.IdentificationMethod).HasConversion<string>();
            e.Property(x => x.IsFallback).HasDefaultValue(false);
            e.Property(x => x.RequestEditorIds).HasDefaultValueSql("'{}'::uuid[]");
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.Property(x => x.UpdatedAt).HasDefaultValueSql("now()");
            ConfigureNoAction<Issue, Lab, Guid>(e, x => x.LabId);
            ConfigureNoAction<Issue, Department, Guid>(e, x => x.DepartmentId);
            ConfigureNoAction<Issue, Student, Guid>(e, x => x.StudentId);
            ConfigureNoAction<Issue, Course, Guid?>(e, x => x.CourseId);
            ConfigureNoAction<Issue, StaffUser, Guid?>(e, x => x.RequestedBy);
            ConfigureNoAction<Issue, StaffUser, Guid?>(e, x => x.ApprovedBy);
            ConfigureNoAction<Issue, StaffUser, Guid?>(e, x => x.IssuedBy);
        });

        modelBuilder.Entity<IssueRequestLine>(e =>
        {
            e.ToTable("issue_request_lines", t =>
                t.HasCheckConstraint("ck_issue_request_lines_qty", "qty_requested > 0"));
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.Property(x => x.QuantityRequested).HasColumnName("qty_requested").HasPrecision(12, 3);
            e.HasIndex(x => new { x.IssueId, x.ItemId }).IsUnique().HasDatabaseName("uq_request_item");
            ConfigureCascade<IssueRequestLine, Issue, Guid>(e, x => x.IssueId);
            ConfigureNoAction<IssueRequestLine, Lab, Guid>(e, x => x.LabId);
            ConfigureNoAction<IssueRequestLine, Item, Guid>(e, x => x.ItemId);
        });

        modelBuilder.Entity<IssueLine>(e =>
        {
            e.ToTable("issue_lines", t =>
            {
                t.HasCheckConstraint("ck_issue_lines_qty_issued", "qty_issued > 0");
                t.HasCheckConstraint("ck_issue_lines_qty_returned", "qty_returned >= 0");
                t.HasCheckConstraint("ck_issue_lines_qty_consumed", "qty_consumed >= 0");
                t.HasCheckConstraint("ck_issue_lines_qty_incident", "qty_incident >= 0");
                t.HasCheckConstraint("ck_issue_lines_line_status", "line_status IN ('Open','Closed')");
                t.HasCheckConstraint(
                    "ck_issue_lines_qty_total",
                    "qty_returned + qty_consumed + qty_incident <= qty_issued");
                t.HasCheckConstraint(
                    "ck_issue_lines_closed_qty",
                    "line_status = 'Open' OR qty_returned + qty_consumed + qty_incident = qty_issued");
                t.HasCheckConstraint("ck_issue_lines_asset_qty", "asset_unit_id IS NULL OR qty_issued = 1");
            });
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.HasIndex(x => x.AssetUnitId)
                .IsUnique()
                .HasDatabaseName("ux_asset_open_line")
                .HasFilter("line_status = 'Open' AND asset_unit_id IS NOT NULL");
            e.Property(x => x.QuantityIssued).HasColumnName("qty_issued").HasPrecision(12, 3);
            e.Property(x => x.QuantityReturned).HasColumnName("qty_returned").HasPrecision(12, 3).HasDefaultValue(0m);
            e.Property(x => x.QuantityConsumed).HasColumnName("qty_consumed").HasPrecision(12, 3).HasDefaultValue(0m);
            e.Property(x => x.QuantityIncident).HasColumnName("qty_incident").HasPrecision(12, 3).HasDefaultValue(0m);
            e.Property(x => x.LineStatus).HasConversion<string>().HasDefaultValue(IssueLineStatus.Open);
            ConfigureCascade<IssueLine, Issue, Guid>(e, x => x.IssueId);
            ConfigureNoAction<IssueLine, Item, Guid>(e, x => x.ItemId);
            ConfigureNoAction<IssueLine, AssetUnit, Guid?>(e, x => x.AssetUnitId);
        });

        modelBuilder.Entity<Incident>(e =>
        {
            e.ToTable("incidents", t =>
            {
                t.HasCheckConstraint("ck_incidents_type", "type IN ('Damaged','Lost')");
                t.HasCheckConstraint("ck_incidents_qty", "qty > 0");
                t.HasCheckConstraint(
                    "ck_incidents_status", "status IN ('Reported','WrittenOff','Recovered','Rejected')");
                t.HasCheckConstraint(
                    "ck_incidents_decider", "decided_by IS NULL OR decided_by <> reported_by");
            });
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.Property(x => x.Type).HasConversion<string>();
            e.Property(x => x.Quantity).HasColumnName("qty").HasPrecision(12, 3);
            e.Property(x => x.Status).HasConversion<string>().HasDefaultValue(IncidentStatus.Reported);
            e.Property(x => x.ReportedAt).HasDefaultValueSql("now()");
            ConfigureNoAction<Incident, IssueLine, Guid>(e, x => x.IssueLineId);
            ConfigureNoAction<Incident, StaffUser, Guid>(e, x => x.ReportedBy);
            ConfigureNoAction<Incident, StaffUser, Guid?>(e, x => x.DecidedBy);
            ConfigureNoAction<Incident, Lab, Guid>(e, x => x.LabId);
        });

        modelBuilder.Entity<LabTransfer>(e =>
        {
            e.ToTable("lab_transfers", t =>
            {
                t.HasCheckConstraint("ck_lab_transfers_qty", "qty > 0");
                t.HasCheckConstraint("ck_lab_transfers_labs", "from_lab_id <> to_lab_id");
            });
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.Property(x => x.Quantity).HasColumnName("qty").HasPrecision(12, 3);
            e.Property(x => x.PerformedAt).HasDefaultValueSql("now()");
            ConfigureNoAction<LabTransfer, Lab, Guid>(e, x => x.FromLabId);
            ConfigureNoAction<LabTransfer, Lab, Guid>(e, x => x.ToLabId);
            ConfigureNoAction<LabTransfer, Item, Guid>(e, x => x.FromItemId);
            ConfigureNoAction<LabTransfer, Item, Guid>(e, x => x.ToItemId);
            ConfigureNoAction<LabTransfer, AssetUnit, Guid?>(e, x => x.AssetUnitId);
            ConfigureNoAction<LabTransfer, StaffUser, Guid>(e, x => x.PerformedBy);
        });

        modelBuilder.Entity<Stocktake>(e =>
        {
            e.ToTable("stocktakes", t => t.HasCheckConstraint(
                "ck_stocktakes_status", "status IN ('Draft','Applied','Cancelled')"));
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.Property(x => x.Status).HasConversion<string>().HasDefaultValue(StocktakeStatus.Draft);
            e.Property(x => x.CountedAt).HasDefaultValueSql("now()");
            ConfigureNoAction<Stocktake, Lab, Guid>(e, x => x.LabId);
            ConfigureNoAction<Stocktake, StorageLocation, Guid?>(e, x => x.LocationId);
            ConfigureNoAction<Stocktake, StaffUser, Guid>(e, x => x.CountedBy);
            ConfigureNoAction<Stocktake, StaffUser, Guid?>(e, x => x.AppliedBy);
        });

        modelBuilder.Entity<StocktakeLine>(e =>
        {
            e.ToTable("stocktake_lines", t => t.HasCheckConstraint(
                "ck_stocktake_lines_counted_qty", "counted_qty >= 0"));
            e.HasKey(x => new { x.StocktakeId, x.ItemId });
            e.Property(x => x.CountedQty).HasColumnName("counted_qty").HasPrecision(12, 3);
            e.Property(x => x.ExpectedAvailable).HasColumnName("expected_available").HasPrecision(12, 3);
            e.Property(x => x.SnapshotSequence).HasColumnName("snapshot_sequence");
            e.Property(x => x.CountedAssetUnitIds).HasColumnName("counted_asset_unit_ids")
                .HasColumnType("uuid[]").HasDefaultValueSql("'{}'::uuid[]");
            e.Property(x => x.ExpectedAssetUnitIds).HasColumnName("expected_asset_unit_ids")
                .HasColumnType("uuid[]").HasDefaultValueSql("'{}'::uuid[]");
            ConfigureCascade<StocktakeLine, Stocktake, Guid>(e, x => x.StocktakeId);
            ConfigureNoAction<StocktakeLine, Item, Guid>(e, x => x.ItemId);
        });
    }

    private static void ConfigureAuditAndSessions(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ReportExportJob>(e =>
        {
            e.ToTable("report_export_jobs", t => t.HasCheckConstraint(
                "ck_report_export_jobs_status", "status IN ('Pending','Completed','Failed')"));
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.Property(x => x.FiltersJson).HasColumnType("jsonb");
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            ConfigureNoAction<ReportExportJob, StaffUser, Guid>(e, x => x.OwnerId);
        });

        modelBuilder.Entity<StockLedgerEntry>(e =>
        {
            e.ToTable("stock_ledger", t => t.HasCheckConstraint(
                "ck_stock_ledger_action",
                "action IN ('GoodsReceipt','Issue','Return','Consume','IncidentReported','WriteOff','IncidentRecovered','StocktakeAdjustment','OpeningBalance','TransferOut','TransferIn')"));
            e.HasKey(x => x.Sequence);
            e.Property(x => x.Sequence).HasColumnName("seq").UseIdentityAlwaysColumn();
            e.Property(x => x.Action).HasConversion<string>();
            e.Property(x => x.DeltaTotal).HasPrecision(12, 3);
            e.Property(x => x.DeltaAvailable).HasPrecision(12, 3);
            e.Property(x => x.TotalAfter).HasPrecision(12, 3);
            e.Property(x => x.AvailableAfter).HasPrecision(12, 3);
            e.Property(x => x.AvgCostAfter).HasPrecision(14, 4);
            e.Property(x => x.ReferenceType).HasColumnName("ref_type");
            e.Property(x => x.ReferenceId).HasColumnName("ref_id");
            e.Property(x => x.PreviousHash).HasColumnName("prev_hash").IsRequired();
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            e.HasIndex(x => new { x.ItemId, x.Sequence })
                .IsDescending(false, true)
                .HasDatabaseName("ix_ledger_item");
            ConfigureNoAction<StockLedgerEntry, Item, Guid>(e, x => x.ItemId);
        });

        modelBuilder.Entity<AdminAuditLogEntry>(e =>
        {
            e.ToTable("admin_audit_log");
            e.HasKey(x => x.Sequence);
            e.Property(x => x.Sequence).HasColumnName("seq").UseIdentityAlwaysColumn();
            e.Property(x => x.Before).HasColumnType("jsonb");
            e.Property(x => x.After).HasColumnType("jsonb");
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
        });

        modelBuilder.Entity<NotificationOutboxMessage>(e =>
        {
            e.ToTable("notification_outbox", t => t.HasCheckConstraint(
                "ck_notification_outbox_status", "status IN ('Pending','Sent','Failed')"));
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.HasIndex(x => x.DedupeKey).IsUnique();
            e.HasIndex(x => x.NextAttemptAt)
                .HasDatabaseName("ix_outbox_due")
                .HasFilter("status = 'Pending'");
            e.Property(x => x.ToAddress).HasColumnName("to_addr");
            e.Property(x => x.CcAddresses).HasColumnName("cc_addrs").HasColumnType("text[]").HasDefaultValueSql("'{}'");
            e.Property(x => x.Payload).HasColumnType("jsonb");
            e.Property(x => x.Status).HasConversion<string>().HasDefaultValue(NotificationStatus.Pending);
            e.Property(x => x.Attempts).HasDefaultValue(0);
            e.Property(x => x.NextAttemptAt).HasDefaultValueSql("now()");
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
        });

        modelBuilder.Entity<RefreshToken>(e =>
        {
            e.ToTable("refresh_tokens");
            e.HasKey(x => x.Id);
            ConfigureId(e, x => x.Id);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.Property(x => x.TokenHash).IsRequired();
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
            ConfigureNoAction<RefreshToken, StaffUser, Guid>(e, x => x.UserId);
        });

        modelBuilder.Entity<IdempotencyRecord>(e =>
        {
            e.ToTable("idempotency_records");
            e.HasKey(x => x.Key);
            e.Property(x => x.RequestHash).IsRequired();
            e.Property(x => x.ResponseBody).HasColumnType("jsonb");
            e.Property(x => x.CreatedAt).HasDefaultValueSql("now()");
        });

        modelBuilder.Entity<BackupDestinationStatus>(e =>
        {
            e.ToTable("backup_destination_status", t =>
            {
                t.HasCheckConstraint(
                    "ck_backup_destination_status_destination",
                    "destination ~ '^[a-z0-9][a-z0-9_-]{0,62}$'");
                t.HasCheckConstraint("ck_backup_destination_status_attempt_size", "last_attempt_size_bytes >= 0");
                t.HasCheckConstraint(
                    "ck_backup_destination_status_success_size",
                    "last_success_size_bytes IS NULL OR last_success_size_bytes >= 0");
                t.HasCheckConstraint(
                    "ck_backup_destination_status_success_fields",
                    "(last_success_at IS NULL) = (last_success_file_name IS NULL AND last_success_size_bytes IS NULL)");
                t.HasCheckConstraint(
                    "ck_backup_destination_status_error",
                    "last_attempt_ok OR last_attempt_error IS NOT NULL");
            });
            e.HasKey(x => x.Destination);
            e.Property(x => x.Destination).HasMaxLength(63);
            e.Property(x => x.LastAttemptError).HasMaxLength(1000);
            e.Property(x => x.LastAttemptAt).HasDefaultValueSql("now()");
            e.Property(x => x.LastSuccessFileName).HasMaxLength(128);
        });
    }

    private static void ConfigureId<TEntity>(
        EntityTypeBuilder<TEntity> entity,
        Expression<Func<TEntity, Guid>> id)
        where TEntity : class =>
        entity.Property(id).HasDefaultValueSql("uuidv7()");

    private static void ConfigureNoAction<TEntity, TRelated, TKey>(
        EntityTypeBuilder<TEntity> entity,
        Expression<Func<TEntity, TKey>> foreignKey)
        where TEntity : class
        where TRelated : class =>
        entity.HasOne<TRelated>().WithMany()
            .HasForeignKey(GetPropertyName(foreignKey))
            .OnDelete(DeleteBehavior.NoAction);

    private static void ConfigureCascade<TEntity, TRelated, TKey>(
        EntityTypeBuilder<TEntity> entity,
        Expression<Func<TEntity, TKey>> foreignKey)
        where TEntity : class
        where TRelated : class =>
        entity.HasOne<TRelated>().WithMany()
            .HasForeignKey(GetPropertyName(foreignKey))
            .OnDelete(DeleteBehavior.Cascade);

    private static string GetPropertyName<TEntity, TProperty>(Expression<Func<TEntity, TProperty>> property) =>
        property.Body is MemberExpression member
            ? member.Member.Name
            : throw new ArgumentException("A foreign key property selector must select one property.", nameof(property));

}
