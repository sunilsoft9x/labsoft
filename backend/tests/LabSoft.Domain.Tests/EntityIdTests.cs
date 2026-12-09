using LabSoft.Domain.Entities;

namespace LabSoft.Domain.Tests;

public sealed class EntityIdTests
{
    [Fact]
    public void GuidPrimaryKeys_AreGeneratedAsVersionSeven()
    {
        Guid[] ids =
        [
            new Department().Id,
            new Lab().Id,
            new LabSettings().Id,
            new Course().Id,
            new StaffUser().Id,
            new Student().Id,
            new StudentHold().Id,
            new StorageLocation().Id,
            new Item().Id,
            new AssetUnit().Id,
            new PurchaseOrder().Id,
            new PurchaseOrderLine().Id,
            new Issue().Id,
            new IssueLine().Id,
            new Incident().Id,
            new LabTransfer().Id,
            new NotificationOutboxMessage().Id,
            new RefreshToken().Id
        ];

        Assert.All(ids, id => Assert.Equal('7', id.ToString("D")[14]));
    }
}
