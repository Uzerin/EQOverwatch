using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace EQOverwatch.Core.Dkp;

/// <summary>A sheet: its name, the headers, and rows of text, numbers, dates (local time) or nothing.</summary>
public sealed record WorkbookSheet(string Name, IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<object?>> Rows);

/// <summary>Writes and reads simple Excel files (.xlsx).</summary>
public static class Workbook
{
    private const int LongestCell = 32000;
    private const long LargestPart = 60_000_000;
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string Kind = "application/vnd.openxmlformats-officedocument.spreadsheetml.";

    public static void Write(Stream stream, IReadOnlyList<WorkbookSheet> sheets)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        IEnumerable<int> all = Enumerable.Range(1, sheets.Count);
        Text(zip, "[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
            + $"<Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"{Kind}sheet.main+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"{Kind}styles+xml\"/>"
            + string.Concat(all.Select(i => $"<Override PartName=\"/xl/worksheets/sheet{i}.xml\" ContentType=\"{Kind}worksheet+xml\"/>")) + "</Types>");
        Text(zip, "_rels/.rels", $"<Relationships xmlns=\"{PackageRel}\"><Relationship Id=\"rId1\" Type=\"{Rel}/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
        Text(zip, "xl/_rels/workbook.xml.rels", $"<Relationships xmlns=\"{PackageRel}\">" + string.Concat(all.Select(i => $"<Relationship Id=\"rId{i}\" Type=\"{Rel}/worksheet\" Target=\"worksheets/sheet{i}.xml\"/>"))
            + $"<Relationship Id=\"rId{sheets.Count + 1}\" Type=\"{Rel}/styles\" Target=\"styles.xml\"/></Relationships>");
        Text(zip, "xl/workbook.xml", $"<workbook xmlns=\"{Main}\" xmlns:r=\"{Rel}\"><sheets>" + string.Concat(all.Select(i => $"<sheet name=\"{sheets[i - 1].Name}\" sheetId=\"{i}\" r:id=\"rId{i}\"/>")) + "</sheets></workbook>");
        Text(zip, "xl/styles.xml", $"<styleSheet xmlns=\"{Main}\"><numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"yyyy\\-mm\\-dd\\ hh:mm\"/></numFmts>"
            + "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts><fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills>"
            + "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>"
            + "<cellXfs count=\"3\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/><xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/><xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/></cellXfs></styleSheet>");
        foreach (int i in all)
        {
            WriteSheet(zip, $"xl/worksheets/sheet{i}.xml", sheets[i - 1]);
        }
    }

