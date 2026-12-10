using System.Text;
using LabSoft.Infrastructure.Labels;
using PdfSharp.Pdf;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Geometry;
using PdfPigRectangle = UglyToad.PdfPig.Core.PdfRectangle;
using ZXing;
using ZXing.Common;
using ZXing.OneD;
using ZXing.QrCode;

namespace LabSoft.Integration.Tests;

public sealed class LabelsPdfTests
{
    private const double PointsPerMillimetre = 72.0 / 25.4;

    private static readonly IReadOnlyList<LabelSpec> Sample15Labels =
    [
        // 5 Item labels (LS1:I:<sku>)
        new("LS1:I:IOT01-ESP32-WROOM", "ESP32-WROOM-32 Dev Board", "IOT01 · IOT01-ALM01-SHF01-BOX01", "LS1:I:IOT01-ESP32-WROOM"),
        new("LS1:I:IOT01-SOLDER-6040", "60/40 Rosin Core Solder", "IOT01 · m", "LS1:I:IOT01-SOLDER-6040"),
        new("LS1:I:IOT01-DHT22-SENS", "DHT22 Temp/Humidity Sensor", "IOT01 · IOT01-ALM01-SHF01-BOX02", "LS1:I:IOT01-DHT22-SENS"),
        new("LS1:I:IOT01-RPI5-8GB", "Raspberry Pi 5 8GB", "IOT01 · pcs", "LS1:I:IOT01-RPI5-8GB"),
        new("LS1:I:IOT01-JUMPER-MM", "Jumper Wires M-M (40 pin)", "IOT01 · pcs", "LS1:I:IOT01-JUMPER-MM"),

        // 5 Asset labels (LS1:A:<asset_tag>)
        new("LS1:A:DSO-TEK-0007", "Tektronix TBS1052C DSO", "IOT01 · S/N TEK-2026-007", "LS1:A:DSO-TEK-0007"),
        new("LS1:A:DSO-TEK-0008", "Tektronix TBS1052C DSO", "IOT01 · S/N TEK-2026-008", "LS1:A:DSO-TEK-0008"),
        new("LS1:A:PSU-RIG-0014", "Rigol DP832 Power Supply", "IOT01 · S/N RIG-832-014", "LS1:A:PSU-RIG-0014"),
        new("LS1:A:FGEN-SIG-0003", "Siglent SDG1032X Generator", "IOT01 · S/N SIG-103-003", "LS1:A:FGEN-SIG-0003"),
        new("LS1:A:DMM-FLU-0021", "Fluke 87V Multimeter", "IOT01 · S/N FLU-87V-021", "LS1:A:DMM-FLU-0021"),

        // 5 Storage location labels (LS1:L:<loc_code>)
        new("LS1:L:IOT01-ALM01", "Almirah: IOT01-ALM01", "IOT01 · Main Electronics Cabinet", "LS1:L:IOT01-ALM01"),
        new("LS1:L:IOT01-ALM01-SHF01", "Shelf: IOT01-ALM01-SHF01", "IOT01 · Microcontrollers & Sensors", "LS1:L:IOT01-ALM01-SHF01"),
        new("LS1:L:IOT01-ALM01-SHF01-BOX01", "Box: IOT01-ALM01-SHF01-BOX01", "IOT01 · ESP32 & Wi-Fi Modules", "LS1:L:IOT01-ALM01-SHF01-BOX01"),
        new("LS1:L:IOT01-ALM01-SHF02", "Shelf: IOT01-ALM01-SHF02", "IOT01 · Cables & Soldering", "LS1:L:IOT01-ALM01-SHF02"),
        new("LS1:L:IOT01-ALM02-SHF01-BOX04", "Box: IOT01-ALM02-SHF01-BOX04", "IOT01 · Bench Probes", "LS1:L:IOT01-ALM02-SHF01-BOX04")
    ];

