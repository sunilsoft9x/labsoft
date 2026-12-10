using PdfSharp.Drawing;
using PdfSharp.Pdf;
using ZXing;
using ZXing.Common;
using ZXing.OneD;
using ZXing.QrCode;
using ZXing.QrCode.Internal;

namespace LabSoft.Infrastructure.Labels;

/// <summary>
/// Renders vector QR and Code-128 barcode labels as PDF using PDFsharp and ZXing.Net.
/// </summary>
public sealed class LabelPdfRenderer
{
    private const int A4Columns = 5;
    private const int A4Rows = 13;
    private const int A4LabelsPerPage = A4Columns * A4Rows;
    private const double A4MarginLeftMm = 4.75;
    private const double A4MarginTopMm = 10.7;
    private const double A4CellWidthMm = 38.1;
    private const double A4CellHeightMm = 21.2;
    private const double A4GapXMm = 2.5;

    private const double ThermalWidthMm = 50.0;
    private const double ThermalHeightMm = 25.0;

    private const int QrQuietModules = 4;
    private const int Code128QuietModules = 10;

    public byte[] Render(IReadOnlyList<LabelSpec> labels, LabelFormat format)
    {
        ArgumentNullException.ThrowIfNull(labels);
        if (labels.Count == 0)
        {
            throw new ArgumentException("At least one label is required.", nameof(labels));
        }

        EmbeddedFontResolver.EnsureRegistered();

        using var document = new PdfDocument();
        document.Info.Title = "LabSoft Inventory Labels";
        document.Info.Creator = "LabSoft";

        switch (format)
        {
            case LabelFormat.Thermal50x25:
                RenderThermalPages(document, labels);
                break;
            case LabelFormat.A4MultiUp65:
                RenderA4Pages(document, labels);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported label format.");
        }

        using var output = new MemoryStream();
        document.Save(output, closeStream: false);
        return output.ToArray();
    }

    private static void RenderThermalPages(PdfDocument document, IReadOnlyList<LabelSpec> labels)
    {
        var pageWidth = XUnit.FromMillimeter(ThermalWidthMm);
        var pageHeight = XUnit.FromMillimeter(ThermalHeightMm);
        var cell = new XRect(0, 0, pageWidth.Point, pageHeight.Point);

        foreach (var label in labels)
        {
            var page = document.AddPage();
            page.Width = pageWidth;
            page.Height = pageHeight;

            using var gfx = XGraphics.FromPdfPage(page);
            DrawLabelCell(gfx, cell, label, isCompact: false);
        }
    }

    private static void RenderA4Pages(PdfDocument document, IReadOnlyList<LabelSpec> labels)
    {
        var pageWidth = XUnit.FromMillimeter(210.0);
        var pageHeight = XUnit.FromMillimeter(297.0);
        var marginLeft = Mm(A4MarginLeftMm);
        var marginTop = Mm(A4MarginTopMm);
        var cellWidth = Mm(A4CellWidthMm);
        var cellHeight = Mm(A4CellHeightMm);
        var pitchX = Mm(A4CellWidthMm + A4GapXMm);
        var pitchY = Mm(A4CellHeightMm);

        for (var offset = 0; offset < labels.Count; offset += A4LabelsPerPage)
        {
            var page = document.AddPage();
            page.Width = pageWidth;
            page.Height = pageHeight;

            using var gfx = XGraphics.FromPdfPage(page);
            var end = Math.Min(offset + A4LabelsPerPage, labels.Count);
            for (var index = offset; index < end; index++)
            {
                var slot = index - offset;
                var row = slot / A4Columns;
                var col = slot % A4Columns;
                var cell = new XRect(
                    marginLeft + col * pitchX,
                    marginTop + row * pitchY,
                    cellWidth,
                    cellHeight);
                DrawLabelCell(gfx, cell, labels[index], isCompact: true);
            }
        }
    }

    private static void DrawLabelCell(XGraphics gfx, XRect cell, LabelSpec label, bool isCompact)
    {
        var padding = Mm(isCompact ? 0.8 : 1.5);
        var gap = Mm(isCompact ? 0.6 : 1.5);
        var qrBoxSize = Mm(isCompact ? 11.8 : 17.5);

        var qrX = cell.X + padding;
        var qrY = cell.Y + (cell.Height - qrBoxSize) / 2.0;
        var qrRect = new XRect(qrX, qrY, qrBoxSize, qrBoxSize);
        DrawQrCode(gfx, qrRect, label.Payload);

        var rightX = qrRect.Right + gap;
        var rightWidth = Math.Max(10.0, cell.Right - padding - rightX);
        var topY = cell.Y + padding;
        var bottomY = cell.Bottom - padding;

        var fontOptions = new XPdfFontOptions(PdfFontEncoding.Unicode);
        var titleFont = new XFont(EmbeddedFontResolver.FamilyName, isCompact ? 5.6 : 6.8, XFontStyleEx.Bold, fontOptions);
        var subtitleFont = new XFont(EmbeddedFontResolver.FamilyName, isCompact ? 4.6 : 5.5, XFontStyleEx.Regular, fontOptions);

        var titleHeight = titleFont.GetHeight();
        var subtitleHeight = subtitleFont.GetHeight();

        DrawFittedText(
            gfx,
            label.Title,
            titleFont,
            XBrushes.Black,
            new XRect(rightX, topY, rightWidth, titleHeight));

        var subtitleY = topY + titleHeight + Mm(0.2);
        if (!string.IsNullOrWhiteSpace(label.Subtitle))
        {
            DrawFittedText(
                gfx,
                label.Subtitle,
                subtitleFont,
                XBrushes.Black,
                new XRect(rightX, subtitleY, rightWidth, subtitleHeight));
        }

        var codeFontSize = FitFontSize(gfx, label.CodeText, isCompact ? 4.8 : 5.6, 3.4, rightWidth, fontOptions);
        var codeFont = new XFont(EmbeddedFontResolver.FamilyName, codeFontSize, XFontStyleEx.Regular, fontOptions);
        var codeTextHeight = codeFont.GetHeight();
        var codeTextY = bottomY - codeTextHeight;

        DrawFittedText(
            gfx,
            label.CodeText,
            codeFont,
            XBrushes.Black,
            new XRect(rightX, codeTextY, rightWidth, codeTextHeight),
            center: true);

        var textBottom = (string.IsNullOrWhiteSpace(label.Subtitle)
            ? topY + titleHeight
            : subtitleY + subtitleHeight) + Mm(isCompact ? 0.5 : 0.8);
        var barcodeHeight = Math.Max(Mm(5.0), codeTextY - Mm(0.4) - textBottom);
        var barcodeRect = new XRect(rightX, textBottom, rightWidth, barcodeHeight);
        DrawCode128(gfx, barcodeRect, label.Payload);
    }

