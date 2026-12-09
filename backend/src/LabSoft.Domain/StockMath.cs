using LabSoft.Domain.Entities;

namespace LabSoft.Domain;

public readonly record struct StockDelta(decimal Total, decimal Available);

public static class StockMath
{
    public static decimal Out(IssueLine line) =>
        line.QuantityIssued - line.QuantityReturned - line.QuantityConsumed - line.QuantityIncident;

    public static void ValidateQuantity(decimal quantity, bool allowsFraction)
    {
        if (quantity <= 0 || (!allowsFraction && decimal.Truncate(quantity) != quantity))
            throw new DomainException("Quantity must be positive and whole unless the unit allows fractions.");
    }

    public static (decimal Returned, decimal Consumed) SettleConsumable(decimal outQty, decimal returned)
    {
        if (outQty < 0 || returned < 0 || returned > outQty)
            throw new DomainException($"Returned quantity must be between 0 and {outQty}.");
        return (returned, outQty - returned);
    }

    public static void ValidateWholeReturn(decimal outQty, decimal returned)
    {
        if (returned <= 0 || returned > outQty || decimal.Truncate(returned) != returned)
            throw new DomainException("Returnable items are returned in whole units, up to the quantity outstanding.");
    }

    public static decimal AverageCost(decimal oldTotal, decimal oldAverage, decimal quantity, decimal unitCost)
    {
        Positive(quantity);
        if (oldTotal < 0 || oldAverage < 0 || unitCost < 0)
            throw new DomainException("Stock and costs cannot be negative.");
        return (oldTotal * oldAverage + quantity * unitCost) / (oldTotal + quantity);
    }

    public static StockDelta GoodsReceipt(decimal quantity) { Positive(quantity); return new(quantity, quantity); }
    public static StockDelta Issue(decimal quantity) { Positive(quantity); return new(0, -quantity); }
    public static StockDelta Return(decimal quantity) { Positive(quantity); return new(0, quantity); }
    public static StockDelta Consume(decimal quantity) { Positive(quantity); return new(-quantity, 0); }
    public static StockDelta ReportIncident(decimal quantity) { Positive(quantity); return new(0, 0); }
    public static StockDelta WriteOff(decimal quantity) { Positive(quantity); return new(-quantity, 0); }
    public static StockDelta RecoverIncident(decimal quantity) { Positive(quantity); return new(0, quantity); }
    public static StockDelta Adjust(decimal amount) =>
        amount == 0 ? throw new DomainException("Adjustment must be nonzero.") : new(amount, amount);
    public static StockDelta TransferOut(decimal quantity) { Positive(quantity); return new(-quantity, -quantity); }
    public static StockDelta TransferIn(decimal quantity) { Positive(quantity); return new(quantity, quantity); }

    public static void ValidateStockBounds(decimal total, decimal available)
    {
        if (total < 0 || available < 0 || available > total)
            throw new DomainException("Stock must satisfy 0 <= available <= total.");
    }

    private static void Positive(decimal quantity)
    {
        if (quantity <= 0) throw new DomainException("Quantity must be positive.");
    }
}
