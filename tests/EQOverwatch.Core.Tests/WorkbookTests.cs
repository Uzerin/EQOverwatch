using System.IO.Compression;
using EQOverwatch.Core.Dkp;
using Xunit;

namespace EQOverwatch.Core.Tests;

public class WorkbookTests
{
    [Fact]
    public void A_written_sheet_reads_back_as_balances()
    {
        using var file = new MemoryStream();
        Workbook.Write(file, new[]
        {
            new WorkbookSheet("Members", new[] { "Name", "DKP", "Main", "Level" }, new[]
            {
                new object?[] { "Testmain", 12.5, "", 60 }, new object?[] { "Testalt", null, "Testmain", 60 }, new object?[] { "Testlow", -3.0, "=1+1 <&\"\u0001", 7 },
            }),
            new WorkbookSheet("History", new[] { "When" }, new[] { new object?[] { new DateTime(2027, 1, 1, 20, 0, 0) } }),
        });
        file.Position = 0;
        Assert.Equal(new[] { ("Testmain", 12.5), ("Testlow", -3.0) }, DkpText.ParseBalances(Workbook.ReadFirstSheet(file)));
        file.Position = 0;
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        string Part(string name) => new StreamReader(zip.GetEntry(name)!.Open()).ReadToEnd();
        Assert.Contains("inlineStr\"><is><t xml:space=\"preserve\">=1+1 &lt;&amp;\"</t>", Part("xl/worksheets/sheet1.xml"));
        Assert.Contains("s=\"2\"><v>46388.83333</v>", Part("xl/worksheets/sheet2.xml"));
    }

    [Fact]
    public void Files_saved_by_excel_use_shared_strings_and_others_are_refused()
    {
        using var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, true))
        {
            void Add(string name, string xml)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write(xml);
            }

            const string main = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"";
            Add("xl/workbook.xml", $"<workbook {main} xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"A\" sheetId=\"1\" r:id=\"rId7\"/></sheets></workbook>");
            Add("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId7\" Type=\"t\" Target=\"/xl/worksheets/sheet1.xml\"/></Relationships>");
            Add("xl/sharedStrings.xml", $"<sst {main}><si><t>Name</t></si><si><r><t>Test</t></r><r><t>main</t></r></si><si><t>DKP</t></si></sst>");
            Add("xl/worksheets/sheet1.xml", $"<worksheet {main}><sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"C1\" t=\"s\"><v>2</v></c></row><row r=\"2\"><c r=\"A2\" t=\"s\"><v>1</v></c><c r=\"C2\"><v>10.200000000000001</v></c></row></sheetData></worksheet>");
        }

        file.Position = 0;
        Assert.Equal(new[] { ("Testmain", 10.2) }, DkpText.ParseBalances(Workbook.ReadFirstSheet(file)));
        Assert.Throws<InvalidDataException>(() => Workbook.ReadFirstSheet(new MemoryStream(new byte[] { 1, 2, 3 })));
    }

    [Fact]
    public void New_expansions_join_the_tick_values_once_with_the_next_number()
    {
        var now = new DateTime(2027, 1, 1);
        List<DkpValue> all = DkpText.DefaultValues("frostreaver", DateOnly.FromDateTime(now));
        Assert.Null(DkpText.WithNewExpansions(all, "frostreaver", now));
        List<DkpValue> old = all.SkipLast(2).ToList();
        old[^1] = old[^1] with { Dkp = 50, Minimum = 5 };
        List<DkpValue> more = DkpText.WithNewExpansions(old, "frostreaver", now)!;
        Assert.Equal(all.Select(v => v.Expansion), more.Select(v => v.Expansion));
        Assert.Equal(old, more.Take(old.Count));
        Assert.Equal(new double?[] { 51, 52 }, more.TakeLast(2).Select(v => v.Dkp));
        Assert.All(more.TakeLast(2), v => Assert.True(v.From > 0));
        Assert.Null(DkpText.WithNewExpansions(more, "frostreaver", now));
    }
}
