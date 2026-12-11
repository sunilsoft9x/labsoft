using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace LabSoft.Infrastructure.Registry;

/// <summary>
/// Shared CSV reader for the student and staff registry importers. It checks the header, yields each
/// non-blank row with its 1-based line number, and collects row problems so a whole file can be
/// reported at once instead of one error per upload.
/// </summary>
internal sealed class RegistryCsv
{
    public const int MaxReportedErrors = 100;

    private readonly List<string> errors = [];

    public IReadOnlyList<string> Errors => errors;

    public int ErrorCount { get; private set; }

    public void AddError(string error)
    {
        ErrorCount++;
        if (errors.Count < MaxReportedErrors)
        {
            errors.Add(error);
        }
    }

    public static async Task<(RegistryCsv Csv, List<RegistryCsvRow> Rows)> ReadAsync(
        Stream csvStream,
        string fileLabel,
        IReadOnlyList<string> requiredHeaders,
        IReadOnlyList<string> optionalHeaders,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(csvStream);
        var csv = new RegistryCsv();
        var rows = new List<RegistryCsvRow>();

        // Buffer the stream first: TextFieldParser is synchronous, and request bodies may not allow sync reads.
        using var buffer = new MemoryStream();
        await csvStream.CopyToAsync(buffer, cancellationToken);
        buffer.Position = 0;

        using var reader = new StreamReader(
            buffer,
            new UTF8Encoding(false, true),
            detectEncodingFromByteOrderMarks: true,
            leaveOpen: true);
        using var parser = new TextFieldParser(reader)
        {
            TextFieldType = FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = false
        };
        parser.SetDelimiters(",");

        string[] headers;
        try
        {
            headers = parser.ReadFields() ?? throw new RegistryImportException(
                $"{fileLabel} CSV is empty and must contain a header row.");
        }
        catch (MalformedLineException exception)
        {
            throw new RegistryImportException(
                $"{fileLabel} CSV header is malformed at line {exception.LineNumber}.",
                exception);
        }
        catch (DecoderFallbackException exception)
        {
            throw new RegistryImportException($"{fileLabel} CSV must be saved as UTF-8 text.", exception);
        }

        var normalizedHeaders = headers
            .Select((header, index) => index == 0
                ? header.Trim().TrimStart('﻿')
                : header.Trim())
            .ToArray();
        var allowed = requiredHeaders.Concat(optionalHeaders).ToHashSet(StringComparer.Ordinal);
        if (normalizedHeaders.Distinct(StringComparer.Ordinal).Count() != normalizedHeaders.Length ||
            requiredHeaders.Except(normalizedHeaders, StringComparer.Ordinal).Any() ||
            normalizedHeaders.Any(header => !allowed.Contains(header)))
        {
            var expected = string.Join(", ", requiredHeaders);
            var optional = optionalHeaders.Count == 0
                ? string.Empty
                : $" (optional: {string.Join(", ", optionalHeaders)})";
            throw new RegistryImportException(
                $"{fileLabel} CSV header must contain exactly: {expected}{optional}.");
        }

        var columns = normalizedHeaders
            .Select((header, index) => (header, index))
            .ToDictionary(column => column.header, column => column.index, StringComparer.Ordinal);

        while (!parser.EndOfData)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var lineNumber = parser.LineNumber;
            string[]? fields;
            try
            {
                fields = parser.ReadFields();
            }
            catch (MalformedLineException exception)
            {
                // The parser cannot resynchronise after a broken quote, so stop here.
                csv.AddError($"{fileLabel} CSV is malformed at line {exception.LineNumber}.");
                break;
            }
            catch (DecoderFallbackException exception)
            {
                throw new RegistryImportException($"{fileLabel} CSV must be saved as UTF-8 text.", exception);
            }

            if (fields is null || fields.Length == 1 && string.IsNullOrWhiteSpace(fields[0]))
            {
                continue;
            }

            if (fields.Length != normalizedHeaders.Length)
            {
                csv.AddError(
                    $"{fileLabel} CSV row {lineNumber} must contain exactly {normalizedHeaders.Length} columns.");
                continue;
            }

            rows.Add(new RegistryCsvRow(lineNumber, fields, columns));
        }

        return (csv, rows);
    }
}

internal sealed class RegistryCsvRow(long lineNumber, string[] fields, IReadOnlyDictionary<string, int> columns)
{
    public long LineNumber { get; } = lineNumber;

    public string Value(string column) =>
        columns.TryGetValue(column, out var index) ? fields[index].Trim() : string.Empty;
}

/// <summary>Base for registry import failures. <see cref="Errors"/> lists every problem found (capped).</summary>
public class RegistryImportException : Exception
{
    public RegistryImportException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Errors = [message];
        TotalErrors = 1;
    }

    public RegistryImportException(IReadOnlyList<string> errors, int totalErrors)
        : base(Summarise(errors, totalErrors))
    {
        Errors = errors;
        TotalErrors = totalErrors;
    }

    public IReadOnlyList<string> Errors { get; }

    public int TotalErrors { get; }

    private static string Summarise(IReadOnlyList<string> errors, int totalErrors)
    {
        ArgumentOutOfRangeException.ThrowIfZero(errors.Count);
        return totalErrors > 1
            ? $"{errors[0]} ({totalErrors - 1} more problem{(totalErrors == 2 ? string.Empty : "s")} in the file.)"
            : errors[0];
    }
}
