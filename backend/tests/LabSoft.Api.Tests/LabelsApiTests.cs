using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Testcontainers.PostgreSql;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Geometry;
using ZXing;
using ZXing.Common;
using ZXing.OneD;
using ZXing.QrCode;

namespace LabSoft.Api.Tests;

public sealed class LabelsApiTests : IAsyncLifetime
{
    private const double PointsPerMillimetre = 72.0 / 25.4;

    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
        .WithDatabase("labsoft")
        .WithUsername("labsoft_owner")
        .WithPassword("labsoft_test_password")
        .Build();
    private readonly RSA rsa = RSA.Create(2048);

    private readonly Guid departmentId = Guid.CreateVersion7();
    private readonly Guid labAId = Guid.CreateVersion7();
    private readonly Guid labBId = Guid.CreateVersion7();
    private readonly Guid inchargeId = Guid.CreateVersion7();
    private readonly Guid instructorId = Guid.CreateVersion7();
    private readonly Guid outsiderId = Guid.CreateVersion7();
    private readonly Guid studentId = Guid.CreateVersion7();

    private readonly Guid[] itemIds = Enumerable.Range(0, 5).Select(_ => Guid.CreateVersion7()).ToArray();
    private readonly Guid[] assetIds = Enumerable.Range(0, 5).Select(_ => Guid.CreateVersion7()).ToArray();
    private readonly Guid[] locationIds = Enumerable.Range(0, 5).Select(_ => Guid.CreateVersion7()).ToArray();
    private readonly Guid foreignItemId = Guid.CreateVersion7();
    private readonly Guid foreignAssetId = Guid.CreateVersion7();
    private readonly Guid foreignLocationId = Guid.CreateVersion7();

    private WebApplicationFactory<Program> factory = null!;

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        var ownerConnection = postgres.GetConnectionString();
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(ownerConnection)
            .UseSnakeCaseNamingConvention()
            .Options;

