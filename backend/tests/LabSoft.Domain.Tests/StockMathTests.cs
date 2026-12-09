using FsCheck.Xunit;
using LabSoft.Domain.Entities;

namespace LabSoft.Domain.Tests;

public sealed class StockMathTests
{
    [Fact]
    public void FormulaRowsProduceTheSpecifiedDeltas()
    {
        Assert.Equal(new StockDelta(5, 5), StockMath.GoodsReceipt(5));
        Assert.Equal(12m, StockMath.AverageCost(10, 10, 5, 16));
        Assert.Equal(new StockDelta(0, -5), StockMath.Issue(5));
        Assert.Equal(new StockDelta(0, 2), StockMath.Return(2));
        Assert.Equal((2m, 3m), StockMath.SettleConsumable(5, 2));
        Assert.Equal(new StockDelta(-3, 0), StockMath.Consume(3));
        Assert.Equal(new StockDelta(0, 0), StockMath.ReportIncident(2));
        Assert.Equal(new StockDelta(-2, 0), StockMath.WriteOff(2));
        Assert.Equal(new StockDelta(0, 2), StockMath.RecoverIncident(2));
        Assert.Equal(new StockDelta(-2, -2), StockMath.Adjust(-2));
        Assert.Equal(new StockDelta(2, 2), StockMath.Adjust(2));
        Assert.Equal(new StockDelta(-2, -2), StockMath.TransferOut(2));
        Assert.Equal(new StockDelta(2, 2), StockMath.TransferIn(2));
        Assert.Equal(2, StockMath.Out(new IssueLine
        {
            QuantityIssued = 10, QuantityReturned = 3, QuantityConsumed = 2, QuantityIncident = 3
        }));
    }

    [Fact]
    public void QuantityAndSettlementRejectInvalidInput()
    {
        StockMath.ValidateQuantity(1.5m, true);
        Assert.Throws<DomainException>(() => StockMath.ValidateQuantity(1.5m, false));
        Assert.Throws<DomainException>(() => StockMath.ValidateQuantity(0, true));
        Assert.Throws<DomainException>(() => StockMath.SettleConsumable(5, -1));
        Assert.Throws<DomainException>(() => StockMath.SettleConsumable(5, 6));
        Assert.Throws<DomainException>(() => StockMath.SettleConsumable(-1, 0));
        Assert.Equal((0.125m, 0.375m), StockMath.SettleConsumable(0.5m, 0.125m));
        Assert.Throws<DomainException>(() => StockMath.ValidateWholeReturn(5, 1.5m));
        Assert.Throws<DomainException>(() => StockMath.ValidateWholeReturn(5, 0));
        Assert.Throws<DomainException>(() => StockMath.ValidateWholeReturn(5, 6));
        StockMath.ValidateWholeReturn(5, 5);
    }

    [Theory]
    [InlineData(500, 100, 50, 450, 50)]
    [InlineData(200, 5, 1, 196, 4)]
    public void WorkedConsumableExamples(int start, int issued, int returned, int expected, int consumed)
    {
        decimal total = start, available = start;
        Apply(ref total, ref available, StockMath.Issue(issued));
        var settlement = StockMath.SettleConsumable(issued, returned);
        Apply(ref total, ref available, StockMath.Return(settlement.Returned));
        Apply(ref total, ref available, StockMath.Consume(settlement.Consumed));
        Assert.Equal(expected, total);
        Assert.Equal(expected, available);
        Assert.Equal(consumed, settlement.Consumed);
        Assert.Equal(0, StockMath.Out(new IssueLine
        {
            QuantityIssued = issued, QuantityReturned = settlement.Returned, QuantityConsumed = settlement.Consumed
        }));
    }

    [Fact]
    public void WorkedReturnableAndIncidentExamples()
    {
        decimal total = 30, available = 30;
        Apply(ref total, ref available, StockMath.Issue(1));
        Apply(ref total, ref available, StockMath.Return(1));
        Assert.Equal((30m, 30m), (total, available));

        total = available = 18;
        Apply(ref total, ref available, StockMath.Issue(1));
        Apply(ref total, ref available, StockMath.ReportIncident(1));
        Assert.Equal((18m, 17m), (total, available));
        var recoveredTotal = total;
        var recoveredAvailable = available;
        Apply(ref total, ref available, StockMath.WriteOff(1));
        Apply(ref recoveredTotal, ref recoveredAvailable, StockMath.RecoverIncident(1));
        Assert.Equal((17m, 17m), (total, available));
        Assert.Equal((18m, 18m), (recoveredTotal, recoveredAvailable));
    }

