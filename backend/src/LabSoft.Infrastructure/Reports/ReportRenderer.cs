using System.Globalization;
using ClosedXML.Excel;
using LabSoft.Infrastructure.Labels;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace LabSoft.Infrastructure.Reports;

public sealed class ReportRenderer
{
    public byte[] Render(ReportResponse report, string format) => format switch
    {
        "xlsx" => RenderWorkbook(report),
        "pdf" => RenderPdf(report),
        _ => throw new ReportValidationException("invalid_format", "Format must be xlsx or pdf.")
    };

    private static byte[] RenderWorkbook(ReportResponse report)
    {
        using var workbook = new XLWorkbook();
        var groups = report.Rows.GroupBy(HasCost).OrderByDescending(group => group.Key).ToArray();
        if (groups.Length == 0) workbook.Worksheets.Add("Report");
        var sheetIndex = 0;
        foreach (var group in groups)
        {
            var sheet = workbook.Worksheets.Add(++sheetIndex == 1 ? "Report" : $"Report {sheetIndex}");
            var rows = group.ToArray();
            var columns = rows.SelectMany(row => row.Keys).Distinct(StringComparer.Ordinal).ToArray();
            for (var c = 0; c < columns.Length; c++) sheet.Cell(1, c + 1).Value = columns[c];
            for (var r = 0; r < rows.Length; r++)
                for (var c = 0; c < columns.Length; c++)
                    if (rows[r].TryGetValue(columns[c], out var value))
                    {
                        var cell = sheet.Cell(r + 2, c + 1);
                        cell.Value = value switch
                        {
                            decimal number => (double)number,
                            int number => number,
                            double number => number,
                            bool flag => flag,
                            _ => Text(value)
                        };
                    }
            if (rows.Any(row => row.TryGetValue("costEstimated", out var value) && value is true))
                sheet.Cell(rows.Length + 3, 1).Value = "Estimated costs use the current item average for legacy ledger rows.";
        }
        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    private static byte[] RenderPdf(ReportResponse report)
    {
        EmbeddedFontResolver.EnsureRegistered();
        using var document = new PdfDocument();
        document.Info.Title = report.Type;
        var options = new XPdfFontOptions(PdfFontEncoding.Unicode);
        var font = new XFont(EmbeddedFontResolver.FamilyName, 9, XFontStyleEx.Regular, options);
        var bold = new XFont(EmbeddedFontResolver.FamilyName, 11, XFontStyleEx.Bold, options);
        XGraphics? graphics = null;
        double y = 0;
        void NewPage()
        {
            graphics?.Dispose();
            var page = document.AddPage();
            graphics = XGraphics.FromPdfPage(page);
            y = 35;
            graphics.DrawString(report.Type, bold, XBrushes.Black, new XPoint(35, y));
            y += 20;
        }
        void Line(string text)
        {
            if (text.Length == 0) text = " ";
            for (var offset = 0; offset < text.Length;)
            {
                if (graphics is null || y > 800) NewPage();
                var length = 1;
                while (offset + length < text.Length &&
                       graphics!.MeasureString(text.Substring(offset, length + 1), font).Width <= 520)
                    length++;
                graphics!.DrawString(text.Substring(offset, length),
                    font, XBrushes.Black, new XPoint(35, y));
                offset += length;
                y += 12;
            }
        }
        NewPage();
        foreach (var row in report.Rows)
        {
            foreach (var (name, value) in row) Line($"{name}: {Text(value)}");
            Line("");
        }
        if (report.Rows.Any(row => row.TryGetValue("costEstimated", out var value) && value is true))
            Line("Estimated costs use the current item average for legacy ledger rows.");
        graphics?.Dispose();
        using var output = new MemoryStream();
        document.Save(output, closeStream: false);
        return output.ToArray();
    }

    private static bool HasCost(IReadOnlyDictionary<string, object?> row) =>
        row.ContainsKey("avgCost") || row.ContainsKey("cost") || row.ContainsKey("writeoffValue") ||
        row.ContainsKey("orderedUnitCost");

    private static string Text(object? value) => value switch
    {
        null => string.Empty,
        DateTime date => TimeZoneInfo.ConvertTime(new DateTimeOffset(date.ToUniversalTime()), AcademicSession.Ist)
            .ToString("yyyy-MM-dd HH:mm:ss.ffffff zzz", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };
}
