using System.Data;
using System.Globalization;
using System.Net.Mail;
using System.Text;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Ledger;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualBasic.FileIO;

namespace LabSoft.Infrastructure.Seeding;

public sealed class SeedRunner(AppDbContext db, string allowedGoogleDomain)
{
    private const string DevAdminEmail = "admin@chitkara.edu.in";
    private const string DevFixtureEmailSuffix = "@chitkara.edu.in";

    private static readonly (string Code, string Label, bool AllowsFraction)[] UnitData =
    [
        ("pcs", "pieces", false),
        ("pack", "packs", false),
        ("g", "grams", true),
        ("ml", "millilitres", true),
        ("m", "metres", true)
    ];

    public async Task RunAsync(
        SeedCommandOptions options,
        string? configuredSuperAdminEmail,
        string? labsPath,
        CancellationToken cancellationToken = default)
    {
        var superAdminEmail = options.Environment == SeedEnvironment.Production
            ? options.SuperAdminEmail ?? configuredSuperAdminEmail
            : options.SuperAdminEmail ?? DevAdminEmail;

        if (options.Environment == SeedEnvironment.Production && superAdminEmail is null)
        {
            throw new SeedException(
                "Production seed requires '--superadmin-email' or configuration 'Seed:SuperAdminEmail'.");
        }

        superAdminEmail = ValidateSuperAdminEmail(superAdminEmail!);
        if (string.IsNullOrWhiteSpace(labsPath))
        {
            throw new SeedException("A labs CSV path is required for seeding.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        var labs = await ReadLabsCsvAsync(labsPath, cancellationToken);
        if (options.Environment == SeedEnvironment.Production)
        {
            await EnsureProductionTablesAreEmptyAsync(cancellationToken);
            await SeedDepartmentsAndLabsAsync(labs, requireExistingValuesToMatch: false, cancellationToken);
            await EnsureGlobalSettingsAsync(cancellationToken);
            await EnsureUnitsAsync(cancellationToken);
            db.StaffUsers.Add(NewStaffUser(superAdminEmail, "Initial SuperAdmin", isSuperAdmin: true));
        }
        else
        {
            await SeedDepartmentsAndLabsAsync(labs, requireExistingValuesToMatch: true, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await SeedDevelopmentDataAsync(labs, superAdminEmail, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private string ValidateSuperAdminEmail(string email)
    {
        var normalizedEmail = email.Trim();
        var normalizedDomain = allowedGoogleDomain.Trim().TrimStart('@');
        if (string.IsNullOrWhiteSpace(normalizedEmail))
        {
            throw new SeedException("SuperAdmin email is required.");
        }

        if (string.IsNullOrWhiteSpace(normalizedDomain))
        {
            throw new SeedException("The allowed Google hosted domain is not configured.");
        }

        try
        {
            var parsedEmail = new MailAddress(normalizedEmail);
            if (!string.Equals(parsedEmail.Address, normalizedEmail, StringComparison.OrdinalIgnoreCase) ||
                !parsedEmail.Address.EndsWith(
                    $"@{normalizedDomain}",
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new SeedException(
                    $"SuperAdmin email must be an address in the '{normalizedDomain}' Google domain.");
            }

            var separator = parsedEmail.Address.LastIndexOf('@');
            return $"{parsedEmail.Address[..separator]}@{normalizedDomain.ToLowerInvariant()}";
        }
        catch (FormatException exception)
        {
            throw new SeedException("SuperAdmin email is not a valid email address.", exception);
        }
        catch (ArgumentException exception)
        {
            throw new SeedException("SuperAdmin email is not a valid email address.", exception);
        }
    }

    private async Task EnsureProductionTablesAreEmptyAsync(CancellationToken cancellationToken)
    {
        if (await db.Departments.AnyAsync(cancellationToken) ||
            await db.Labs.AnyAsync(cancellationToken) ||
            await db.LabSettings.AnyAsync(cancellationToken) ||
            await db.Units.AnyAsync(cancellationToken) ||
            await db.StaffUsers.AnyAsync(cancellationToken))
        {
            throw new SeedException(
                "Production seed refused because departments, labs, lab settings, units, or staff users already contain data.");
        }
    }

    private async Task<List<SeedLab>> ReadLabsCsvAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            throw new SeedException($"Labs CSV file '{path}' does not exist.");
        }

        try
        {
            using var reader = new StreamReader(path, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
            using var parser = new TextFieldParser(reader)
            {
                TextFieldType = FieldType.Delimited,
                HasFieldsEnclosedInQuotes = true,
                TrimWhiteSpace = false
            };
            parser.SetDelimiters(",");

            var headers = parser.ReadFields();
            if (headers is null)
            {
                throw new SeedException("Labs CSV is empty and must contain a header row.");
            }

            var normalizedHeaders = headers
                .Select((header, index) => index == 0
                    ? header.Trim().TrimStart('\uFEFF')
                    : header.Trim())
                .ToArray();
            var requiredHeaders = new[]
            {
                "department_code",
                "department_name",
                "lab_code",
                "lab_short_code",
                "lab_name",
                "location"
            };

            if (normalizedHeaders.Length != requiredHeaders.Length ||
                normalizedHeaders.Distinct(StringComparer.Ordinal).Count() != requiredHeaders.Length ||
                requiredHeaders.Except(normalizedHeaders, StringComparer.Ordinal).Any())
            {
                throw new SeedException(
                    "Labs CSV header must contain exactly: department_code, department_name, lab_code, lab_short_code, lab_name, location.");
            }

            var columns = normalizedHeaders
                .Select((header, index) => (header, index))
                .ToDictionary(column => column.header, column => column.index, StringComparer.Ordinal);
            var labs = new List<SeedLab>();
            var labCodes = new HashSet<string>(StringComparer.Ordinal);
            var shortCodes = new HashSet<string>(StringComparer.Ordinal);
            var departmentNames = new Dictionary<string, string>(StringComparer.Ordinal);

            while (!parser.EndOfData)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fields = parser.ReadFields();
                if (fields is null || fields.Length == 1 && string.IsNullOrWhiteSpace(fields[0]))
                {
                    continue;
                }

                if (fields.Length != normalizedHeaders.Length)
                {
                    throw new SeedException($"Labs CSV row {parser.LineNumber} must contain exactly six columns.");
                }

                string Value(string key) => fields[columns[key]].Trim();

                var lab = new SeedLab(
                    Value("department_code"),
                    Value("department_name"),
                    Value("lab_code"),
                    Value("lab_short_code"),
                    Value("lab_name"),
                    Value("location"));

                if (new[]
                    {
                        lab.DepartmentCode,
                        lab.DepartmentName,
                        lab.LabCode,
                        lab.LabShortCode,
                        lab.LabName,
                        lab.Location
                    }.Any(string.IsNullOrWhiteSpace))
                {
                    throw new SeedException($"Labs CSV row {parser.LineNumber} contains a required blank value.");
                }

                if (!labCodes.Add(lab.LabCode))
                {
                    throw new SeedException($"Labs CSV contains duplicate lab_code '{lab.LabCode}'.");
                }

                if (!shortCodes.Add(lab.LabShortCode))
                {
                    throw new SeedException($"Labs CSV contains duplicate lab_short_code '{lab.LabShortCode}'.");
                }

                if (departmentNames.TryGetValue(lab.DepartmentCode, out var departmentName) &&
                    !string.Equals(departmentName, lab.DepartmentName, StringComparison.Ordinal))
                {
                    throw new SeedException(
                        $"Department code '{lab.DepartmentCode}' maps to more than one department name.");
                }

                departmentNames[lab.DepartmentCode] = lab.DepartmentName;
                labs.Add(lab);
            }

            if (labs.Count == 0)
            {
                throw new SeedException("Labs CSV must contain at least one lab.");
            }

            return labs;
        }
        catch (MalformedLineException exception)
        {
            throw new SeedException($"Labs CSV contains malformed data at line {exception.LineNumber}.", exception);
        }
        catch (DecoderFallbackException exception)
        {
            throw new SeedException("Labs CSV must be valid UTF-8.", exception);
        }
    }

    private async Task SeedDepartmentsAndLabsAsync(
        IReadOnlyCollection<SeedLab> seedLabs,
        bool requireExistingValuesToMatch,
        CancellationToken cancellationToken)
    {
        var departmentsByCode = await db.Departments.ToDictionaryAsync(
            department => department.Code,
            StringComparer.Ordinal,
            cancellationToken);
        foreach (var seedDepartment in seedLabs
                     .GroupBy(lab => lab.DepartmentCode, StringComparer.Ordinal)
                     .Select(group => group.First()))
        {
            if (departmentsByCode.TryGetValue(seedDepartment.DepartmentCode, out var department))
            {
                if (requireExistingValuesToMatch &&
                    !string.Equals(department.Name, seedDepartment.DepartmentName, StringComparison.Ordinal))
                {
                    throw new SeedException(
                        $"Existing department '{department.Code}' has a different name from the seed CSV.");
                }

                continue;
            }

            department = new Department
            {
                Code = seedDepartment.DepartmentCode,
                Name = seedDepartment.DepartmentName
            };
            departmentsByCode.Add(department.Code, department);
            db.Departments.Add(department);
        }

        var existingLabs = await db.Labs.ToDictionaryAsync(lab => lab.Code, StringComparer.Ordinal, cancellationToken);
        foreach (var seedLab in seedLabs)
        {
            if (existingLabs.ContainsKey(seedLab.LabCode))
            {
                continue;
            }

            var department = departmentsByCode[seedLab.DepartmentCode];
            var lab = new Lab
            {
                DepartmentId = department.Id,
                Code = seedLab.LabCode,
                ShortCode = seedLab.LabShortCode,
                Name = seedLab.LabName,
                Location = seedLab.Location
            };
            existingLabs.Add(lab.Code, lab);
            db.Labs.Add(lab);
        }
    }

    private async Task SeedDevelopmentDataAsync(
        IReadOnlyList<SeedLab> seedLabs,
        string superAdminEmail,
        CancellationToken cancellationToken)
    {
        await EnsureGlobalSettingsAsync(cancellationToken);
        await EnsureUnitsAsync(cancellationToken);

        var seededLabs = await db.Labs.ToDictionaryAsync(lab => lab.Code, StringComparer.Ordinal, cancellationToken);
        var developmentLab = seededLabs[seedLabs[0].LabCode];
        var developmentDepartment = await db.Departments.SingleAsync(
            department => department.Id == developmentLab.DepartmentId,
            cancellationToken);

        var superAdmin = await EnsureStaffUserAsync(
            superAdminEmail,
            "Development SuperAdmin",
            isSuperAdmin: true,
            cancellationToken);
        var departmentHead = await EnsureStaffUserAsync(
            $"seed.department-head{DevFixtureEmailSuffix}",
            "Seed Department Head",
            isSuperAdmin: false,
            cancellationToken);
        await EnsureDepartmentRoleAsync(departmentHead.Id, developmentDepartment.Id, cancellationToken);

        var incharge = await EnsureStaffUserAsync(
            $"seed.incharge{DevFixtureEmailSuffix}",
            "Seed Lab Incharge",
            isSuperAdmin: false,
            cancellationToken);
        var instructor = await EnsureStaffUserAsync(
            $"seed.instructor{DevFixtureEmailSuffix}",
            "Seed Lab Instructor",
            isSuperAdmin: false,
            cancellationToken);
        var attendant = await EnsureStaffUserAsync(
            $"seed.attendant{DevFixtureEmailSuffix}",
            "Seed Lab Attendant",
            isSuperAdmin: false,
            cancellationToken);
        await EnsureLabRoleAsync(incharge.Id, developmentLab.Id, LabRole.LabIncharge, cancellationToken);
        await EnsureLabRoleAsync(instructor.Id, developmentLab.Id, LabRole.LabInstructor, cancellationToken);
        await EnsureLabRoleAsync(attendant.Id, developmentLab.Id, LabRole.LabAttendant, cancellationToken);

        for (var index = 1; index <= 3; index++)
        {
            await EnsureStudentAsync(index, cancellationToken);
        }

        var locations = await EnsureDevelopmentLocationsAsync(developmentLab.Id, cancellationToken);
        foreach (var seedLab in seedLabs)
        {
            var lab = seededLabs[seedLab.LabCode];
            var department = await db.Departments.SingleAsync(
                value => value.Id == lab.DepartmentId,
                cancellationToken);
            for (var index = 1; index <= 2; index++)
            {
                var courseCode = $"SEED-{lab.ShortCode}-{index}";
                var course = await EnsureCourseAsync(
                    courseCode,
                    $"{lab.Name} Course {index}",
                    department.Code,
                    department.Id,
                    cancellationToken);
                await EnsureCourseMappingAsync(lab.Id, course.Id, cancellationToken);
            }
        }

        await EnsureOpeningItemsAsync(developmentLab, developmentDepartment.Id, locations, cancellationToken);
    }

    private async Task EnsureGlobalSettingsAsync(CancellationToken cancellationToken)
    {
        if (!db.LabSettings.Local.Any(setting => setting.LabId is null) &&
            !await db.LabSettings.AnyAsync(setting => setting.LabId == null, cancellationToken))
        {
            db.LabSettings.Add(new LabSettings { LabId = null });
        }
    }

    private async Task EnsureUnitsAsync(CancellationToken cancellationToken)
    {
        var existingCodes = await db.Units
            .Select(unit => unit.Code)
            .ToHashSetAsync(StringComparer.Ordinal, cancellationToken);
        existingCodes.UnionWith(db.Units.Local.Select(unit => unit.Code));
        foreach (var unit in UnitData)
        {
            if (existingCodes.Add(unit.Code))
            {
                db.Units.Add(new Unit
                {
                    Code = unit.Code,
                    Label = unit.Label,
                    AllowsFraction = unit.AllowsFraction
                });
            }
        }
    }

    private async Task<StaffUser> EnsureStaffUserAsync(
        string email,
        string fullName,
        bool isSuperAdmin,
        CancellationToken cancellationToken)
    {
        var user = await db.StaffUsers.SingleOrDefaultAsync(value => value.Email == email, cancellationToken);
        if (user is null)
        {
            user = NewStaffUser(email, fullName, isSuperAdmin);
            db.StaffUsers.Add(user);
        }
        else if (isSuperAdmin)
        {
            user.IsSuperAdmin = true;
        }

        return user;
    }

    private static StaffUser NewStaffUser(string email, string fullName, bool isSuperAdmin) =>
        new()
        {
            Email = email,
            FullName = fullName,
            IsSuperAdmin = isSuperAdmin
        };

    private async Task EnsureDepartmentRoleAsync(
        Guid userId,
        Guid departmentId,
        CancellationToken cancellationToken)
    {
        if (!await db.StaffDepartmentRoles.AnyAsync(
                role => role.UserId == userId &&
                        role.DepartmentId == departmentId &&
                        role.Role == DepartmentRole.DepartmentHead,
                cancellationToken))
        {
            db.StaffDepartmentRoles.Add(new StaffDepartmentRole
            {
                UserId = userId,
                DepartmentId = departmentId,
                Role = DepartmentRole.DepartmentHead
            });
        }
    }

    private async Task EnsureLabRoleAsync(
        Guid userId,
        Guid labId,
        LabRole role,
        CancellationToken cancellationToken)
    {
        var existingRole = await db.StaffLabRoles.FindAsync([userId, labId], cancellationToken);
        if (existingRole is null)
        {
            db.StaffLabRoles.Add(new StaffLabRole { UserId = userId, LabId = labId, Role = role });
        }
        else if (existingRole.Role != role)
        {
            throw new SeedException(
                $"Seed user '{userId}' already has a different role in lab '{labId}'.");
        }
    }

    private async Task EnsureStudentAsync(int index, CancellationToken cancellationToken)
    {
        var rollNo = index.ToString("D10", CultureInfo.InvariantCulture);
        if (await db.Students.AnyAsync(student => student.RollNo == rollNo, cancellationToken))
        {
            return;
        }

        db.Students.Add(new Student
        {
            RollNo = rollNo,
            Email = $"seed.student{index}{DevFixtureEmailSuffix}",
            FullName = $"Seed Student {index}",
            Program = "Engineering",
            Batch = "2026",
            Semester = 1
        });
    }

    private async Task<Dictionary<string, StorageLocation>> EnsureDevelopmentLocationsAsync(
        Guid labId,
        CancellationToken cancellationToken)
    {
        var locationCodes = new[] { "ALM01", "SHF01", "SHF02", "BOX01", "BOX02" };
        var locations = await db.StorageLocations
            .Where(location => locationCodes.Contains(location.Code))
            .ToDictionaryAsync(location => location.Code, StringComparer.Ordinal, cancellationToken);

        StorageLocation Ensure(
            string code,
            StorageLocationLevel level,
            Guid? parentId)
        {
            if (locations.TryGetValue(code, out var found))
            {
                return found;
            }

            var location = new StorageLocation
            {
                LabId = labId,
                Code = code,
                Level = level,
                ParentId = parentId
            };
            locations.Add(code, location);
            db.StorageLocations.Add(location);
            return location;
        }

        var almirah = Ensure("ALM01", StorageLocationLevel.Almirah, null);
        var shelfOne = Ensure("SHF01", StorageLocationLevel.Shelf, almirah.Id);
        var shelfTwo = Ensure("SHF02", StorageLocationLevel.Shelf, almirah.Id);
        Ensure("BOX01", StorageLocationLevel.Box, shelfOne.Id);
        Ensure("BOX02", StorageLocationLevel.Box, shelfTwo.Id);
        return locations;
    }

    private async Task<Course> EnsureCourseAsync(
        string courseCode,
        string courseName,
        string vertical,
        Guid departmentId,
        CancellationToken cancellationToken)
    {
        var course = await db.Courses.SingleOrDefaultAsync(
            value => value.CourseCode == courseCode,
            cancellationToken);
        if (course is not null)
        {
            return course;
        }

        course = new Course
        {
            CourseCode = courseCode,
            CourseName = courseName,
            Vertical = vertical,
            DepartmentId = departmentId
        };
        db.Courses.Add(course);
        return course;
    }

    private async Task EnsureCourseMappingAsync(
        Guid labId,
        Guid courseId,
        CancellationToken cancellationToken)
    {
        if (!await db.LabCourseMappings.AnyAsync(
                mapping => mapping.LabId == labId && mapping.CourseId == courseId,
                cancellationToken))
        {
            db.LabCourseMappings.Add(new LabCourseMapping { LabId = labId, CourseId = courseId });
        }
    }

    private async Task EnsureOpeningItemsAsync(
        Lab lab,
        Guid departmentId,
        IReadOnlyDictionary<string, StorageLocation> locations,
        CancellationToken cancellationToken)
    {
        var ledgerWriter = new LedgerWriter(db);
        var itemSeeds = new[]
        {
            new SeedItem("IOT01-DSO-TBS1102", "Tektronix 100 MHz DSO", ItemKind.Returnable,
                ItemTracking.Serialised, "pcs", "Test & Measurement", "BOX01", 20m, "DSO-TEK"),
            new SeedItem("IOT01-ESP32-WROOM", "ESP32 dev board", ItemKind.Returnable,
                ItemTracking.Bulk, "pcs", "Embedded Systems", "BOX02", 50m, null),
            new SeedItem("IOT01-SOLDER-6040", "Solder wire 0.8 mm", ItemKind.Consumable,
                ItemTracking.Bulk, "m", "Consumables", "BOX01", 500m, null),
            new SeedItem("IOT01-RES-10K", "Resistor 10k 1/4 W", ItemKind.Consumable,
                ItemTracking.Bulk, "pcs", "Electronics", "BOX02", 1000m, null)
        };

        foreach (var seed in itemSeeds)
        {
            var item = await db.Items.SingleOrDefaultAsync(
                value => value.LabId == lab.Id && value.Sku == seed.Sku,
                cancellationToken);
            if (item is not null)
            {
                var hasOpeningBalance = await db.StockLedger.AnyAsync(
                    entry => entry.ItemId == item.Id &&
                             entry.Action == StockAction.OpeningBalance &&
                             entry.ReferenceType == "Seed",
                    cancellationToken);
                if (!hasOpeningBalance)
                {
                    throw new SeedException(
                        $"Existing seeded item '{seed.Sku}' has no opening-balance ledger entry.");
                }
            }
            else
            {
                item = new Item
                {
                    LabId = lab.Id,
                    Sku = seed.Sku,
                    Name = seed.Name,
                    Category = seed.Category,
                    Kind = seed.Kind,
                    Tracking = seed.Tracking,
                    UnitCode = seed.UnitCode,
                    LocationId = locations[seed.LocationCode].Id
                };
                db.Items.Add(item);
                if (seed.Quantity <= 0)
                {
                    throw new SeedException("An opening balance must be greater than zero.");
                }

                var delta = StockMath.GoodsReceipt(seed.Quantity);
                await ledgerWriter.ApplyAsync(
                    item,
                    unit: null,
                    StockAction.OpeningBalance,
                    delta.Total,
                    delta.Available,
                    "Seed",
                    Guid.CreateVersion7(),
                    departmentId,
                    notes: seed.Sku,
                    cancellationToken: cancellationToken);
            }

            if (seed.AssetTagPrefix is not null)
            {
                await EnsureAssetUnitsAsync(item, seed.AssetTagPrefix, cancellationToken);
            }
        }
    }

    private async Task EnsureAssetUnitsAsync(
        Item item,
        string tagPrefix,
        CancellationToken cancellationToken)
    {
        for (var index = 1; index <= 20; index++)
        {
            var assetTag = $"{tagPrefix}-{index:D4}";
            var assetUnit = await db.AssetUnits.SingleOrDefaultAsync(
                value => value.AssetTag == assetTag,
                cancellationToken);
            if (assetUnit is null)
            {
                db.AssetUnits.Add(new AssetUnit
                {
                    ItemId = item.Id,
                    LabId = item.LabId,
                    AssetTag = assetTag
                });
            }
            else if (assetUnit.ItemId != item.Id || assetUnit.LabId != item.LabId)
            {
                throw new SeedException($"Asset tag '{assetTag}' is already assigned to another item.");
            }
        }
    }

    private sealed record SeedLab(
        string DepartmentCode,
        string DepartmentName,
        string LabCode,
        string LabShortCode,
        string LabName,
        string Location);

    private sealed record SeedItem(
        string Sku,
        string Name,
        ItemKind Kind,
        ItemTracking Tracking,
        string UnitCode,
        string Category,
        string LocationCode,
        decimal Quantity,
        string? AssetTagPrefix);
}
