using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace POS.Services
{
    // Minimal, bounded .xlsx reader/writer; no Office installation or new NuGet package.
    internal static class BulkItemWorkbook
    {
        internal static readonly string[] Headers = { "Product_No", "Product_NameEng", "Product_NameArb", "GroupCode", "SubGroupCode", "CountryId", "BarCode", "UnitID", "Packing", "Cost", "ProfitPercent", "SalePrice" };
        private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace P = "http://schemas.openxmlformats.org/package/2006/relationships";
        private static readonly XNamespace C = "http://schemas.openxmlformats.org/package/2006/content-types";
        internal const int MaxRows = 500;
        internal const int MaxBytes = 3 * 1024 * 1024;
        internal sealed class Row
        {
            internal int Number;
            internal string[] Cells;
        }
        private static XDocument ReadPart(ZipArchive zip, string path)
        {
            var entry = zip.GetEntry(path);
            if (entry == null || entry.Length > 12 * 1024 * 1024) throw new InvalidDataException("Invalid or oversized Excel part: " + path);
            using (var stream = entry.Open())
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 12 * 1024 * 1024 }))
                return XDocument.Load(reader);
        }
        internal static List<Row> Read(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0 || bytes.Length > MaxBytes) throw new InvalidDataException("Select an .xlsx file up to 3 MB.");
            using (var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
            {
                if (zip.Entries.Count > 200 || zip.Entries.Sum(e => e.Length) > 24L * 1024 * 1024) throw new InvalidDataException("Excel file is too large or complex.");
                var workbook = ReadPart(zip, "xl/workbook.xml");
                var sheet = workbook.Descendants(S + "sheet").SingleOrDefault(x => (string)x.Attribute("name") == "Items");
                if (sheet == null) throw new InvalidDataException("The workbook must contain the Items sheet from the template.");
                var relation = ReadPart(zip, "xl/_rels/workbook.xml.rels").Root.Elements(P + "Relationship").SingleOrDefault(x => (string)x.Attribute("Id") == (string)sheet.Attribute(R + "id"));
                if (relation == null || (string)relation.Attribute("TargetMode") == "External") throw new InvalidDataException("Invalid worksheet relationship.");
                string target = (string)relation.Attribute("Target") ?? "";
                string path = target.StartsWith("/") ? target.TrimStart('/') : "xl/" + target;
                if (!Regex.IsMatch(path, @"^xl/worksheets/[A-Za-z0-9_.-]+\.xml$")) throw new InvalidDataException("Invalid worksheet path.");
                var shared = zip.GetEntry("xl/sharedStrings.xml") == null ? new List<string>() : ReadPart(zip, "xl/sharedStrings.xml").Root.Elements(S + "si").Select(x => string.Concat(x.Descendants(S + "t").Select(t => t.Value))).ToList();
                var rows = new List<Row>();
                foreach (var row in ReadPart(zip, path).Descendants(S + "row"))
                {
                    int number;
                    if (!int.TryParse((string)row.Attribute("r"), out number) || number < 1) throw new InvalidDataException("Invalid Excel row number.");
                    var cells = new string[Headers.Length];
                    foreach (var cell in row.Elements(S + "c"))
                    {
                        var match = Regex.Match((string)cell.Attribute("r") ?? "", @"^([A-Z]+)([0-9]+)$");
                        if (!match.Success || match.Groups[2].Value != number.ToString(CultureInfo.InvariantCulture)) throw new InvalidDataException("Invalid cell reference.");
                        string col = match.Groups[1].Value;
                        string type = (string)cell.Attribute("t") ?? "n";
                        string value = (string)cell.Element(S + "v") ?? "";
                        if (cell.Element(S + "f") != null || type == "e" || type == "b") throw new InvalidDataException("Row " + number + ": formulas, errors and Boolean values are not accepted. Paste values only.");
                        if (type == "s")
                        {
                            int ix;
                            if (!int.TryParse(value, out ix) || ix < 0 || ix >= shared.Count) throw new InvalidDataException("Invalid shared string index.");
                            value = shared[ix];
                        }
                        else if (type == "inlineStr") value = string.Concat(cell.Descendants(S + "t").Select(t => t.Value));
                        value = value.Trim();
                        if (col.Length != 1 || col[0] < 'A' || col[0] >= 'A' + Headers.Length)
                        {
                            if (value.Length > 0) throw new InvalidDataException("Unexpected column " + col + ". Use the downloaded template.");
                            continue;
                        }
                        int i = col[0] - 'A';
                        if (cells[i] != null) throw new InvalidDataException("Duplicate cell in row " + number);
                        if (number > 1 && (i == 0 || i == 6) && value.Length > 0 && type != "s" && type != "inlineStr" && type != "str")
                            throw new InvalidDataException("Row " + number + ": Product_No and BarCode must be Excel Text, to preserve leading zeros.");
                        // Excel numeric cells may serialize binary floating-point artifacts.
                        // Restore Excel's 15 significant digits before existing decimal validation.
                        // Do not normalize text cells or round prices to three decimal places here.
                        if (number > 1 && i >= 9 && type == "n" && value.Length > 0)
                        {
                            double numericValue;
                            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out numericValue)
                                && !double.IsNaN(numericValue) && !double.IsInfinity(numericValue))
                            {
                                decimal normalized;
                                if (decimal.TryParse(numericValue.ToString("G15", CultureInfo.InvariantCulture),
                                    NumberStyles.Float, CultureInfo.InvariantCulture, out normalized)
                                    && (normalized != 0m || numericValue == 0d))
                                    value = normalized.ToString(CultureInfo.InvariantCulture);
                            }
                        }
                        if (value.Length > 500) throw new InvalidDataException("Row " + number + ": cell value is too long.");
                        cells[i] = value;
                    }
                    if (cells.All(string.IsNullOrWhiteSpace)) continue;
                    if (rows.Count >= MaxRows + 1) throw new InvalidDataException("Maximum 500 nonempty packing rows per upload.");
                    rows.Add(new Row { Number = number, Cells = cells.Select(x => x ?? "").ToArray() });
                }
                if (rows.Count < 2 || rows[0].Number != 1 || !rows[0].Cells.SequenceEqual(Headers, StringComparer.OrdinalIgnoreCase) || rows.Select(x => x.Number).Distinct().Count() != rows.Count)
                    throw new InvalidDataException("Use the original header row and enter at least one item.");
                return rows.Skip(1).ToList();
            }
        }
        internal sealed class Sheet
        {
            internal string Name;
            internal List<string[]> Rows;
            internal bool ItemInput;
        }
        private static void WritePart(ZipArchive zip, string path, XElement root)
        {
            using (var stream = zip.CreateEntry(path, CompressionLevel.Optimal).Open())
                new XDocument(root).Save(stream);
        }
        internal static byte[] Write(params Sheet[] sheets)
        {
            using (var ms = new MemoryStream())
            {
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
                {
                    const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
                    WritePart(zip, "[Content_Types].xml", new XElement(C + "Types",
                        new XElement(C + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                        new XElement(C + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                        new XElement(C + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
                        new XElement(C + "Override", new XAttribute("PartName", "/xl/styles.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml")),
                        sheets.Select((s,i) => new XElement(C + "Override", new XAttribute("PartName", "/xl/worksheets/sheet" + (i+1) + ".xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")))));
                    WritePart(zip, "_rels/.rels", new XElement(P + "Relationships", Relationship("rId1", rel + "officeDocument", "xl/workbook.xml")));
                    WritePart(zip, "xl/workbook.xml", new XElement(S + "workbook", new XAttribute(XNamespace.Xmlns + "r", R), new XElement(S + "bookViews", new XElement(S + "workbookView")), new XElement(S + "sheets", sheets.Select((s,i) => new XElement(S + "sheet", new XAttribute("name", s.Name), new XAttribute("sheetId", i+1), new XAttribute(R + "id", "rId" + (i+1)))))));
                    WritePart(zip, "xl/_rels/workbook.xml.rels", new XElement(P + "Relationships", sheets.Select((s,i) => Relationship("rId" + (i+1), rel + "worksheet", "worksheets/sheet" + (i+1) + ".xml")), Relationship("rId" + (sheets.Length+1), rel + "styles", "styles.xml")));
                    WritePart(zip, "xl/styles.xml", XElement.Parse(@"<styleSheet xmlns='http://schemas.openxmlformats.org/spreadsheetml/2006/main'><numFmts count='1'><numFmt numFmtId='164' formatCode='0.000'/></numFmts><fonts count='2'><font><sz val='11'/><name val='Calibri'/></font><font><b/><color rgb='FFFFFFFF'/><sz val='11'/><name val='Calibri'/></font></fonts><fills count='3'><fill><patternFill patternType='none'/></fill><fill><patternFill patternType='gray125'/></fill><fill><patternFill patternType='solid'><fgColor rgb='FF245A9C'/><bgColor indexed='64'/></patternFill></fill></fills><borders count='1'><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count='1'><xf numFmtId='0' fontId='0' fillId='0' borderId='0'/></cellStyleXfs><cellXfs count='4'><xf numFmtId='0' fontId='0' fillId='0' borderId='0' xfId='0'/><xf numFmtId='49' fontId='0' fillId='0' borderId='0' xfId='0' applyNumberFormat='1'/><xf numFmtId='0' fontId='1' fillId='2' borderId='0' xfId='0' applyFont='1' applyFill='1'/><xf numFmtId='164' fontId='0' fillId='0' borderId='0' xfId='0' applyNumberFormat='1'/></cellXfs><cellStyles count='1'><cellStyle name='Normal' xfId='0' builtinId='0'/></cellStyles></styleSheet>"));
                    for (int n=0;n<sheets.Length;n++)
                    {
                        var sheet=sheets[n]; int width=sheet.Rows.Max(x=>x.Length);
                        var cols=new XElement(S+"cols", Enumerable.Range(1,width).Select(i=>new XElement(S+"col",new XAttribute("min",i),new XAttribute("max",i),new XAttribute("width",sheet.ItemInput ? (i==2 || i==3 ? 30 : 19) : (i==1 ? 30 : 45)),new XAttribute("customWidth",1),sheet.ItemInput ? new XAttribute("style", i <= 9 ? 1 : 3) : null)));
                        // Explicitly format all supported blank input rows, not only the column defaults.
                        var outputRows = sheet.Rows.ToList();
                        if (sheet.Name == "Items" && sheet.ItemInput)
                            while (outputRows.Count < MaxRows + 1) outputRows.Add(new string[Headers.Length]);
                        var data = new XElement(S + "sheetData", outputRows.Select((values, i) =>
                            new XElement(S + "row", new XAttribute("r", i + 1), values.Select((v, j) =>
                            {
                                var cell = new XElement(S + "c", new XAttribute("r", ((char)('A' + j)).ToString() + (i + 1)),
                                    new XAttribute("s", i == 0 ? 2 : sheet.ItemInput ? (j < 9 ? 1 : 3) : 0));
                                if (string.IsNullOrEmpty(v)) return cell;
                                decimal number;
                                if (sheet.ItemInput && i > 0 && j >= 9 && decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out number))
                                {
                                    cell.Add(new XAttribute("t", "n"), new XElement(S + "v", number.ToString(CultureInfo.InvariantCulture)));
                                }
                                else cell.Add(new XAttribute("t", "inlineStr"), new XElement(S + "is", new XElement(S + "t", v)));
                                return cell;
                            }))));
                        WritePart(zip,"xl/worksheets/sheet"+(n+1)+".xml",new XElement(S+"worksheet",new XElement(S+"sheetViews",new XElement(S+"sheetView",new XAttribute("workbookViewId",0),new XElement(S+"pane",new XAttribute("ySplit",1),new XAttribute("topLeftCell","A2"),new XAttribute("activePane","bottomLeft"),new XAttribute("state","frozen")))),cols,data));
                    }
                }
                return ms.ToArray();
            }
        }
        private static XElement Relationship(string id,string type,string target)
        { return new XElement(P+"Relationship",new XAttribute("Id",id),new XAttribute("Type",type),new XAttribute("Target",target)); }
    }
}