        await using (var db = new AppDbContext(dbOptions))
        {
            await db.Database.MigrateAsync();
            await db.Database.ExecuteSqlRawAsync("ALTER ROLE labsoft_app WITH PASSWORD 'labsoft_test_password'");

            db.Units.AddRange(
                new Unit { Code = "pcs", Label = "pieces", AllowsFraction = false },
                new Unit { Code = "m", Label = "metres", AllowsFraction = true });
            db.Departments.Add(new Department { Id = departmentId, Code = "IOT", Name = "IoT & Embedded" });
            db.Labs.AddRange(
                new Lab { Id = labAId, DepartmentId = departmentId, Code = "IOT-01", ShortCode = "IOT01", Name = "IoT Lab", Location = "Turing Block" },
                new Lab { Id = labBId, DepartmentId = departmentId, Code = "IOT-02", ShortCode = "IOT02", Name = "Robotics Lab", Location = "Newton Block" });
            db.LabSettings.Add(new LabSettings());
            db.StaffUsers.AddRange(
                new StaffUser { Id = inchargeId, Email = "incharge@chitkara.edu.in", FullName = "Lab Incharge" },
                new StaffUser { Id = instructorId, Email = "instructor@chitkara.edu.in", FullName = "Lab Instructor" },
                new StaffUser { Id = outsiderId, Email = "outsider@chitkara.edu.in", FullName = "Outsider Staff" });
            db.StaffLabRoles.AddRange(
                new StaffLabRole { UserId = inchargeId, LabId = labAId, Role = LabRole.LabIncharge },
                new StaffLabRole { UserId = instructorId, LabId = labAId, Role = LabRole.LabInstructor },
                new StaffLabRole { UserId = outsiderId, LabId = labBId, Role = LabRole.LabIncharge });
            db.Students.Add(new Student
            {
                Id = studentId,
                RollNo = "2110990001",
                Email = "student@chitkara.edu.in",
                FullName = "Sample Student",
                Program = "BE CSE",
                Batch = "2026"
            });

            db.StorageLocations.AddRange(
                new StorageLocation { Id = locationIds[0], LabId = labAId, Level = StorageLocationLevel.Almirah, Code = "IOT01-ALM01", Description = "Main Cabinet" },
                new StorageLocation { Id = locationIds[1], LabId = labAId, Level = StorageLocationLevel.Shelf, ParentId = locationIds[0], Code = "IOT01-ALM01-SHF01", Description = "Sensors" },
                new StorageLocation { Id = locationIds[2], LabId = labAId, Level = StorageLocationLevel.Box, ParentId = locationIds[1], Code = "IOT01-ALM01-SHF01-BOX01", Description = "ESP32" },
                new StorageLocation { Id = locationIds[3], LabId = labAId, Level = StorageLocationLevel.Shelf, ParentId = locationIds[0], Code = "IOT01-ALM01-SHF02", Description = "Cables" },
                new StorageLocation { Id = locationIds[4], LabId = labAId, Level = StorageLocationLevel.Box, ParentId = locationIds[3], Code = "IOT01-ALM01-SHF02-BOX04", Description = "Probes" },
                new StorageLocation { Id = foreignLocationId, LabId = labBId, Level = StorageLocationLevel.Almirah, Code = "IOT02-ALM01", Description = "Foreign" });

            var skus = new[]
            {
                "IOT01-ESP32-WROOM",
                "IOT01-SOLDER-6040",
                "IOT01-DHT22-SENS",
                "IOT01-RPI5-8GB",
                "IOT01-DSO-TEK"
            };
            var names = new[]
            {
                "ESP32-WROOM-32 Dev Board",
                "60/40 Rosin Core Solder",
                "DHT22 Sensor",
                "Raspberry Pi 5 8GB",
                "Tektronix TBS1052C DSO"
            };
            for (var i = 0; i < 5; i++)
            {
                db.Items.Add(new Item
                {
                    Id = itemIds[i],
                    LabId = labAId,
                    Sku = skus[i],
                    Name = names[i],
                    Category = "Hardware",
                    Kind = i == 1 ? ItemKind.Consumable : ItemKind.Returnable,
                    Tracking = i == 4 ? ItemTracking.Serialised : ItemTracking.Bulk,
                    UnitCode = i == 1 ? "m" : "pcs",
                    LocationId = locationIds[i % 5]
                });
            }
            db.Items.Add(new Item
            {
                Id = foreignItemId,
                LabId = labBId,
                Sku = "IOT02-FOREIGN-01",
                Name = "Foreign Item",
                Category = "Hardware",
                Kind = ItemKind.Returnable,
                Tracking = ItemTracking.Serialised,
                UnitCode = "pcs"
            });

            var assetTags = new[]
            {
                "DSO-TEK-0007",
                "DSO-TEK-0008",
                "PSU-RIG-0014",
                "FGEN-SIG-0003",
                "DMM-FLU-0021"
            };
            for (var i = 0; i < 5; i++)
            {
                db.AssetUnits.Add(new AssetUnit
                {
                    Id = assetIds[i],
                    ItemId = itemIds[4],
                    LabId = labAId,
                    AssetTag = assetTags[i],
                    SerialNo = $"SN-00{i + 1}",
                    Status = AssetUnitStatus.Available
                });
            }
            db.AssetUnits.Add(new AssetUnit
            {
                Id = foreignAssetId,
                ItemId = foreignItemId,
                LabId = labBId,
                AssetTag = "FOR-0001",
                Status = AssetUnitStatus.Available
            });

            await db.SaveChangesAsync();
        }