    private static void DrawQrCode(XGraphics gfx, XRect targetRect, string payload)
    {
        var hints = new Dictionary<EncodeHintType, object>
        {
            [EncodeHintType.ERROR_CORRECTION] = ErrorCorrectionLevel.M,
            [EncodeHintType.MARGIN] = 0,
            [EncodeHintType.CHARACTER_SET] = "UTF-8"
        };
        var matrix = new QRCodeWriter().encode(payload, BarcodeFormat.QR_CODE, 0, 0, hints);
        DrawMatrix(gfx, targetRect, matrix, QrQuietModules, QrQuietModules);
    }

    private static void DrawCode128(XGraphics gfx, XRect targetRect, string payload)
    {
        var hints = new Dictionary<EncodeHintType, object>
        {
            [EncodeHintType.MARGIN] = 0
        };
        var matrix = new Code128Writer().encode(payload, BarcodeFormat.CODE_128, 0, 1, hints);
        DrawMatrix(gfx, targetRect, matrix, Code128QuietModules, verticalQuietModules: 0);
    }

    private static void DrawMatrix(
        XGraphics gfx,
        XRect targetRect,
        BitMatrix matrix,
        int horizontalQuietModules,
        int verticalQuietModules)
    {
        var totalCols = matrix.Width + (2 * horizontalQuietModules);
        var totalRows = matrix.Height + (2 * verticalQuietModules);
        var moduleWidth = targetRect.Width / totalCols;
        var moduleHeight = verticalQuietModules == 0 && matrix.Height == 1
            ? targetRect.Height
            : targetRect.Height / totalRows;

        var originX = targetRect.X + horizontalQuietModules * moduleWidth;
        var originY = targetRect.Y + verticalQuietModules * moduleHeight;

        for (var row = 0; row < matrix.Height; row++)
        {
            var col = 0;
            while (col < matrix.Width)
            {
                if (!matrix[col, row])
                {
                    col++;
                    continue;
                }

                var runStart = col;
                while (col < matrix.Width && matrix[col, row])
                {
                    col++;
                }

                var runLength = col - runStart;
                gfx.DrawRectangle(
                    XBrushes.Black,
                    originX + runStart * moduleWidth,
                    originY + row * moduleHeight,
                    runLength * moduleWidth,
                    moduleHeight);
            }
        }
    }

    private static void DrawFittedText(
        XGraphics gfx,
        string text,
        XFont font,
        XBrush brush,
        XRect rect,
        bool center = false)
    {
        var trimmed = TruncateToWidth(gfx, text.Trim(), font, rect.Width);
        var format = center ? XStringFormats.TopCenter : XStringFormats.TopLeft;
        gfx.DrawString(trimmed, font, brush, rect, format);
    }

    private static double FitFontSize(
        XGraphics gfx,
        string text,
        double preferredSize,
        double minimumSize,
        double maxWidth,
        XPdfFontOptions options)
    {
        for (var size = preferredSize; size >= minimumSize; size -= 0.3)
        {
            var candidate = new XFont(EmbeddedFontResolver.FamilyName, size, XFontStyleEx.Regular, options);
            if (gfx.MeasureString(text, candidate).Width <= maxWidth)
            {
                return size;
            }
        }

        return minimumSize;
    }

    private static string TruncateToWidth(XGraphics gfx, string text, XFont font, double maxWidth)
    {
        if (string.IsNullOrEmpty(text) || gfx.MeasureString(text, font).Width <= maxWidth)
        {
            return text;
        }

        const string ellipsis = "...";
        for (var length = text.Length - 1; length > 0; length--)
        {
            var candidate = text[..length].TrimEnd() + ellipsis;
            if (gfx.MeasureString(candidate, font).Width <= maxWidth)
            {
                return candidate;
            }
        }

        return ellipsis;
    }

    private static double Mm(double millimetres) => XUnit.FromMillimeter(millimetres).Point;
}
