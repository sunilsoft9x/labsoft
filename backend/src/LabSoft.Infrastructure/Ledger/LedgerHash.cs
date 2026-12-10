using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using LabSoft.Domain.Entities;

namespace LabSoft.Infrastructure.Ledger;

public static class LedgerHash
{
    public static byte[] Compute(byte[] previousHash, StockLedgerEntry row)
    {
        ArgumentNullException.ThrowIfNull(previousHash);
        ArgumentNullException.ThrowIfNull(row);
        if (previousHash.Length != 32)
        {
            throw new ArgumentException("A previous ledger hash must contain 32 bytes.", nameof(previousHash));
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            WriteGuid(writer, "lab_id", row.LabId);
            WriteGuid(writer, "department_id", row.DepartmentId);
            WriteGuid(writer, "item_id", row.ItemId);
            WriteNullableGuid(writer, "asset_unit_id", row.AssetUnitId);
            writer.WriteString("action", row.Action.ToString());
            writer.WriteString("delta_total", row.DeltaTotal.ToString("F3", CultureInfo.InvariantCulture));
            writer.WriteString("delta_available", row.DeltaAvailable.ToString("F3", CultureInfo.InvariantCulture));
            writer.WriteString("total_after", row.TotalAfter.ToString("F3", CultureInfo.InvariantCulture));
            writer.WriteString("available_after", row.AvailableAfter.ToString("F3", CultureInfo.InvariantCulture));
            writer.WriteString("ref_type", row.ReferenceType);
            WriteGuid(writer, "ref_id", row.ReferenceId);
            WriteNullableGuid(writer, "actor_id", row.ActorId);
            writer.WritePropertyName("client_ip");
            if (row.ClientIp is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                writer.WriteStringValue(row.ClientIp.ToString());
            }

            writer.WriteString("notes", row.Notes);
            writer.WriteString("created_at", FormatUtc(row.CreatedAt));
            if (row.AvgCostAfter is decimal averageCost)
                writer.WriteString("avg_cost_after", averageCost.ToString("F4", CultureInfo.InvariantCulture));
            writer.WriteEndObject();
            writer.Flush();
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(previousHash);
        hash.AppendData(buffer.GetBuffer().AsSpan(0, checked((int)buffer.Length)));
        return hash.GetHashAndReset();
    }

    private static void WriteGuid(Utf8JsonWriter writer, string propertyName, Guid value) =>
        writer.WriteString(propertyName, value.ToString("D").ToLowerInvariant());

    private static void WriteNullableGuid(Utf8JsonWriter writer, string propertyName, Guid? value)
    {
        if (value is Guid id)
        {
            WriteGuid(writer, propertyName, id);
        }
        else
        {
            writer.WriteNull(propertyName);
        }
    }

    private static string FormatUtc(DateTime value)
    {
        var utc = value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
        return utc.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);
    }
}