    private static void Text(ZipArchive zip, string name, string xml)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" + xml);
    }

    private static void WriteSheet(ZipArchive zip, string name, WorkbookSheet sheet)
    {
        using XmlWriter xml = XmlWriter.Create(zip.CreateEntry(name).Open(), new XmlWriterSettings { Encoding = new UTF8Encoding(false), CloseOutput = true });
        xml.WriteStartElement("worksheet", Main);
        xml.WriteRaw("<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews><cols>");
        for (int c = 0; c < sheet.Headers.Count; c++)
        {
            int longest = sheet.Rows.Select(r => c < r.Count ? r[c] switch { null => 0, DateTime => 16, string s => s.Length, var v => Convert.ToString(v, CultureInfo.InvariantCulture)!.Length } : 0).Append(sheet.Headers[c].Length + 2).Max();
            xml.WriteRaw($"<col min=\"{c + 1}\" max=\"{c + 1}\" width=\"{Math.Min(longest, 70) + 2}\" customWidth=\"1\"/>");
        }

        xml.WriteRaw("</cols>");
        xml.WriteStartElement("sheetData", Main);
        WriteRow(xml, 1, sheet.Headers, header: true);
        for (int r = 0; r < sheet.Rows.Count; r++)
        {
            WriteRow(xml, r + 2, sheet.Rows[r], header: false);
        }

        xml.WriteEndElement();
        xml.WriteRaw($"<autoFilter ref=\"A1:{Column(sheet.Headers.Count - 1)}{sheet.Rows.Count + 1}\"/>");
        xml.WriteEndElement();
    }

    private static void WriteRow(XmlWriter xml, int number, IReadOnlyList<object?> cells, bool header)
    {
        xml.WriteStartElement("row", Main);
        xml.WriteAttributeString("r", number.ToString(CultureInfo.InvariantCulture));
        for (int c = 0; c < cells.Count; c++)
        {
            if (cells[c] is not { } value || value is string { Length: 0 })
            {
                continue;
            }

            xml.WriteStartElement("c", Main);
            xml.WriteAttributeString("r", Column(c) + number.ToString(CultureInfo.InvariantCulture));
            if (value is string text)
            {
                // Always plain text, never a formula, whatever a player typed.
                xml.WriteAttributeString("t", "inlineStr");
                if (header)
                {
                    xml.WriteAttributeString("s", "1");
                }

                xml.WriteStartElement("is", Main);
                xml.WriteStartElement("t", Main);
                xml.WriteAttributeString("xml", "space", null, "preserve");
                xml.WriteString(new string(text.Where(XmlConvert.IsXmlChar).Take(LongestCell).ToArray()));
                xml.WriteEndElement();
                xml.WriteEndElement();
            }
            else
            {
                if (value is DateTime)
                {
                    xml.WriteAttributeString("s", "2");
                }

                xml.WriteElementString("v", Main, value is DateTime at ? at.ToOADate().ToString("0.#####", CultureInfo.InvariantCulture) : Convert.ToString(value, CultureInfo.InvariantCulture));
            }

            xml.WriteEndElement();
        }

        xml.WriteEndElement();
    }

    private static string Column(int index) => index < 26 ? ((char)('A' + index)).ToString() : Column((index / 26) - 1) + (char)('A' + (index % 26));

    /// <summary>The first sheet as lines with tabs between the cells, for <see cref="DkpText.ParseBalances"/>. Throws InvalidDataException for anything else.</summary>
    public static string ReadFirstSheet(Stream stream)
    {
        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            XNamespace m = Main, r = Rel;
            string id = (string?)Load(zip, "xl/workbook.xml").Descendants(m + "sheet").First().Attribute(r + "id") ?? string.Empty;
            string target = (string)Load(zip, "xl/_rels/workbook.xml.rels").Root!.Elements().First(e => (string?)e.Attribute("Id") == id).Attribute("Target")!;
            List<string> shared = zip.GetEntry("xl/sharedStrings.xml") is null ? new() : Load(zip, "xl/sharedStrings.xml").Root!.Elements(m + "si").Select(Joined).ToList();
            var lines = new StringBuilder();
            foreach (XElement row in Load(zip, target.StartsWith('/') ? target[1..] : "xl/" + target).Descendants(m + "row"))
            {
                var cells = new List<string>();
                foreach (XElement cell in row.Elements(m + "c"))
                {
                    int at = ((string?)cell.Attribute("r") ?? string.Empty).TakeWhile(char.IsAsciiLetterUpper).Aggregate(0, (n, c) => (n * 26) + c - 'A' + 1) - 1;
                    while (at > cells.Count && cells.Count < 1000)
                    {
                        cells.Add(string.Empty);
                    }

                    string value = (string?)cell.Element(m + "v") ?? string.Empty;
                    value = (string?)cell.Attribute("t") switch
                    {
                        "s" => shared[int.Parse(value, CultureInfo.InvariantCulture)],
                        "inlineStr" => Joined(cell.Element(m + "is")!),
                        null or "n" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) => Math.Round(number, 2).ToString(CultureInfo.InvariantCulture),
                        _ => value,
                    };
                    cells.Add(new string(value.Select(c => c is '\t' or '\r' or '\n' or '"' ? ' ' : c).ToArray()).Trim());
                }

                lines.Append(string.Join('\t', cells)).Append('\n');
            }

            return lines.ToString();

            string Joined(XElement text) => string.Concat(text.Descendants(m + "t").Select(t => t.Value));
        }
        catch (Exception ex) when (ex is not IOException)
        {
            throw new InvalidDataException("That isn't an Excel file Overwatch can read.", ex);
        }
    }

    private static XDocument Load(ZipArchive zip, string name)
    {
        ZipArchiveEntry entry = zip.GetEntry(name) ?? throw new InvalidDataException(name);
        if (entry.Length > LargestPart)
        {
            throw new InvalidDataException(name);
        }

        using Stream part = entry.Open();
        using XmlReader reader = XmlReader.Create(part, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        return XDocument.Load(reader);
    }
}
