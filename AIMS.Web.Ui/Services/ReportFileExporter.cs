using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using AIMS.Entities;

namespace AIMS.Web.Ui.Services;

/// <summary>Small dependency-free XLSX and PDF exports for the rows already authorized by report actions.</summary>
public static class ReportFileExporter
{
    private static readonly XNamespace SpreadsheetNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace OfficeRelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace ContentTypeNs = "http://schemas.openxmlformats.org/package/2006/content-types";

    public static byte[] ToXlsx(string title, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            WriteXml(archive, "[Content_Types].xml", new XDocument(
                new XElement(ContentTypeNs + "Types",
                    new XElement(ContentTypeNs + "Default", new XAttribute("Extension", "rels"),
                        new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                    new XElement(ContentTypeNs + "Default", new XAttribute("Extension", "xml"),
                        new XAttribute("ContentType", "application/xml")),
                    new XElement(ContentTypeNs + "Override", new XAttribute("PartName", "/xl/workbook.xml"),
                        new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
                    new XElement(ContentTypeNs + "Override", new XAttribute("PartName", "/xl/worksheets/sheet1.xml"),
                        new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")))));

            WriteXml(archive, "_rels/.rels", new XDocument(
                new XElement(PackageRelNs + "Relationships",
                    new XElement(PackageRelNs + "Relationship",
                        new XAttribute("Id", "rId1"),
                        new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),
                        new XAttribute("Target", "xl/workbook.xml")))));

            var safeSheetName = new string((string.IsNullOrWhiteSpace(title) ? "Report" : title)
                .Where(ch => char.IsLetterOrDigit(ch) || ch is ' ' or '_' or '-').Take(31).ToArray());
            if (string.IsNullOrWhiteSpace(safeSheetName))
                safeSheetName = "Report";

            WriteXml(archive, "xl/workbook.xml", new XDocument(
                new XElement(SpreadsheetNs + "workbook",
                    new XAttribute(XNamespace.Xmlns + "r", OfficeRelNs),
                    new XElement(SpreadsheetNs + "sheets",
                        new XElement(SpreadsheetNs + "sheet",
                            new XAttribute("name", safeSheetName),
                            new XAttribute("sheetId", "1"),
                            new XAttribute(OfficeRelNs + "id", "rId1"))))));

            WriteXml(archive, "xl/_rels/workbook.xml.rels", new XDocument(
                new XElement(PackageRelNs + "Relationships",
                    new XElement(PackageRelNs + "Relationship",
                        new XAttribute("Id", "rId1"),
                        new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),
                        new XAttribute("Target", "worksheets/sheet1.xml")))));

            var sheetRows = new List<XElement>();
            for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
            {
                var cells = new List<XElement>();
                for (var columnIndex = 0; columnIndex < rows[rowIndex].Count; columnIndex++)
                {
                    var value = rows[rowIndex][columnIndex] ?? string.Empty;
                    // Store every exported value as an inline string. This prevents
                    // user-controlled text beginning with =, +, - or @ being run as a formula.
                    cells.Add(new XElement(SpreadsheetNs + "c",
                        new XAttribute("r", $"{ColumnName(columnIndex + 1)}{rowIndex + 1}"),
                        new XAttribute("t", "inlineStr"),
                        new XElement(SpreadsheetNs + "is",
                            new XElement(SpreadsheetNs + "t",
                                new XAttribute(XNamespace.Xml + "space", "preserve"),
                                SanitizeXml(value)))));
                }
                sheetRows.Add(new XElement(SpreadsheetNs + "row",
                    new XAttribute("r", rowIndex + 1), cells));
            }

            WriteXml(archive, "xl/worksheets/sheet1.xml", new XDocument(
                new XElement(SpreadsheetNs + "worksheet",
                    new XElement(SpreadsheetNs + "sheetViews",
                        new XElement(SpreadsheetNs + "sheetView", new XAttribute("workbookViewId", "0"))),
                    new XElement(SpreadsheetNs + "sheetFormatPr", new XAttribute("defaultRowHeight", "15")),
                    new XElement(SpreadsheetNs + "sheetData", sheetRows))));
        }
        return output.ToArray();
    }

    public static byte[] ToPdf(string title, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var rawLines = new List<string>
        {
            title,
            $"Generated (Bangladesh time, UTC+06:00): {BangladeshTime.Now:yyyy-MM-dd HH:mm:ss}",
            new string('-', 96)
        };
        foreach (var row in rows)
        {
            var line = string.Join(" | ", row.Select(x => x ?? string.Empty));
            foreach (var chunk in WrapAscii(line, 112))
                rawLines.Add(chunk);
        }
        if (rows.Count == 0)
            rawLines.Add("No rows were returned by this report.");

        const int linesPerPage = 58;
        var pages = rawLines.Chunk(linesPerPage).ToList();
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            string.Empty,
            "<< /Type /Font /Subtype /Type1 /BaseFont /Courier >>"
        };
        var pageObjectIds = new List<int>();

        for (var pageIndex = 0; pageIndex < pages.Count; pageIndex++)
        {
            var pageId = 4 + pageIndex * 2;
            var contentId = pageId + 1;
            pageObjectIds.Add(pageId);
            var content = new StringBuilder("BT\n/F1 8 Tf\n36 756 Td\n10 TL\n");
            foreach (var line in pages[pageIndex])
                content.Append('(').Append(EscapePdf(line)).Append(") Tj T*\n");
            content.Append("ET");
            var contentBytes = Encoding.ASCII.GetBytes(content.ToString());
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {contentId} 0 R >>");
            objects.Add($"<< /Length {contentBytes.Length} >>\nstream\n{content}\nendstream");
        }

        objects[1] = $"<< /Type /Pages /Kids [{string.Join(" ", pageObjectIds.Select(x => $"{x} 0 R"))}] /Count {pages.Count} >>";

        using var stream = new MemoryStream();
        void Write(string value)
        {
            var bytes = Encoding.ASCII.GetBytes(value);
            stream.Write(bytes, 0, bytes.Length);
        }

        Write("%PDF-1.4\n");
        var offsets = new List<long> { 0 };
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(stream.Position);
            Write($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xrefOffset = stream.Position;
        Write($"xref\n0 {objects.Count + 1}\n");
        Write("0000000000 65535 f \n");
        for (var i = 1; i < offsets.Count; i++)
            Write($"{offsets[i]:D10} 00000 n \n");
        Write($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF");
        return stream.ToArray();
    }

    private static void WriteXml(ZipArchive archive, string path, XDocument document)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        document.Save(writer, SaveOptions.DisableFormatting);
    }

    private static string ColumnName(int column)
    {
        var name = string.Empty;
        while (column > 0)
        {
            column--;
            name = (char)('A' + column % 26) + name;
            column /= 26;
        }
        return name;
    }

    private static string SanitizeXml(string value) =>
        new string(value.Where(ch => ch is '\t' or '\n' or '\r' ||
            (ch >= 0x20 && ch <= 0xD7FF) || (ch >= 0xE000 && ch <= 0xFFFD)).ToArray());

    private static IEnumerable<string> WrapAscii(string value, int maxLength)
    {
        var safe = new string(value.Select(ch => ch is >= ' ' and <= '~' ? ch : '?').ToArray());
        if (safe.Length == 0)
        {
            yield return string.Empty;
            yield break;
        }
        for (var i = 0; i < safe.Length; i += maxLength)
            yield return safe.Substring(i, Math.Min(maxLength, safe.Length - i));
    }

    private static string EscapePdf(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("(", "\\(", StringComparison.Ordinal)
            .Replace(")", "\\)", StringComparison.Ordinal);
}
