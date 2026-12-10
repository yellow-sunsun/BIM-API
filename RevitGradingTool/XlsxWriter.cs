using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace RevitGradingTool
{
    // 一個工作表：第一列是標題列（粗體、底色、凍結、可篩選）
    public class XlsxSheet
    {
        public string Name;
        public List<object[]> Rows = new List<object[]>();
        public double[] ColumnWidths;                              // 欄寬（字元數），null = Excel 預設
        public bool HasHeader = true;
        public HashSet<int> WrapColumns = new HashSet<int>();      // 要自動換行的欄（從 0 開始）

        public XlsxSheet(string name) { Name = name; }

        public void AddRow(params object[] cells) { Rows.Add(cells); }
    }

    // 不依賴任何 NuGet 套件的極簡 .xlsx 產生器。
    // 在 Revit 裡載入 ClosedXML 這類套件，常和 Revit 自帶的 DLL 版本衝突（System.Memory、OpenXml…），
    // 所以直接用 .NET 內建的 ZipArchive 寫出 Office Open XML。
    public static class XlsxWriter
    {
        private const string NsMain = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private const string NsRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

        private const int StyleDefault = 0;
        private const int StyleHeader = 1;
        private const int StyleWrap = 2;

        public static void Save(string path, IList<XlsxSheet> sheets)
        {
            if (sheets == null || sheets.Count == 0)
                throw new ArgumentException("至少要有一個工作表");

            var names = UniqueSheetNames(sheets);

            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                Write(zip, "[Content_Types].xml", ContentTypes(sheets.Count));
                Write(zip, "_rels/.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"" + NsRel + "/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                    "</Relationships>");
                Write(zip, "xl/workbook.xml", Workbook(sheets, names));
                Write(zip, "xl/_rels/workbook.xml.rels", WorkbookRels(sheets.Count));
                Write(zip, "xl/styles.xml", Styles());
                for (int i = 0; i < sheets.Count; i++)
                    Write(zip, "xl/worksheets/sheet" + (i + 1) + ".xml", Worksheet(sheets[i]));
            }
        }

        private static void Write(ZipArchive zip, string name, string content)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (var w = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                w.Write(content);
        }

        private static string ContentTypes(int sheetCount)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
            sb.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
            sb.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            sb.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
            sb.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            for (int i = 1; i <= sheetCount; i++)
                sb.Append("<Override PartName=\"/xl/worksheets/sheet" + i + ".xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            sb.Append("</Types>");
            return sb.ToString();
        }

        private static string Workbook(IList<XlsxSheet> sheets, List<string> names)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<workbook xmlns=\"" + NsMain + "\" xmlns:r=\"" + NsRel + "\">");
            sb.Append("<bookViews><workbookView/></bookViews><sheets>");
            for (int i = 0; i < sheets.Count; i++)
                sb.Append("<sheet name=\"" + Esc(names[i]) + "\" sheetId=\"" + (i + 1) + "\" r:id=\"rId" + (i + 1) + "\"/>");
            sb.Append("</sheets>");

            // 有篩選按鈕的工作表，Excel 需要一個隱藏的名稱記錄篩選範圍
            var defined = new StringBuilder();
            for (int i = 0; i < sheets.Count; i++)
            {
                string range = FilterRange(sheets[i]);
                if (range == null) continue;
                defined.Append("<definedName name=\"_xlnm._FilterDatabase\" localSheetId=\"" + i + "\" hidden=\"1\">");
                defined.Append(Esc("'" + names[i].Replace("'", "''") + "'!" + AbsoluteRange(range)));
                defined.Append("</definedName>");
            }
            if (defined.Length > 0)
                sb.Append("<definedNames>").Append(defined).Append("</definedNames>");

            sb.Append("</workbook>");
            return sb.ToString();
        }

        private static string WorkbookRels(int sheetCount)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            for (int i = 1; i <= sheetCount; i++)
                sb.Append("<Relationship Id=\"rId" + i + "\" Type=\"" + NsRel + "/worksheet\" Target=\"worksheets/sheet" + i + ".xml\"/>");
            sb.Append("<Relationship Id=\"rId" + (sheetCount + 1) + "\" Type=\"" + NsRel + "/styles\" Target=\"styles.xml\"/>");
            sb.Append("</Relationships>");
            return sb.ToString();
        }

        // 0 = 一般、1 = 標題（粗體＋淺藍底）、2 = 自動換行、靠上對齊
        private static string Styles()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<styleSheet xmlns=\"" + NsMain + "\">" +
                "<fonts count=\"2\">" +
                "<font><sz val=\"11\"/><name val=\"Microsoft JhengHei\"/><family val=\"2\"/></font>" +
                "<font><b/><sz val=\"11\"/><name val=\"Microsoft JhengHei\"/><family val=\"2\"/></font>" +
                "</fonts>" +
                "<fills count=\"3\">" +
                "<fill><patternFill patternType=\"none\"/></fill>" +
                "<fill><patternFill patternType=\"gray125\"/></fill>" +
                "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFDDEBF7\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
                "</fills>" +
                "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
                "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                "<cellXfs count=\"3\">" +
                "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
                "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyAlignment=\"1\"><alignment vertical=\"center\" wrapText=\"1\"/></xf>" +
                "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyAlignment=\"1\"><alignment vertical=\"top\" wrapText=\"1\"/></xf>" +
                "</cellXfs>" +
                "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>" +
                "</styleSheet>";
        }

        private static string Worksheet(XlsxSheet sheet)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<worksheet xmlns=\"" + NsMain + "\" xmlns:r=\"" + NsRel + "\">");

            if (sheet.HasHeader && sheet.Rows.Count > 0)
                sb.Append("<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>");
            else
                sb.Append("<sheetViews><sheetView workbookViewId=\"0\"/></sheetViews>");

            sb.Append("<sheetFormatPr defaultRowHeight=\"16.5\"/>");

            if (sheet.ColumnWidths != null && sheet.ColumnWidths.Length > 0)
            {
                sb.Append("<cols>");
                for (int c = 0; c < sheet.ColumnWidths.Length; c++)
                {
                    if (sheet.ColumnWidths[c] <= 0) continue;
                    sb.Append("<col min=\"" + (c + 1) + "\" max=\"" + (c + 1) + "\" width=\"" +
                              sheet.ColumnWidths[c].ToString("0.##", CultureInfo.InvariantCulture) + "\" customWidth=\"1\"/>");
                }
                sb.Append("</cols>");
            }

            sb.Append("<sheetData>");
            for (int r = 0; r < sheet.Rows.Count; r++)
            {
                var row = sheet.Rows[r] ?? new object[0];
                bool header = sheet.HasHeader && r == 0;
                sb.Append("<row r=\"" + (r + 1) + "\">");
                for (int c = 0; c < row.Length; c++)
                {
                    object v = row[c];
                    if (v == null) continue;
                    int style = header ? StyleHeader : (sheet.WrapColumns.Contains(c) ? StyleWrap : StyleDefault);
                    string cellRef = ColumnName(c) + (r + 1);
                    string styleAttr = style == StyleDefault ? "" : " s=\"" + style + "\"";

                    double num;
                    if (TryNumber(v, out num))
                    {
                        sb.Append("<c r=\"" + cellRef + "\"" + styleAttr + "><v>" +
                                  num.ToString("R", CultureInfo.InvariantCulture) + "</v></c>");
                    }
                    else
                    {
                        string text = Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
                        if (text.Length > 32767) text = text.Substring(0, 32767);   // Excel 單格上限
                        sb.Append("<c r=\"" + cellRef + "\" t=\"inlineStr\"" + styleAttr + "><is><t xml:space=\"preserve\">" +
                                  Esc(text) + "</t></is></c>");
                    }
                }
                sb.Append("</row>");
            }
            sb.Append("</sheetData>");

            string filter = FilterRange(sheet);
            if (filter != null)
                sb.Append("<autoFilter ref=\"" + filter + "\"/>");

            sb.Append("</worksheet>");
            return sb.ToString();
        }

        // 有標題列、而且至少一列資料時才加篩選按鈕
        private static string FilterRange(XlsxSheet sheet)
        {
            if (!sheet.HasHeader || sheet.Rows.Count < 2) return null;
            int cols = 0;
            foreach (var row in sheet.Rows)
                if (row != null && row.Length > cols) cols = row.Length;
            if (cols == 0) return null;
            return "A1:" + ColumnName(cols - 1) + sheet.Rows.Count;
        }

        private static string AbsoluteRange(string range)
        {
            var parts = range.Split(':');
            return Absolute(parts[0]) + ":" + Absolute(parts[1]);
        }

        private static string Absolute(string cell)
        {
            int i = 0;
            while (i < cell.Length && char.IsLetter(cell[i])) i++;
            return "$" + cell.Substring(0, i) + "$" + cell.Substring(i);
        }

        private static bool TryNumber(object v, out double num)
        {
            num = 0;
            if (v is double) { num = (double)v; }
            else if (v is float) { num = (float)v; }
            else if (v is int) { num = (int)v; }
            else if (v is long) { num = (long)v; }
            else if (v is decimal) { num = (double)(decimal)v; }
            else return false;
            return !double.IsNaN(num) && !double.IsInfinity(num);
        }

        public static string ColumnName(int index)
        {
            string name = "";
            index++;
            while (index > 0)
            {
                int rem = (index - 1) % 26;
                name = (char)('A' + rem) + name;
                index = (index - 1) / 26;
            }
            return name;
        }

        // 工作表名稱：最多 31 字、不能有 []:*?/\、不能重複
        private static List<string> UniqueSheetNames(IList<XlsxSheet> sheets)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();
            for (int i = 0; i < sheets.Count; i++)
            {
                string name = sheets[i].Name ?? "";
                foreach (char ch in new[] { '[', ']', ':', '*', '?', '/', '\\' })
                    name = name.Replace(ch, '_');
                name = name.Trim('\'').Trim();
                if (name.Length == 0) name = "Sheet" + (i + 1);
                if (name.Length > 31) name = name.Substring(0, 31);

                string candidate = name;
                int n = 2;
                while (used.Contains(candidate))
                {
                    string suffix = "(" + n++ + ")";
                    candidate = (name.Length + suffix.Length > 31 ? name.Substring(0, 31 - suffix.Length) : name) + suffix;
                }
                used.Add(candidate);
                result.Add(candidate);
            }
            return result;
        }

        // XML 跳脫，並去掉 XML 不允許的控制字元
        private static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (char.IsHighSurrogate(ch) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    sb.Append(ch).Append(s[i + 1]);
                    i++;
                    continue;
                }
                if (char.IsSurrogate(ch)) continue;
                switch (ch)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\t':
                    case '\n':
                    case '\r':
                        sb.Append(ch); break;
                    default:
                        if (ch >= 0x20 && ch != '￾' && ch != '￿') sb.Append(ch);
                        break;
                }
            }
            return sb.ToString();
        }
    }
}
