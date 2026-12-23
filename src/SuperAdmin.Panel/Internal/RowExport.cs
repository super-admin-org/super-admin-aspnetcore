using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.AspNetCore.Http;

namespace SuperAdmin.Panel.Internal;

/// <summary>Sends rows as a CSV file or an Excel workbook, one by one, so a long export needs little memory.</summary>
internal static partial class RowExport
{
    private const int FlushEvery = 200;
    private const int MostRowsOfASheet = 1_048_576;
    private const int MostCharactersOfACell = 32_767;

    public static async Task WriteAsync<T>(
        HttpContext http,
        bool isExcel,
        string fileName,
        string title,
        IReadOnlyList<string> headings,
        IAsyncEnumerable<T> rows,
        Func<T, IEnumerable<string>> cells)
    {
        var response = http.Response;
        if (!isExcel)
        {
            Describe(response, "text/csv; charset=utf-8", fileName + ".csv");

            // The byte order mark tells Excel that the file is UTF-8.
            await using var writer = new StreamWriter(response.Body, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            await writer.WriteAsync(CsvLine(headings));
            var count = 0;
            await foreach (var row in rows.WithCancellation(http.RequestAborted))
            {
                await writer.WriteAsync(CsvLine(cells(row)));
                if (++count % FlushEvery == 0)
                {
                    await writer.FlushAsync(http.RequestAborted);
                }
            }

            return;
        }

        // A ZIP archive is written synchronously, which a response does not allow, so it goes through a file.
        await using var file = new FileStream(
            Path.Combine(Path.GetTempPath(), $"sa-export-{Guid.NewGuid():N}.xlsx"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            Part(archive, "[Content_Types].xml", ContentTypes);
            Part(archive, "_rels/.rels", Relationships);
            Part(archive, "xl/workbook.xml", Workbook.Replace("{name}", Xml(SheetName(title)), StringComparison.Ordinal));
            Part(archive, "xl/_rels/workbook.xml.rels", WorkbookRelationships);
            Part(archive, "xl/styles.xml", Styles);
            await using var sheet = new StreamWriter(archive.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Fastest).Open(), new UTF8Encoding(false));
            sheet.Write(SheetStart);
            var number = 1;
            sheet.Write(ExcelRow(headings, number, isHeading: true));
            await foreach (var row in rows.WithCancellation(http.RequestAborted))
            {
                if (++number > MostRowsOfASheet)
                {
                    throw new PanelRefusedException("An Excel sheet has at most 1,048,576 rows. Filter the list, or export it as CSV.");
                }

                sheet.Write(ExcelRow(cells(row), number, isHeading: false));
            }

            sheet.Write("</sheetData></worksheet>");
        }

        Describe(response, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName + ".xlsx");
        response.ContentLength = file.Length;
        file.Position = 0;
        await file.CopyToAsync(response.Body, http.RequestAborted);
    }

    private static void Describe(HttpResponse response, string type, string fileName)
    {
        response.ContentType = type;
        response.Headers.ContentDisposition = $"attachment; filename=\"{fileName}\"";
        response.Headers.CacheControl = "no-store";
    }

    private static string CsvLine(IEnumerable<string> values) => string.Join(',', values.Select(Csv)) + "\r\n";

    /// <summary>A spreadsheet would run text that starts with one of these characters as a formula, so an apostrophe makes it text. A number is no formula.</summary>
    internal static string Csv(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' && !PlainNumber().IsMatch(value))
        {
            value = "'" + value;
        }

        return value.AsSpan().IndexOfAny("\",\r\n") >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    private static string ExcelRow(IEnumerable<string> values, int number, bool isHeading)
    {
        var row = new StringBuilder("<row r=\"").Append(number).Append("\">");
        var index = 0;
        foreach (var value in values)
        {
            var place = Letters(index++) + number.ToString(CultureInfo.InvariantCulture);
            if (!isHeading && PlainNumber().IsMatch(value))
            {
                row.Append("<c r=\"").Append(place).Append("\"><v>").Append(value).Append("</v></c>");
            }
            else if (value.Length > 0)
            {
                row.Append("<c r=\"").Append(place).Append(isHeading ? "\" s=\"1" : "").Append("\" t=\"inlineStr\"><is><t xml:space=\"preserve\">").Append(Xml(value)).Append("</t></is></c>");
            }
        }

        return row.Append("</row>").ToString();
    }

    /// <summary>A for 0, Z for 25, AA for 26.</summary>
    internal static string Letters(int index)
    {
        var letters = "";
        for (index++; index > 0; index = (index - 1) / 26)
        {
            letters = (char)('A' + ((index - 1) % 26)) + letters;
        }

        return letters;
    }

    private static string Xml(string text)
    {
        var plain = text.Length > MostCharactersOfACell ? text[..MostCharactersOfACell] : text;
        var safe = new StringBuilder(plain.Length);
        for (var i = 0; i < plain.Length; i++)
        {
            if (i + 1 < plain.Length && XmlConvert.IsXmlSurrogatePair(plain[i + 1], plain[i]))
            {
                safe.Append(plain[i]).Append(plain[++i]);
            }
            else if (XmlConvert.IsXmlChar(plain[i]))
            {
                safe.Append(plain[i] switch { '&' => "&amp;", '<' => "&lt;", '>' => "&gt;", '"' => "&quot;", _ => plain[i].ToString() });
            }
        }

        return safe.ToString();
    }

    /// <summary>The title as Excel accepts the name of a sheet.</summary>
    internal static string SheetName(string title)
    {
        var name = string.Concat(title.Select(c => "[]:*?/\\".Contains(c) ? ' ' : c)).Trim(' ', '\'');
        return name.Length == 0 ? "Sheet1" : name.Length > 31 ? name[..31] : name;
    }

    private static void Part(ZipArchive archive, string name, string body)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name, CompressionLevel.Fastest).Open(), new UTF8Encoding(false));
        writer.Write(Declaration + body);
    }

    /// <summary>No leading zeros, which a phone number or a code may need, and no more than the 15 digits that Excel keeps.</summary>
    [GeneratedRegex(@"^-?(?=[0-9.]{1,16}\z)(0|[1-9][0-9]*)(\.[0-9]+)?\z")]
    private static partial Regex PlainNumber();

    private const string Declaration = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n";

    private const string SheetStart = Declaration
        + "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetViews><sheetView workbookViewId=\"0\">"
        + "<pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews><sheetData>";

    private const string ContentTypes = "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
        + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>"
        + "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>"
        + "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"
        + "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/></Types>";

    private const string Relationships = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
        + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>";

    private const string Workbook = "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">"
        + "<sheets><sheet name=\"{name}\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>";

    private const string WorkbookRelationships = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
        + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>"
        + "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>";

    private const string Styles = "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">"
        + "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>"
        + "<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills>"
        + "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>"
        + "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>"
        + "<cellXfs count=\"2\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/><xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/></cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>";
}