    [Fact]
    public void PdfSharpAssemblyVersionStaysOnMit62Line()
    {
        var version = typeof(PdfSharp.Pdf.PdfDocument).Assembly.GetName().Version;
        Assert.NotNull(version);
        Assert.Equal(6, version.Major);
        Assert.True(
            version.Minor < 3,
            $"PDFsharp must stay on 6.2.x (MIT); 6.5.0+ is AGPL-3.0. Found {version}.");
    }

    [Fact]
    public void RenderThermal50x25_Generates15Pages_WithEmbeddedFontAndDecodableQrAndCode128()
    {
        var renderer = new LabelPdfRenderer();
        var pdfBytes = renderer.Render(Sample15Labels, LabelFormat.Thermal50x25);

        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdfBytes, 0, 5), StringComparison.Ordinal);
        AssertEmbeddedRobotoFont(pdfBytes);

        using var document = UglyToad.PdfPig.PdfDocument.Open(pdfBytes);
        Assert.Equal(Sample15Labels.Count, document.NumberOfPages);

        for (var i = 0; i < Sample15Labels.Count; i++)
        {
            var page = document.GetPage(i + 1);
            Assert.InRange(page.Width, 50.0 * PointsPerMillimetre - 0.2, 50.0 * PointsPerMillimetre + 0.2);
            Assert.InRange(page.Height, 25.0 * PointsPerMillimetre - 0.2, 25.0 * PointsPerMillimetre + 0.2);

            var expected = Sample15Labels[i];
            Assert.Contains(expected.Payload, page.Text, StringComparison.Ordinal);
            Assert.All(page.Letters, letter => Assert.Contains("Roboto", letter.FontName, StringComparison.OrdinalIgnoreCase));

            var cell = new PdfPigRectangle(0, 0, page.Width, page.Height);
            var (qrDecoded, code128Decoded) = DecodeCellBarcodes(page, cell, isCompact: false);
            Assert.Equal(expected.Payload, qrDecoded);
            Assert.Equal(expected.Payload, code128Decoded);
        }
    }

    [Fact]
    public void RenderA4MultiUp65_GeneratesSingleSheetFor15Labels_WithDecodableQrAndCode128()
    {
        var renderer = new LabelPdfRenderer();
        var pdfBytes = renderer.Render(Sample15Labels, LabelFormat.A4MultiUp65);

        AssertEmbeddedRobotoFont(pdfBytes);

        using var document = UglyToad.PdfPig.PdfDocument.Open(pdfBytes);
        Assert.Equal(1, document.NumberOfPages);

        var page = document.GetPage(1);
        Assert.InRange(page.Width, 210.0 * PointsPerMillimetre - 0.5, 210.0 * PointsPerMillimetre + 0.5);
        Assert.InRange(page.Height, 297.0 * PointsPerMillimetre - 0.5, 297.0 * PointsPerMillimetre + 0.5);

        for (var i = 0; i < Sample15Labels.Count; i++)
        {
            var expected = Sample15Labels[i];
            Assert.Contains(expected.Payload, page.Text, StringComparison.Ordinal);

            var cell = GetA4CellBounds(page.Height, slot: i);
            var (qrDecoded, code128Decoded) = DecodeCellBarcodes(page, cell, isCompact: true);
            Assert.Equal(expected.Payload, qrDecoded);
            Assert.Equal(expected.Payload, code128Decoded);
        }
    }

    [Fact]
    public void RenderA4MultiUp65_PaginatesAt65LabelsPerSheet()
    {
        var labels = Enumerable.Range(1, 70)
            .Select(index => new LabelSpec(
                $"LS1:I:ITEM-{index:D3}",
                $"Sample Component {index:D3}",
                "IOT01 · pcs",
                $"LS1:I:ITEM-{index:D3}"))
            .ToArray();

        var pdfBytes = new LabelPdfRenderer().Render(labels, LabelFormat.A4MultiUp65);
        using var document = UglyToad.PdfPig.PdfDocument.Open(pdfBytes);

        Assert.Equal(2, document.NumberOfPages);
        Assert.Contains("LS1:I:ITEM-065", document.GetPage(1).Text, StringComparison.Ordinal);
        Assert.DoesNotContain("LS1:I:ITEM-066", document.GetPage(1).Text, StringComparison.Ordinal);
        Assert.Contains("LS1:I:ITEM-066", document.GetPage(2).Text, StringComparison.Ordinal);
        Assert.Contains("LS1:I:ITEM-070", document.GetPage(2).Text, StringComparison.Ordinal);

        var lastCell = GetA4CellBounds(document.GetPage(2).Height, slot: 4);
        var (qrDecoded, code128Decoded) = DecodeCellBarcodes(document.GetPage(2), lastCell, isCompact: true);
        Assert.Equal("LS1:I:ITEM-070", qrDecoded);
        Assert.Equal("LS1:I:ITEM-070", code128Decoded);
    }

    [Fact]
    public void CommittedSamplePdfs_DecodeAll15Labels()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TASKS.md")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var samplesDir = Path.Combine(dir.FullName, "docs", "samples", "labels");
        var thermalPath = Path.Combine(samplesDir, "sample-labels-50x25.pdf");
        var a4Path = Path.Combine(samplesDir, "sample-labels-a4.pdf");

        Assert.True(File.Exists(thermalPath), $"Missing {thermalPath}");
        Assert.True(File.Exists(a4Path), $"Missing {a4Path}");

        using (var thermalDoc = UglyToad.PdfPig.PdfDocument.Open(thermalPath))
        {
            Assert.Equal(Sample15Labels.Count, thermalDoc.NumberOfPages);
            for (var i = 0; i < Sample15Labels.Count; i++)
            {
                var page = thermalDoc.GetPage(i + 1);
                var (qr, code128) = DecodeCellBarcodes(page, new PdfPigRectangle(0, 0, page.Width, page.Height), isCompact: false);
                Assert.Equal(Sample15Labels[i].Payload, qr);
                Assert.Equal(Sample15Labels[i].Payload, code128);
            }
        }

        using (var a4Doc = UglyToad.PdfPig.PdfDocument.Open(a4Path))
        {
            Assert.Equal(1, a4Doc.NumberOfPages);
            var page = a4Doc.GetPage(1);
            for (var i = 0; i < Sample15Labels.Count; i++)
            {
                var (qr, code128) = DecodeCellBarcodes(page, GetA4CellBounds(page.Height, i), isCompact: true);
                Assert.Equal(Sample15Labels[i].Payload, qr);
                Assert.Equal(Sample15Labels[i].Payload, code128);
            }
        }
    }

    private static void AssertEmbeddedRobotoFont(byte[] pdfBytes)
    {
        var ascii = Encoding.Latin1.GetString(pdfBytes);
        Assert.Contains("Roboto", ascii, StringComparison.Ordinal);
        Assert.Contains("/FontFile2", ascii, StringComparison.Ordinal);
    }

    private static PdfPigRectangle GetA4CellBounds(double pageHeightPt, int slot)
    {
        var row = slot / 5;
        var col = slot % 5;
        var left = (4.75 + col * (38.1 + 2.5)) * PointsPerMillimetre;
        var width = 38.1 * PointsPerMillimetre;
        var topFromTop = (10.7 + row * 21.2) * PointsPerMillimetre;
        var height = 21.2 * PointsPerMillimetre;
        var top = pageHeightPt - topFromTop;
        var bottom = top - height;
        return new PdfPigRectangle(left, bottom, left + width, top);
    }

    private static (string QrText, string Code128Text) DecodeCellBarcodes(
        UglyToad.PdfPig.Content.Page page,
        PdfPigRectangle cell,
        bool isCompact)
    {
        var splitX = cell.Left + (isCompact ? 12.9 : 19.8) * PointsPerMillimetre;
        var qrRegion = new PdfPigRectangle(cell.Left, cell.Bottom, splitX, cell.Top);
        var codeRegion = new PdfPigRectangle(splitX, cell.Bottom, cell.Right, cell.Top);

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
        IReadOnlyList<PdfPigRectangle> filledRectangles,
        PdfPigRectangle region,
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
}
