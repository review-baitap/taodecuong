using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace ExamPlatform
{
    public static class XlsxEngine
    {
        private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

        private static ZipArchiveEntry GetEntryNorm(ZipArchive zip, string targetPath)
        {
            string norm = targetPath.Replace('\\', '/').TrimStart('/');
            foreach (ZipArchiveEntry e in zip.Entries)
            {
                if (string.Equals(e.FullName.Replace('\\', '/').TrimStart('/'), norm, StringComparison.OrdinalIgnoreCase))
                    return e;
            }
            return null;
        }

        public static ExcelWorkbookData ReadExcel(string filePath, string originalName)
        {
            string ext = Path.GetExtension(originalName).ToLowerInvariant();
            if (ext == ".csv" || ext == ".tsv")
            {
                return ReadCsv(filePath, originalName, ext == ".tsv" ? '\t' : ',');
            }

            ExcelWorkbookData wb = new ExcelWorkbookData();
            wb.fileName = originalName;

            using (ZipArchive zip = ZipFile.OpenRead(filePath))
            {
                // 1. Read shared strings
                List<string> sharedStrings = new List<string>();
                ZipArchiveEntry ssEntry = GetEntryNorm(zip, "xl/sharedStrings.xml");
                if (ssEntry != null)
                {
                    using (Stream s = ssEntry.Open())
                    {
                        XDocument ssDoc = XDocument.Load(s);
                        foreach (XElement si in ssDoc.Root.Elements(S + "si"))
                        {
                            StringBuilder sb = new StringBuilder();
                            foreach (XElement t in si.Descendants(S + "t"))
                            {
                                sb.Append(t.Value);
                            }
                            sharedStrings.Add(sb.ToString());
                        }
                    }
                }

                // 2. Read workbook relationships
                Dictionary<string, string> rels = new Dictionary<string, string>();
                ZipArchiveEntry relsEntry = GetEntryNorm(zip, "xl/_rels/workbook.xml.rels");
                if (relsEntry != null)
                {
                    using (Stream s = relsEntry.Open())
                    {
                        XDocument rDoc = XDocument.Load(s);
                        foreach (XElement rel in rDoc.Root.Elements())
                        {
                            string id = (string)rel.Attribute("Id");
                            string target = (string)rel.Attribute("Target");
                            if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(target))
                            {
                                target = target.TrimStart('/');
                                if (!target.StartsWith("xl/", StringComparison.OrdinalIgnoreCase))
                                    target = "xl/" + target;
                                rels[id] = target;
                            }
                        }
                    }
                }

                // 3. Read workbook sheets
                ZipArchiveEntry wbEntry = GetEntryNorm(zip, "xl/workbook.xml");
                if (wbEntry == null)
                {
                    wb.warnings.Add("Không tìm thấy xl/workbook.xml trong tệp Excel.");
                    return wb;
                }

                XDocument wbDoc;
                using (Stream s = wbEntry.Open()) wbDoc = XDocument.Load(s);

                List<KeyValuePair<string, string>> sheetTargets = new List<KeyValuePair<string, string>>();
                foreach (XElement sheetEl in wbDoc.Descendants(S + "sheet"))
                {
                    string name = (string)sheetEl.Attribute("name") ?? "Sheet";
                    string rId = (string)sheetEl.Attribute(R + "id");
                    string target = null;
                    if (!string.IsNullOrEmpty(rId)) rels.TryGetValue(rId, out target);
                    if (string.IsNullOrEmpty(target))
                    {
                        string sheetId = (string)sheetEl.Attribute("sheetId") ?? "1";
                        target = "xl/worksheets/sheet" + sheetId + ".xml";
                    }
                    sheetTargets.Add(new KeyValuePair<string, string>(name, target));
                }

                // 4. Parse each worksheet
                foreach (KeyValuePair<string, string> st in sheetTargets)
                {
                    ZipArchiveEntry wsEntry = GetEntryNorm(zip, st.Value);
                    if (wsEntry == null) continue;

                    ExcelSheetData sheetData = ParseWorksheet(wsEntry, st.Key, sharedStrings);
                    AnalyzeSheetStructure(sheetData);
                    wb.sheets.Add(sheetData);
                }
            }

            if (wb.sheets.Count == 0)
            {
                wb.warnings.Add("Không đọc được sheet nào từ tệp Excel.");
            }
            return wb;
        }

        private static ExcelWorkbookData ReadCsv(string filePath, string originalName, char sep)
        {
            ExcelWorkbookData wb = new ExcelWorkbookData();
            wb.fileName = originalName;
            ExcelSheetData sheet = new ExcelSheetData();
            sheet.name = Path.GetFileNameWithoutExtension(originalName);

            string[] lines = File.ReadAllLines(filePath, Encoding.UTF8);
            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                List<string> cols = ParseCsvLine(line, sep);
                sheet.rows.Add(cols);
            }
            AnalyzeSheetStructure(sheet);
            wb.sheets.Add(sheet);
            return wb;
        }

        private static List<string> ParseCsvLine(string line, char sep)
        {
            List<string> res = new List<string>();
            StringBuilder cur = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                    {
                        cur.Append('"');
                        i++;
                    }
                    else inQuotes = !inQuotes;
                }
                else if (c == sep && !inQuotes)
                {
                    res.Add(cur.ToString().Trim());
                    cur.Clear();
                }
                else cur.Append(c);
            }
            res.Add(cur.ToString().Trim());
            return res;
        }

        private static ExcelSheetData ParseWorksheet(ZipArchiveEntry wsEntry, string sheetName, List<string> sharedStrings)
        {
            ExcelSheetData sd = new ExcelSheetData();
            sd.name = sheetName;

            XDocument doc;
            using (Stream s = wsEntry.Open()) doc = XDocument.Load(s);

            XElement sheetDataEl = doc.Root != null ? doc.Root.Element(S + "sheetData") : null;
            if (sheetDataEl == null) return sd;

            List<List<string>> rawRows = new List<List<string>>();
            int maxCols = 0;

            foreach (XElement rowEl in sheetDataEl.Elements(S + "row"))
            {
                Dictionary<int, string> rowCells = new Dictionary<int, string>();
                int rowMaxCol = -1;
                int seqCol = 0;

                foreach (XElement cEl in rowEl.Elements(S + "c"))
                {
                    string cellRef = (string)cEl.Attribute("r");
                    int colIdx = !string.IsNullOrEmpty(cellRef) ? ParseColumnIndex(cellRef) : seqCol;
                    seqCol = colIdx + 1;

                    string val = ExtractCellValue(cEl, sharedStrings);
                    rowCells[colIdx] = val;
                    if (colIdx > rowMaxCol) rowMaxCol = colIdx;
                }

                if (rowMaxCol >= 0)
                {
                    if (rowMaxCol + 1 > maxCols) maxCols = rowMaxCol + 1;
                    List<string> rowList = new List<string>();
                    bool anyNonEmpty = false;
                    for (int c = 0; c <= rowMaxCol; c++)
                    {
                        string v = "";
                        rowCells.TryGetValue(c, out v);
                        v = (v ?? "").Trim();
                        if (v.Length > 0) anyNonEmpty = true;
                        rowList.Add(v);
                    }
                    if (anyNonEmpty) rawRows.Add(rowList);
                }
            }

            // Pad rows to uniform width
            foreach (List<string> r in rawRows)
            {
                while (r.Count < maxCols) r.Add("");
                sd.rows.Add(r);
            }
            return sd;
        }

        private static string ExtractCellValue(XElement cEl, List<string> sharedStrings)
        {
            string t = (string)cEl.Attribute("t") ?? "";
            if (t == "inlineStr")
            {
                XElement isEl = cEl.Element(S + "is");
                if (isEl != null)
                {
                    StringBuilder sb = new StringBuilder();
                    foreach (XElement te in isEl.Descendants(S + "t")) sb.Append(te.Value);
                    return sb.ToString();
                }
                return "";
            }

            XElement vEl = cEl.Element(S + "v");
            if (vEl == null) return "";
            string raw = vEl.Value ?? "";

            if (t == "s")
            {
                int idx;
                if (int.TryParse(raw, out idx) && idx >= 0 && idx < sharedStrings.Count)
                    return sharedStrings[idx];
                return raw;
            }
            if (t == "b")
            {
                return (raw == "1" || raw.Equals("true", StringComparison.OrdinalIgnoreCase)) ? "TRUE" : "FALSE";
            }
            return raw;
        }

        private static int ParseColumnIndex(string cellRef)
        {
            int col = 0;
            foreach (char ch in cellRef)
            {
                if (ch >= 'A' && ch <= 'Z')
                {
                    col = col * 26 + (ch - 'A' + 1);
                }
                else if (ch >= 'a' && ch <= 'z')
                {
                    col = col * 26 + (ch - 'a' + 1);
                }
                else break;
            }
            return Math.Max(0, col - 1);
        }

        public static void AnalyzeSheetStructure(ExcelSheetData sd)
        {
            if (sd.rows.Count == 0)
            {
                sd.detectedRole = "empty";
                return;
            }

            string normSheet = NormalizeText(sd.name);
            if (normSheet.Contains("huong dan") || normSheet.Contains("guide") || normSheet.Contains("instruction"))
            {
                sd.detectedRole = "instructions";
                sd.headerRowIndex = 0;
                sd.headers = sd.rows[0];
                return;
            }

            // Find best header row in first 8 rows
            int bestRow = 0;
            int bestScore = 0;
            int scanLimit = Math.Min(8, sd.rows.Count);
            for (int r = 0; r < scanLimit; r++)
            {
                int score = 0;
                bool hasStatementB = false;
                foreach (string c0 in sd.rows[r])
                {
                    string n0 = NormalizeText(c0);
                    if (n0 == "b" || n0 == "y b") hasStatementB = true;
                }
                foreach (string cell in sd.rows[r])
                {
                    string n = NormalizeText(cell);
                    if (n.Length == 0) continue;
                    // Data-row indicators (e.g., "Câu 1", "Q001") should penalize header score
                    if (System.Text.RegularExpressions.Regex.IsMatch(n, @"^(cau|q|bai)\s*\d+$")) score -= 5;
                    if (n.Contains("ma cau") || n == "cau" || n == "stt" || n.Contains("so thu tu") || n.Contains("question") || n == "id") score += 3;
                    if (n.Contains("dap an") || n.Contains("answer") || n == "y a" || (n == "a" && hasStatementB) || n.Contains("tra loi")) score += 3;
                    if (n.Contains("giai thich") || n.Contains("explanation") || n.Contains("vi tri") || n.Contains("thu tu") || n.Contains("cot trai") || n.Contains("y chinh") || n.Contains("diem")) score += 2;
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    bestRow = r;
                }
            }

            sd.headerRowIndex = bestRow;
            sd.headers = new List<string>(sd.rows[bestRow]);
            sd.columnMap.Clear();

            // Map columns by header keywords
            for (int c = 0; c < sd.headers.Count; c++)
            {
                string h = NormalizeText(sd.headers[c]);
                if (h.Length == 0) continue;

                if (!sd.columnMap.ContainsKey("code") && (h.Contains("ma cau") || h == "ma" || h == "cau" || h.Contains("cau hoi") || h == "stt" || h.Contains("so cau") || h == "code" || h == "id"))
                    sd.columnMap["code"] = c;
                else if (!sd.columnMap.ContainsKey("answer") && (h == "dap an" || h == "dap an dung" || h.Contains("dap an tham khao") || h == "answer" || h == "key"))
                    sd.columnMap["answer"] = c;
                else if (!sd.columnMap.ContainsKey("equivalents") && (h.Contains("tuong duong") || h.Contains("equivalent")))
                    sd.columnMap["equivalents"] = c;
                else if (!sd.columnMap.ContainsKey("explanation") && (h.Contains("giai thich") || h.Contains("loi giai") || h.Contains("explanation")))
                    sd.columnMap["explanation"] = c;
                else if (!sd.columnMap.ContainsKey("statement_a") && (h == "y a" || h == "a" || h.Contains("menh de a")))
                    sd.columnMap["statement_a"] = c;
                else if (!sd.columnMap.ContainsKey("statement_b") && (h == "y b" || h == "b" || h.Contains("menh de b")))
                    sd.columnMap["statement_b"] = c;
                else if (!sd.columnMap.ContainsKey("statement_c") && (h == "y c" || h == "c" || h.Contains("menh de c")))
                    sd.columnMap["statement_c"] = c;
                else if (!sd.columnMap.ContainsKey("statement_d") && (h == "y d" || h == "d" || h.Contains("menh de d")))
                    sd.columnMap["statement_d"] = c;
                else if (!sd.columnMap.ContainsKey("slot") && (h.Contains("vi tri") || h.Contains("cho trong") || h == "slot"))
                    sd.columnMap["slot"] = c;
                else if (!sd.columnMap.ContainsKey("left_item") && (h.Contains("cot trai") || h.Contains("noi dung cot trai")))
                    sd.columnMap["left_item"] = c;
                else if (!sd.columnMap.ContainsKey("right_match") && (h.Contains("dap an tuong ung") || h.Contains("cot phai") || h.Contains("tuong ung")))
                    sd.columnMap["right_match"] = c;
                else if (!sd.columnMap.ContainsKey("order_pos") && (h.Contains("thu tu") || h.Contains("vi tri dung")))
                    sd.columnMap["order_pos"] = c;
                else if (!sd.columnMap.ContainsKey("content") && (h == "noi dung" || h.Contains("noi dung")))
                    sd.columnMap["content"] = c;
                else if (!sd.columnMap.ContainsKey("key_points") && (h.Contains("y chinh") || h.Contains("tieu chi")))
                    sd.columnMap["key_points"] = c;
                else if (!sd.columnMap.ContainsKey("max_score") && (h.Contains("diem")))
                    sd.columnMap["max_score"] = c;
                else if (!sd.columnMap.ContainsKey("answer") && h.Contains("dap an"))
                    sd.columnMap["answer"] = c;
            }

            // Detect sheet role from sheet name + mapped columns
            if (normSheet.Contains("trac nghiem") || normSheet.Contains("mcq"))
                sd.detectedRole = "mcq";
            else if (normSheet.Contains("dung sai") || normSheet.Contains("true") || sd.columnMap.ContainsKey("statement_a"))
                sd.detectedRole = "true_false";
            else if (normSheet.Contains("tra loi ngan") || normSheet.Contains("short") || sd.columnMap.ContainsKey("equivalents"))
                sd.detectedRole = "short_answer";
            else if (normSheet.Contains("dien khuyet") || normSheet.Contains("fill") || sd.columnMap.ContainsKey("slot"))
                sd.detectedRole = "fill_blank";
            else if (normSheet.Contains("ghep noi") || normSheet.Contains("match") || (sd.columnMap.ContainsKey("left_item") && sd.columnMap.ContainsKey("right_match")))
                sd.detectedRole = "matching";
            else if (normSheet.Contains("sap xep") || normSheet.Contains("order") || sd.columnMap.ContainsKey("order_pos"))
                sd.detectedRole = "ordering";
            else if (normSheet.Contains("tu luan") || normSheet.Contains("essay") || sd.columnMap.ContainsKey("key_points"))
                sd.detectedRole = "essay";
            else
                sd.detectedRole = "generic";
        }

        public static string NormalizeText(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            string s = input.Trim().ToLowerInvariant();
            string formD = s.Normalize(NormalizationForm.FormD);
            StringBuilder sb = new StringBuilder();
            foreach (char c in formD)
            {
                UnicodeCategory uc = CharUnicodeInfo.GetUnicodeCategory(c);
                if (uc != UnicodeCategory.NonSpacingMark)
                {
                    if (c == 'đ') sb.Append('d');
                    else if (c == 'Đ') sb.Append('d');
                    else sb.Append(c);
                }
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        // --- XLSX TEMPLATE & EXPORT WRITER ---
        public class SheetSpec
        {
            public string Name;
            public List<List<string>> Rows = new List<List<string>>();
            public List<double> ColWidths = new List<double>();
        }

        public static byte[] GenerateTemplateXlsx()
        {
            List<SheetSpec> sheets = new List<SheetSpec>();

            // Sheet 1: HƯỚNG DẪN
            SheetSpec s1 = new SheetSpec { Name = "HƯỚNG DẪN", ColWidths = new List<double> { 28, 78 } };
            s1.Rows.Add(new List<string> { "MỤC", "HƯỚNG DẪN SỬ DỤNG FILE EXCEL ĐÁP ÁN MẪU" });
            s1.Rows.Add(new List<string> { "1. Quy tắc chung", "Mỗi câu hỏi trong đề cương có một Mã câu duy nhất (ví dụ: Q001, Q002, hoặc Câu 1, Câu 2). Mã câu trong Excel phải khớp với mã câu trong đề cương." });
            s1.Rows.Add(new List<string> { "2. Giữ cấu trúc chuẩn", "Không tự ý xóa tên sheet và tên các cột tiêu đề. Dữ liệu mẫu bên dưới có thể xóa để nhập đáp án thật của bạn." });
            s1.Rows.Add(new List<string> { "3. Sheet TRẮC NGHIỆM", "Nhập 1 đáp án (A, B, C, D) hoặc nhiều đáp án cách nhau bởi dấu phẩy (ví dụ: B,D). Cột Giải thích có thể để trống." });
            s1.Rows.Add(new List<string> { "4. Sheet ĐÚNG SAI", "Điền Đúng hoặc Sai (hoặc Đ / S) vào các cột Ý a, Ý b, Ý c, Ý d tương ứng với từng nhận định." });
            s1.Rows.Add(new List<string> { "5. Sheet TRẢ LỜI NGẮN", "Điền Đáp án chính. Nếu có các cách ghi tương đương (ví dụ 25,0 hoặc 25.0), liệt kê ở cột Đáp án tương đương, cách nhau bằng dấu chấm phẩy (;)." });
            s1.Rows.Add(new List<string> { "6. Sheet ĐIỀN KHUYẾT", "Mỗi chỗ trống là 1 dòng với cùng Mã câu và số thứ tự Vị trí trống (1, 2, 3...)." });
            s1.Rows.Add(new List<string> { "7. Sheet GHÉP NỐI", "Mỗi cặp ghép là 1 dòng với cùng Mã câu: Nội dung cột trái và Đáp án tương ứng bên cột phải." });
            s1.Rows.Add(new List<string> { "8. Sheet SẮP XẾP", "Mỗi bước là 1 dòng với cùng Mã câu, ghi rõ Thứ tự đúng (1, 2, 3...) và Nội dung bước." });
            s1.Rows.Add(new List<string> { "9. Sheet TỰ LUẬN", "Cung cấp Đáp án tham khảo, các Ý chính cần có và Điểm tối đa để học sinh đối chiếu sau khi làm bài." });
            sheets.Add(s1);

            // Sheet 2: TRẮC NGHIỆM
            SheetSpec s2 = new SheetSpec { Name = "TRẮC NGHIỆM", ColWidths = new List<double> { 16, 22, 55 } };
            s2.Rows.Add(new List<string> { "Mã câu", "Đáp án đúng", "Giải thích" });
            s2.Rows.Add(new List<string> { "Q001", "A", "Giải thích mẫu cho câu trắc nghiệm 1 đáp án đúng" });
            s2.Rows.Add(new List<string> { "Q002", "C", "Giải thích mẫu cho câu trắc nghiệm 1 đáp án đúng" });
            s2.Rows.Add(new List<string> { "Q003", "B,D", "Ví dụ câu trắc nghiệm nhiều đáp án đúng (chọn cả B và D)" });
            sheets.Add(s2);

            // Sheet 3: ĐÚNG SAI
            SheetSpec s3 = new SheetSpec { Name = "ĐÚNG SAI", ColWidths = new List<double> { 16, 16, 16, 16, 16 } };
            s3.Rows.Add(new List<string> { "Mã câu", "Ý a", "Ý b", "Ý c", "Ý d" });
            s3.Rows.Add(new List<string> { "Q004", "Đúng", "Sai", "Đúng", "Sai" });
            sheets.Add(s3);

            // Sheet 4: TRẢ LỜI NGẮN
            SheetSpec s4 = new SheetSpec { Name = "TRẢ LỜI NGẮN", ColWidths = new List<double> { 16, 24, 30, 45 } };
            s4.Rows.Add(new List<string> { "Mã câu", "Đáp án", "Đáp án tương đương", "Giải thích" });
            s4.Rows.Add(new List<string> { "Q005", "25", "25,0; 25.0", "Ví dụ câu trả lời ngắn bằng số liệu" });
            sheets.Add(s4);

            // Sheet 5: ĐIỀN KHUYẾT
            SheetSpec s5 = new SheetSpec { Name = "ĐIỀN KHUYẾT", ColWidths = new List<double> { 16, 18, 40 } };
            s5.Rows.Add(new List<string> { "Mã câu", "Vị trí trống", "Đáp án" });
            s5.Rows.Add(new List<string> { "Q006", "1", "Thông tin" });
            s5.Rows.Add(new List<string> { "Q006", "2", "Dữ liệu" });
            sheets.Add(s5);

            // Sheet 6: GHÉP NỐI
            SheetSpec s6 = new SheetSpec { Name = "GHÉP NỐI", ColWidths = new List<double> { 16, 36, 36 } };
            s6.Rows.Add(new List<string> { "Mã câu", "Nội dung cột trái", "Đáp án tương ứng" });
            s6.Rows.Add(new List<string> { "Q007", "Khái niệm A", "Định nghĩa B" });
            s6.Rows.Add(new List<string> { "Q007", "Khái niệm C", "Định nghĩa D" });
            sheets.Add(s6);

            // Sheet 7: SẮP XẾP
            SheetSpec s7 = new SheetSpec { Name = "SẮP XẾP", ColWidths = new List<double> { 16, 18, 52 } };
            s7.Rows.Add(new List<string> { "Mã câu", "Thứ tự đúng", "Nội dung" });
            s7.Rows.Add(new List<string> { "Q008", "1", "Bước thứ nhất" });
            s7.Rows.Add(new List<string> { "Q008", "2", "Bước thứ hai" });
            s7.Rows.Add(new List<string> { "Q008", "3", "Bước thứ ba" });
            sheets.Add(s7);

            // Sheet 8: TỰ LUẬN
            SheetSpec s8 = new SheetSpec { Name = "TỰ LUẬN", ColWidths = new List<double> { 16, 42, 42, 16 } };
            s8.Rows.Add(new List<string> { "Mã câu", "Đáp án tham khảo", "Ý chính cần có", "Điểm tối đa" });
            s8.Rows.Add(new List<string> { "Q009", "Nội dung tham khảo đầy đủ cho câu tự luận", "Ý 1: ...; Ý 2: ...", "2" });
            sheets.Add(s8);

            return BuildXlsxBytes(sheets);
        }

        public static byte[] ExportExamSetXlsx(ExamSet set)
        {
            List<SheetSpec> sheets = new List<SheetSpec>();
            SheetSpec s = new SheetSpec
            {
                Name = "DANH SÁCH CÂU HỎI",
                ColWidths = new List<double> { 12, 16, 22, 50, 32, 36, 18 }
            };
            s.Rows.Add(new List<string> { "Mã câu", "Dạng câu hỏi", "Chủ đề", "Nội dung câu hỏi", "Đáp án đúng", "Giải thích / Ý chính", "Trạng thái" });
            if (set.questions != null)
            {
                foreach (QuestionItem q in set.questions)
                {
                    string ans = q.excelFoundAnswer;
                    if (string.IsNullOrEmpty(ans)) ans = q.correctAnswer;
                    s.Rows.Add(new List<string>
                    {
                        q.code ?? "",
                        q.type ?? "",
                        q.topic ?? "",
                        q.prompt ?? "",
                        ans ?? "",
                        !string.IsNullOrEmpty(q.explanation) ? q.explanation : (q.keyPoints ?? ""),
                        q.matchStatus ?? ""
                    });
                }
            }
            sheets.Add(s);
            return BuildXlsxBytes(sheets);
        }

        public static byte[] ExportAttemptsXlsx(ExamSet set, List<StudentAttempt> attempts)
        {
            List<SheetSpec> sheets = new List<SheetSpec>();
            SheetSpec s = new SheetSpec
            {
                Name = "KẾT QUẢ HỌC SINH",
                ColWidths = new List<double> { 26, 16, 14, 14, 14, 14, 16, 24 }
            };
            s.Rows.Add(new List<string> { "Học sinh", "Lớp", "Chế độ", "Số câu đúng", "Số câu sai", "Chưa làm", "Điểm (/10)", "Thời gian nộp" });
            foreach (StudentAttempt a in attempts)
            {
                s.Rows.Add(new List<string>
                {
                    a.studentName ?? "Ẩn danh",
                    a.studentClass ?? "",
                    a.mode == "exam" ? "Kiểm tra" : "Luyện tập",
                    a.correctCount.ToString(CultureInfo.InvariantCulture),
                    a.wrongCount.ToString(CultureInfo.InvariantCulture),
                    a.unansweredCount.ToString(CultureInfo.InvariantCulture),
                    a.scoreOutOfTen.ToString("0.##", CultureInfo.InvariantCulture),
                    a.submittedAt ?? ""
                });
            }
            sheets.Add(s);
            return BuildXlsxBytes(sheets);
        }

        public static byte[] BuildXlsxBytes(List<SheetSpec> sheets)
        {
            // Collect shared strings
            List<string> sharedStrings = new List<string>();
            Dictionary<string, int> ssMap = new Dictionary<string, int>();
            Func<string, int> intern = delegate(string val)
            {
                string safe = val ?? "";
                int idx;
                if (ssMap.TryGetValue(safe, out idx)) return idx;
                idx = sharedStrings.Count;
                sharedStrings.Add(safe);
                ssMap[safe] = idx;
                return idx;
            };

            foreach (SheetSpec sh in sheets)
            {
                foreach (List<string> r in sh.Rows)
                {
                    foreach (string c in r) intern(c);
                }
            }

            using (MemoryStream ms = new MemoryStream())
            {
                using (ZipArchive zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
                {
                    // [Content_Types].xml
                    StringBuilder ct = new StringBuilder();
                    ct.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
                    ct.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
                    ct.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
                    ct.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
                    ct.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
                    ct.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
                    ct.Append("<Override PartName=\"/xl/sharedStrings.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml\"/>");
                    for (int i = 1; i <= sheets.Count; i++)
                    {
                        ct.Append("<Override PartName=\"/xl/worksheets/sheet" + i + ".xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
                    }
                    ct.Append("</Types>");
                    WriteZipText(zip, "[Content_Types].xml", ct.ToString());

                    // _rels/.rels
                    WriteZipText(zip, "_rels/.rels",
                        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                        "</Relationships>");

                    // xl/_rels/workbook.xml.rels
                    StringBuilder wrels = new StringBuilder();
                    wrels.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
                    wrels.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
                    for (int i = 1; i <= sheets.Count; i++)
                    {
                        wrels.Append("<Relationship Id=\"rId" + i + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet" + i + ".xml\"/>");
                    }
                    wrels.Append("<Relationship Id=\"rId" + (sheets.Count + 1) + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
                    wrels.Append("<Relationship Id=\"rId" + (sheets.Count + 2) + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings\" Target=\"sharedStrings.xml\"/>");
                    wrels.Append("</Relationships>");
                    WriteZipText(zip, "xl/_rels/workbook.xml.rels", wrels.ToString());

                    // xl/workbook.xml
                    StringBuilder wbXml = new StringBuilder();
                    wbXml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
                    wbXml.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
                    wbXml.Append("<sheets>");
                    for (int i = 0; i < sheets.Count; i++)
                    {
                        wbXml.Append("<sheet name=\"" + XmlEscape(sheets[i].Name) + "\" sheetId=\"" + (i + 1) + "\" r:id=\"rId" + (i + 1) + "\"/>");
                    }
                    wbXml.Append("</sheets></workbook>");
                    WriteZipText(zip, "xl/workbook.xml", wbXml.ToString());

                    // xl/styles.xml (style 0: body with wrap & border; style 1: blue bold header)
                    string stylesXml =
                        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                        "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
                        "<fonts count=\"2\">" +
                        "<font><sz val=\"11\"/><color rgb=\"FF0F172A\"/><name val=\"Times New Roman\"/></font>" +
                        "<font><b/><sz val=\"11\"/><color rgb=\"FFFFFFFF\"/><name val=\"Times New Roman\"/></font>" +
                        "</fonts>" +
                        "<fills count=\"3\">" +
                        "<fill><patternFill patternType=\"none\"/></fill>" +
                        "<fill><patternFill patternType=\"gray125\"/></fill>" +
                        "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF1E3A8A\"/></patternFill></fill>" +
                        "</fills>" +
                        "<borders count=\"2\">" +
                        "<border><left/><right/><top/><bottom/><diagonal/></border>" +
                        "<border><left style=\"thin\"><color rgb=\"FFCBD5E1\"/></left><right style=\"thin\"><color rgb=\"FFCBD5E1\"/></right><top style=\"thin\"><color rgb=\"FFCBD5E1\"/></top><bottom style=\"thin\"><color rgb=\"FFCBD5E1\"/></bottom></border>" +
                        "</borders>" +
                        "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                        "<cellXfs count=\"2\">" +
                        "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment vertical=\"top\" wrapText=\"1\"/></xf>" +
                        "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"center\" vertical=\"center\" wrapText=\"1\"/></xf>" +
                        "</cellXfs>" +
                        "</styleSheet>";
                    WriteZipText(zip, "xl/styles.xml", stylesXml);

                    // xl/sharedStrings.xml
                    StringBuilder ssXml = new StringBuilder();
                    ssXml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
                    ssXml.Append("<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" count=\"" + sharedStrings.Count + "\" uniqueCount=\"" + sharedStrings.Count + "\">");
                    foreach (string str in sharedStrings)
                    {
                        ssXml.Append("<si><t xml:space=\"preserve\">" + XmlEscape(str) + "</t></si>");
                    }
                    ssXml.Append("</sst>");
                    WriteZipText(zip, "xl/sharedStrings.xml", ssXml.ToString());

                    // xl/worksheets/sheet*.xml
                    for (int sIdx = 0; sIdx < sheets.Count; sIdx++)
                    {
                        SheetSpec sh = sheets[sIdx];
                        StringBuilder ws = new StringBuilder();
                        ws.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
                        ws.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
                        if (sh.ColWidths.Count > 0)
                        {
                            ws.Append("<cols>");
                            for (int c = 0; c < sh.ColWidths.Count; c++)
                            {
                                ws.Append("<col min=\"" + (c + 1) + "\" max=\"" + (c + 1) + "\" width=\"" + sh.ColWidths[c].ToString(CultureInfo.InvariantCulture) + "\" customWidth=\"1\"/>");
                            }
                            ws.Append("</cols>");
                        }
                        ws.Append("<sheetData>");
                        for (int r = 0; r < sh.Rows.Count; r++)
                        {
                            int styleId = (r == 0) ? 1 : 0;
                            ws.Append("<row r=\"" + (r + 1) + "\">");
                            List<string> row = sh.Rows[r];
                            for (int c = 0; c < row.Count; c++)
                            {
                                string colRef = ColLetter(c) + (r + 1);
                                int strIdx = ssMap[row[c] ?? ""];
                                ws.Append("<c r=\"" + colRef + "\" t=\"s\" s=\"" + styleId + "\"><v>" + strIdx + "</v></c>");
                            }
                            ws.Append("</row>");
                        }
                        ws.Append("</sheetData></worksheet>");
                        WriteZipText(zip, "xl/worksheets/sheet" + (sIdx + 1) + ".xml", ws.ToString());
                    }
                }
                return ms.ToArray();
            }
        }

        private static string ColLetter(int colIndex)
        {
            string res = "";
            int n = colIndex + 1;
            while (n > 0)
            {
                int rem = (n - 1) % 26;
                res = (char)('A' + rem) + res;
                n = (n - 1) / 26;
            }
            return res;
        }

        private static void WriteZipText(ZipArchive zip, string entryName, string content)
        {
            ZipArchiveEntry e = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            using (Stream s = e.Open())
            using (StreamWriter sw = new StreamWriter(s, new UTF8Encoding(false)))
            {
                sw.Write(content);
            }
        }

        private static string XmlEscape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (c == '&') sb.Append("&amp;");
                else if (c == '<') sb.Append("&lt;");
                else if (c == '>') sb.Append("&gt;");
                else if (c == '"') sb.Append("&quot;");
                else if (c == '\'') sb.Append("&apos;");
                else if (c >= 0x20 || c == '\t' || c == '\n' || c == '\r') sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