    [Property(MaxTest = 500, EndSize = 100)]
    public void RandomCommandSequencesPreserveConservation(int[] commands)
    {
        decimal total = 20, available = 20, otherTotal = 0, otherAvailable = 0;
        var lines = new List<IssueLine>();
        var incidents = new List<(IssueLine Line, decimal Quantity)>();

        foreach (var command in commands)
        {
            var value = (uint)command;
            var quantity = 1m + (value / 10) % 5;
            var openLines = lines.Where(line => line.LineStatus == IssueLineStatus.Open).ToArray();
            var line = openLines.Length == 0 ? null : openLines[(value / 50) % openLines.Length];
            var outstanding = line is null ? 0 : StockMath.Out(line);
            switch (value % 10)
            {
                case 0:
                    Apply(ref total, ref available, StockMath.GoodsReceipt(quantity));
                    break;
                case 1 when available >= quantity:
                    lines.Add(new IssueLine { QuantityIssued = quantity });
                    Apply(ref total, ref available, StockMath.Issue(quantity));
                    break;
                case 2 when line is not null && outstanding > 0:
                    quantity = Math.Min(quantity, outstanding);
                    StockMath.ValidateWholeReturn(outstanding, quantity);
                    line.QuantityReturned += quantity;
                    Apply(ref total, ref available, StockMath.Return(quantity));
                    UpdateLine(line);
                    break;
                case 3 when line is not null && outstanding > 0:
                    var settlement = StockMath.SettleConsumable(outstanding, Math.Min(quantity - 1, outstanding));
                    line.QuantityReturned += settlement.Returned;
                    line.QuantityConsumed += settlement.Consumed;
                    if (settlement.Returned > 0) Apply(ref total, ref available, StockMath.Return(settlement.Returned));
                    if (settlement.Consumed > 0) Apply(ref total, ref available, StockMath.Consume(settlement.Consumed));
                    UpdateLine(line);
                    break;
                case 4 when line is not null && outstanding > 0:
                    quantity = Math.Min(quantity, outstanding);
                    line.QuantityIncident += quantity;
                    incidents.Add((line, quantity));
                    Apply(ref total, ref available, StockMath.ReportIncident(quantity));
                    UpdateLine(line);
                    break;
                case 5 when incidents.Count > 0:
                    quantity = incidents[0].Quantity;
                    incidents.RemoveAt(0);
                    Apply(ref total, ref available, StockMath.WriteOff(quantity));
                    break;
                case 6 when incidents.Count > 0:
                    var recovered = incidents[0];
                    quantity = recovered.Quantity;
                    incidents.RemoveAt(0);
                    recovered.Line.QuantityIncident -= quantity;
                    recovered.Line.QuantityReturned += quantity;
                    Apply(ref total, ref available, StockMath.RecoverIncident(quantity));
                    UpdateLine(recovered.Line);
                    break;
                case 7 when incidents.Count > 0:
                    var rejected = incidents[0];
                    incidents.RemoveAt(0);
                    rejected.Line.QuantityIncident -= rejected.Quantity;
                    UpdateLine(rejected.Line);
                    break;
                case 8 when available >= quantity:
                    Apply(ref total, ref available, StockMath.TransferOut(quantity));
                    Apply(ref otherTotal, ref otherAvailable, StockMath.TransferIn(quantity));
                    break;
                case 9:
                    var adjustment = available >= quantity ? -quantity : quantity;
                    Apply(ref total, ref available, StockMath.Adjust(adjustment));
                    break;
            }

            Assert.InRange(available, 0, total);
            Assert.InRange(otherAvailable, 0, otherTotal);
            Assert.All(lines, item => Assert.True(StockMath.Out(item) >= 0));
            Assert.Equal(total - available,
                lines.Where(item => item.LineStatus == IssueLineStatus.Open).Sum(StockMath.Out) +
                incidents.Sum(incident => incident.Quantity));
            Assert.Equal(otherTotal, otherAvailable);
        }
    }

    private static void UpdateLine(IssueLine line) =>
        line.LineStatus = StockMath.Out(line) == 0 ? IssueLineStatus.Closed : IssueLineStatus.Open;

    private static void Apply(ref decimal total, ref decimal available, StockDelta delta)
    {
        total += delta.Total;
        available += delta.Available;
    }
}
