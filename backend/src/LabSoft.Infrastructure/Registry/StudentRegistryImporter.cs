using System.Data;
using System.Globalization;
using System.Net.Mail;
using System.Text;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualBasic.FileIO;

namespace LabSoft.Infrastructure.Registry;

public sealed record StudentRegistryImportResult(int Added, int Updated, int Deactivated);

public sealed class StudentRegistryImporter(AppDbContext db)
{
    private static readonly string[] RequiredHeaders =
        ["roll_no", "email", "full_name", "program", "batch", "semester"];

    public async Task<StudentRegistryImportResult> ImportAsync(
        Stream csvStream,
        CancellationToken cancellationToken = default,
        bool allowMassDeactivation = false)
    {
        ArgumentNullException.ThrowIfNull(csvStream);
        var imported = await ReadCsvAsync(csvStream, cancellationToken);
        if (imported.Count == 0)
        {
            throw new StudentRegistryImportException("Student registry CSV must contain at least one student.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        var students = await db.Students.ToListAsync(cancellationToken);
        var existingByRoll = students.ToDictionary(student => student.RollNo, StringComparer.Ordinal);
        var importedRolls = imported.Select(student => student.RollNo).ToHashSet(StringComparer.Ordinal);
        var activeCount = students.LongCount(student => student.IsActive);
        var deactivated = students.Count(student =>
            student.IsActive && !importedRolls.Contains(student.RollNo));
        var emailOwners = students
            .GroupBy(student => student.Email, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
        var importedEmails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var record in imported)
        {
            if (!importedEmails.Add(record.Email))
            {
                throw new StudentRegistryImportException(
                    $"Student registry CSV contains duplicate email '{record.Email}'.");
            }

            if (emailOwners.TryGetValue(record.Email, out var owners) &&
                owners.Any(owner => owner.RollNo != record.RollNo))
            {
                var owner = owners.First(recordOwner => recordOwner.RollNo != record.RollNo);
                throw new StudentRegistryImportException(
                    $"Email '{record.Email}' is already assigned to roll number '{owner.RollNo}'.");
            }
        }

        if (!allowMassDeactivation && (deactivated > activeCount / 10 || deactivated > 200))
        {
            throw new StudentRegistryImportException(
                $"Import would deactivate {deactivated} of {activeCount} active students, exceeding the safe limit. " +
                "Pass '--allow-mass-deactivation' to explicitly allow this import.");
        }

        var now = DateTime.UtcNow;
        var added = 0;
        var updated = 0;
        foreach (var record in imported)
        {
            if (existingByRoll.TryGetValue(record.RollNo, out var student))
            {
                student.Email = record.Email;
                student.FullName = record.FullName;
                student.Program = record.Program;
                student.Batch = record.Batch;
                student.Semester = record.Semester;
                student.IsActive = true;
                student.RegistrySyncedAt = now;
                student.UpdatedAt = now;
                updated++;
            }
            else
            {
                db.Students.Add(new Student
                {
                    RollNo = record.RollNo,
                    Email = record.Email,
                    FullName = record.FullName,
                    Program = record.Program,
                    Batch = record.Batch,
                    Semester = record.Semester,
                    IsActive = true,
                    RegistrySyncedAt = now,
                    UpdatedAt = now
                });
                added++;
            }
        }

        foreach (var student in students.Where(student => student.IsActive && !importedRolls.Contains(student.RollNo)))
        {
            student.IsActive = false;
            student.UpdatedAt = now;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new StudentRegistryImportResult(added, updated, deactivated);
    }

    private static async Task<List<StudentRegistryRecord>> ReadCsvAsync(
        Stream csvStream,
        CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(
            csvStream,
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
            headers = parser.ReadFields() ?? throw new StudentRegistryImportException(
                "Student registry CSV is empty and must contain a header row.");
        }
        catch (MalformedLineException exception)
        {
            throw new StudentRegistryImportException(
                $"Student registry CSV header is malformed at line {exception.LineNumber}.",
                exception);
        }

        var normalizedHeaders = headers
            .Select((header, index) => index == 0
                ? header.Trim().TrimStart('\uFEFF')
                : header.Trim())
            .ToArray();
        if (normalizedHeaders.Length != RequiredHeaders.Length ||
            normalizedHeaders.Distinct(StringComparer.Ordinal).Count() != RequiredHeaders.Length ||
            RequiredHeaders.Except(normalizedHeaders, StringComparer.Ordinal).Any())
        {
            throw new StudentRegistryImportException(
                "Student registry CSV header must contain exactly: roll_no, email, full_name, program, batch, semester.");
        }

        var columns = normalizedHeaders
            .Select((header, index) => (header, index))
            .ToDictionary(column => column.header, column => column.index, StringComparer.Ordinal);
        var records = new List<StudentRegistryRecord>();
        var rollNumbers = new HashSet<string>(StringComparer.Ordinal);

        while (!parser.EndOfData)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string[]? fields;
            try
            {
                fields = parser.ReadFields();
            }
            catch (MalformedLineException exception)
            {
                throw new StudentRegistryImportException(
                    $"Student registry CSV is malformed at line {exception.LineNumber}.",
                    exception);
            }

            if (fields is null || fields.Length == 1 && string.IsNullOrWhiteSpace(fields[0]))
            {
                continue;
            }

            if (fields.Length != normalizedHeaders.Length)
            {
                throw new StudentRegistryImportException(
                    $"Student registry CSV row {parser.LineNumber} must contain exactly {normalizedHeaders.Length} columns.");
            }

            string Value(string key) => fields[columns[key]].Trim();
            var rollNo = Value("roll_no");
            var email = NormalizeEmail(Value("email"), parser.LineNumber);
            var fullName = Value("full_name");
            var program = Value("program");
            var batch = Value("batch");
            var semesterText = Value("semester");

            if (rollNo.Length != 10 || rollNo.Any(character => character is < '0' or > '9'))
            {
                throw new StudentRegistryImportException(
                    $"Student registry CSV row {parser.LineNumber} has an invalid 10-digit roll_no.");
            }

            if (!rollNumbers.Add(rollNo))
            {
                throw new StudentRegistryImportException(
                    $"Student registry CSV contains duplicate roll_no '{rollNo}'.");
            }

            if (string.IsNullOrWhiteSpace(fullName) ||
                string.IsNullOrWhiteSpace(program) ||
                string.IsNullOrWhiteSpace(batch))
            {
                throw new StudentRegistryImportException(
                    $"Student registry CSV row {parser.LineNumber} has a blank required value.");
            }

            int? semester = null;
            if (semesterText.Length > 0)
            {
                if (!int.TryParse(semesterText, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
                    value is < 1 or > 12)
                {
                    throw new StudentRegistryImportException(
                        $"Student registry CSV row {parser.LineNumber} has an invalid semester.");
                }

                semester = value;
            }

            records.Add(new StudentRegistryRecord(rollNo, email, fullName, program, batch, semester));
        }

        return records;
    }

    private static string NormalizeEmail(string email, long rowNumber)
    {
        try
        {
            var address = new MailAddress(email);
            if (!string.Equals(address.Address, email, StringComparison.OrdinalIgnoreCase) ||
                !address.Address.EndsWith("@chitkara.edu.in", StringComparison.OrdinalIgnoreCase))
            {
                throw new StudentRegistryImportException(
                    $"Student registry CSV row {rowNumber} has an invalid Chitkara email.");
            }

            return address.Address.ToLowerInvariant();
        }
        catch (StudentRegistryImportException)
        {
            throw;
        }
        catch (FormatException exception)
        {
            throw new StudentRegistryImportException(
                $"Student registry CSV row {rowNumber} has an invalid email.",
                exception);
        }
        catch (ArgumentException exception)
        {
            throw new StudentRegistryImportException(
                $"Student registry CSV row {rowNumber} has an invalid email.",
                exception);
        }
    }

    private sealed record StudentRegistryRecord(
        string RollNo,
        string Email,
        string FullName,
        string Program,
        string Batch,
        int? Semester);
}
