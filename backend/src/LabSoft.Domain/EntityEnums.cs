namespace LabSoft.Domain;

public enum DepartmentStatus { Active, Archived }
public enum LabStatus { Active, Archived }
public enum DepartmentRole { DepartmentHead }
public enum LabRole { LabIncharge, LabInstructor, LabAttendant }
public enum PermissionEffect { Grant, Deny }
public enum StudentHoldReason { Overdue, Damage, Manual }
public enum StorageLocationLevel { Almirah, Shelf, Box }
public enum ItemKind { Consumable, Returnable }
public enum ItemTracking { Bulk, Serialised }
public enum AssetUnitStatus { Available, Issued, UnderRepair, WrittenOff }
public enum PurchaseOrderStatus { Draft, Requested, Approved, PartiallyReceived, Received, Cancelled }
public enum StocktakeStatus { Draft, Applied, Cancelled }
public enum IssueType { Hourly, Days }
public enum IssueStatus { Requested, Approved, Rejected, Cancelled, Issued, PartiallyReturned, Closed }
public enum IdentificationMethod { IdCardScan, RollNoTyped }
public enum IssueLineStatus { Open, Closed }
public enum IncidentType { Damaged, Lost }
public enum IncidentStatus { Reported, WrittenOff, Recovered, Rejected }
public enum StockAction
{
    GoodsReceipt,
    Issue,
    Return,
    Consume,
    IncidentReported,
    WriteOff,
    IncidentRecovered,
    StocktakeAdjustment,
    OpeningBalance,
    TransferOut,
    TransferIn
}
public enum NotificationStatus { Pending, Sent, Failed }