        var applicationConnection = new NpgsqlConnectionStringBuilder(ownerConnection)
        {
            Username = "labsoft_app",
            Password = "labsoft_test_password"
        }.ConnectionString;
        var configuration = new OpenIdConnectConfiguration();
        configuration.SigningKeys.Add(new RsaSecurityKey(rsa) { KeyId = "test-key" });

        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Db"] = applicationConnection,
                ["Google:ClientIds:0"] = "web-client",
                ["Authentication:GoogleHostedDomain"] = "chitkara.edu.in"
            }));
            builder.ConfigureServices(services =>
            {
                services.Remove(services.Single(descriptor => descriptor.ImplementationType == typeof(LabSoft.WebApi.OutboxScheduler)));
                services.RemoveAll<IConfigurationManager<OpenIdConnectConfiguration>>();
                services.AddSingleton<IConfigurationManager<OpenIdConnectConfiguration>>(new TestDiscovery(configuration));
            });
        });
    }

    public async Task DisposeAsync()
    {
        await factory.DisposeAsync();
        rsa.Dispose();
        await postgres.DisposeAsync();
    }

    [Fact]
    public async Task GenerateLabels_ReturnsScannablePdfsFor15SampleLabels_InThermalAndA4Formats()
    {
        using var incharge = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(incharge, IssueToken("incharge@chitkara.edu.in", "sub-incharge"))).StatusCode);

        var body = new
        {
            itemIds,
            assetIds,
            locationIds,
            format = "50x25"
        };

        // Works without Idempotency-Key (read-only PDF) and also when Idempotency-Key is supplied.
        using var thermalResponse = await PostWithCsrf(incharge, "/api/labels", body, includeIdempotencyKey: false);
        Assert.Equal(HttpStatusCode.OK, thermalResponse.StatusCode);
        Assert.Equal("application/pdf", thermalResponse.Content.Headers.ContentType?.MediaType);
        var thermalPdf = await thermalResponse.Content.ReadAsByteArrayAsync();

        using var a4Response = await PostWithCsrf(incharge, "/api/labels", new
        {
            itemIds,
            assetIds,
            locationIds,
            format = "a4"
        }, includeIdempotencyKey: true);
        Assert.Equal(HttpStatusCode.OK, a4Response.StatusCode);
        Assert.Equal("application/pdf", a4Response.Content.Headers.ContentType?.MediaType);
        var a4Pdf = await a4Response.Content.ReadAsByteArrayAsync();

        var expectedPayloads = new[]
        {
            "LS1:I:IOT01-ESP32-WROOM",
            "LS1:I:IOT01-SOLDER-6040",
            "LS1:I:IOT01-DHT22-SENS",
            "LS1:I:IOT01-RPI5-8GB",
            "LS1:I:IOT01-DSO-TEK",
            "LS1:A:DSO-TEK-0007",
            "LS1:A:DSO-TEK-0008",
            "LS1:A:PSU-RIG-0014",
            "LS1:A:FGEN-SIG-0003",
            "LS1:A:DMM-FLU-0021",
            "LS1:L:IOT01-ALM01",
            "LS1:L:IOT01-ALM01-SHF01",
            "LS1:L:IOT01-ALM01-SHF01-BOX01",
            "LS1:L:IOT01-ALM01-SHF02",
            "LS1:L:IOT01-ALM01-SHF02-BOX04"
        };

        using (var doc50x25 = PdfDocument.Open(thermalPdf))
        {
            Assert.Equal(15, doc50x25.NumberOfPages);
            for (var i = 0; i < expectedPayloads.Length; i++)
            {
                var page = doc50x25.GetPage(i + 1);
                var (qr, code128) = DecodeCellBarcodes(page, new PdfRectangle(0, 0, page.Width, page.Height), isCompact: false);
                Assert.Equal(expectedPayloads[i], qr);
                Assert.Equal(expectedPayloads[i], code128);
            }
        }

        using (var docA4 = PdfDocument.Open(a4Pdf))
        {
            Assert.Equal(1, docA4.NumberOfPages);
            var page = docA4.GetPage(1);
            for (var i = 0; i < expectedPayloads.Length; i++)
            {
                var (qr, code128) = DecodeCellBarcodes(page, GetA4CellBounds(page.Height, i), isCompact: true);
                Assert.Equal(expectedPayloads[i], qr);
                Assert.Equal(expectedPayloads[i], code128);

                // Verify every decoded label resolves through /api/labs/{labId}/scan/{code}.
                using var scanResponse = await incharge.GetAsync($"/api/labs/{labAId}/scan/{Uri.EscapeDataString(qr)}");
                Assert.Equal(HttpStatusCode.OK, scanResponse.StatusCode);
                var json = await scanResponse.Content.ReadFromJsonAsync<JsonElement>();
                var expectedType = i < 5 ? "item" : i < 10 ? "asset" : "location";
                Assert.Equal(expectedType, json.GetProperty("type").GetString());
            }
        }
    }

    [Fact]
    public async Task GenerateLabels_EnforcesCsrfValidationRlsAndPermissions()
    {
        using var anonymous = CreateClient();
        using var anonResp = await anonymous.PostAsJsonAsync("/api/labels", new { itemIds = new[] { itemIds[0] }, format = "50x25" });
        Assert.Equal(HttpStatusCode.Unauthorized, anonResp.StatusCode);

        using var incharge = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(incharge, IssueToken("incharge@chitkara.edu.in", "sub-incharge"))).StatusCode);

        // CSRF still applies even though idempotency is skipped.
        using var noCsrfResp = await incharge.PostAsJsonAsync("/api/labels", new { itemIds = new[] { itemIds[0] }, format = "50x25" });
        Assert.Equal(HttpStatusCode.BadRequest, noCsrfResp.StatusCode);

        // Validation errors.
        using var emptyResp = await PostWithCsrf(incharge, "/api/labels", new { itemIds = Array.Empty<Guid>(), format = "50x25" });
        Assert.Equal(HttpStatusCode.BadRequest, emptyResp.StatusCode);
        using var badFormatResp = await PostWithCsrf(incharge, "/api/labels", new { itemIds = new[] { itemIds[0] }, format = "letter" });
        Assert.Equal(HttpStatusCode.BadRequest, badFormatResp.StatusCode);

        // RLS hides foreign lab resources (404).
        using var foreignItemResp = await PostWithCsrf(incharge, "/api/labels", new { itemIds = new[] { foreignItemId }, format = "50x25" });
        Assert.Equal(HttpStatusCode.NotFound, foreignItemResp.StatusCode);
        using var foreignAssetResp = await PostWithCsrf(incharge, "/api/labels", new { assetIds = new[] { foreignAssetId }, format = "50x25" });
        Assert.Equal(HttpStatusCode.NotFound, foreignAssetResp.StatusCode);
        using var foreignLocResp = await PostWithCsrf(incharge, "/api/labels", new { locationIds = new[] { foreignLocationId }, format = "50x25" });
        Assert.Equal(HttpStatusCode.NotFound, foreignLocResp.StatusCode);

        // Instructor can read lab A but lacks ItemsEdit (403).
        using var instructor = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(instructor, IssueToken("instructor@chitkara.edu.in", "sub-instructor"))).StatusCode);
        using var instructorResp = await PostWithCsrf(instructor, "/api/labels", new { itemIds = new[] { itemIds[0] }, format = "50x25" });
        Assert.Equal(HttpStatusCode.Forbidden, instructorResp.StatusCode);

        // Outsider cannot read lab A under RLS (404).
        using var outsider = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(outsider, IssueToken("outsider@chitkara.edu.in", "sub-outsider"))).StatusCode);
        using var outsiderResp = await PostWithCsrf(outsider, "/api/labels", new { itemIds = new[] { itemIds[0] }, format = "50x25" });
        Assert.Equal(HttpStatusCode.NotFound, outsiderResp.StatusCode);

        // Student is forbidden (403).
        using var student = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(student, IssueToken("student@chitkara.edu.in", "sub-student"))).StatusCode);
        using var studentResp = await PostWithCsrf(student, "/api/labels", new { itemIds = new[] { itemIds[0] }, format = "50x25" });
        Assert.Equal(HttpStatusCode.Forbidden, studentResp.StatusCode);
    }

    private static PdfRectangle GetA4CellBounds(double pageHeightPt, int slot)
    {
        var row = slot / 5;
        var col = slot % 5;
        var left = (4.75 + col * (38.1 + 2.5)) * PointsPerMillimetre;
        var width = 38.1 * PointsPerMillimetre;
        var topFromTop = (10.7 + row * 21.2) * PointsPerMillimetre;
        var height = 21.2 * PointsPerMillimetre;
        var top = pageHeightPt - topFromTop;
        var bottom = top - height;
        return new PdfRectangle(left, bottom, left + width, top);
    }

    private static (string QrText, string Code128Text) DecodeCellBarcodes(
        UglyToad.PdfPig.Content.Page page,
        PdfRectangle cell,
        bool isCompact)
    {
        var splitX = cell.Left + (isCompact ? 12.9 : 19.8) * PointsPerMillimetre;
        var qrRegion = new PdfRectangle(cell.Left, cell.Bottom, splitX, cell.Top);
        var codeRegion = new PdfRectangle(splitX, cell.Bottom, cell.Right, cell.Top);

        var filledRectangles = page.Paths
            .Where(path => path.IsFilled && !path.IsClipping)
            .SelectMany(path => path)
            .Select(subpath => subpath.GetBoundingRectangle())
            .Where(rect => rect is not null)
            .Select(rect => rect!.Value)
            .ToArray();

        var qrLuminance = RasterizeRegion(filledRectangles, qrRegion, dpi: 600.0);
        var codeLuminance = RasterizeRegion(filledRectangles, codeRegion, dpi: 2400.0);

        var qrResult = new QRCodeReader().decode(new BinaryBitmap(new HybridBinarizer(qrLuminance)));
        var code128Result = new Code128Reader().decode(new BinaryBitmap(new GlobalHistogramBinarizer(codeLuminance)));

        Assert.NotNull(qrResult);
        Assert.NotNull(code128Result);
        return (qrResult.Text, code128Result.Text);
    }

    private static ByteArrayLuminanceSource RasterizeRegion(
        IReadOnlyList<PdfRectangle> filledRectangles,
        PdfRectangle region,
        double dpi)
    {
        var scale = dpi / 72.0;
        var width = Math.Max(1, (int)Math.Ceiling(region.Width * scale));
        var height = Math.Max(1, (int)Math.Ceiling(region.Height * scale));
        var pixels = new byte[width * height];
        Array.Fill(pixels, (byte)255);

        foreach (var rect in filledRectangles)
        {
            if (rect.Right <= region.Left || rect.Left >= region.Right ||
                rect.Top <= region.Bottom || rect.Bottom >= region.Top)
            {
                continue;
            }

            var x0 = Math.Clamp((int)Math.Round((rect.Left - region.Left) * scale), 0, width);
            var x1 = Math.Clamp((int)Math.Round((rect.Right - region.Left) * scale), 0, width);
            var y0 = Math.Clamp((int)Math.Round((region.Top - rect.Top) * scale), 0, height);
            var y1 = Math.Clamp((int)Math.Round((region.Top - rect.Bottom) * scale), 0, height);

            for (var y = y0; y < y1; y++)
            {
                var rowOffset = y * width;
                for (var x = x0; x < x1; x++)
                {
                    pixels[rowOffset + x] = 0;
                }
            }
        }

        return new ByteArrayLuminanceSource(pixels, width, height);
    }

    private static async Task<HttpResponseMessage> PostWithCsrf(
        HttpClient client,
        string path,
        object body,
        bool includeIdempotencyKey = true)
    {
        var antiforgery = await client.GetFromJsonAsync<AntiforgeryResponse>("/api/antiforgery");
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add("X-CSRF-TOKEN", antiforgery!.RequestToken);
        if (includeIdempotencyKey)
        {
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        }

        return await client.SendAsync(request);
    }

    private HttpClient CreateClient() => factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
        HandleCookies = true
    });

    private Task<HttpResponseMessage> Login(HttpClient client, string token) =>
        client.PostAsJsonAsync("/api/auth/google", new { idToken = token });

    private string IssueToken(string email, string subject)
    {
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = "https://accounts.google.com",
            Audience = "web-client",
            IssuedAt = DateTime.UtcNow.AddMinutes(-2),
            NotBefore = DateTime.UtcNow.AddMinutes(-2),
            Expires = DateTime.UtcNow.AddMinutes(10),
            Subject = new ClaimsIdentity([
                new Claim("sub", subject),
                new Claim("email", email),
                new Claim("hd", "chitkara.edu.in"),
                new Claim("email_verified", "true", ClaimValueTypes.Boolean)
            ]),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = "test-key" }, SecurityAlgorithms.RsaSha256)
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    private sealed record AntiforgeryResponse(string RequestToken);

    private sealed class ByteArrayLuminanceSource(byte[] pixels, int width, int height)
        : LuminanceSource(width, height)
    {
        public override byte[] Matrix => pixels;

        public override byte[] getRow(int y, byte[] row)
        {
            if (row is null || row.Length < Width)
            {
                row = new byte[Width];
            }

            Array.Copy(pixels, y * Width, row, 0, Width);
            return row;
        }
    }

    private sealed class TestDiscovery(OpenIdConnectConfiguration configuration) : IConfigurationManager<OpenIdConnectConfiguration>
    {
        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel) => Task.FromResult(configuration);
        public void RequestRefresh() { }
    }
}
