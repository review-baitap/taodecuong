using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ExamPlatform
{
    public static class Reconciler
    {
        public class ExcelAnswerRow
        {
            public string sheetName;
            public string sheetRole;
            public int rowNumber; // 1-based Excel row
            public string rawCode;
            public string normCode;
            public Dictionary<string, string> fields = new Dictionary<string, string>();
        }

        public static string NormalizeCode(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return "";
            string s = XlsxEngine.NormalizeText(code);
            s = Regex.Replace(s, @"^(cau hoi|cau|bai|question|q)\s*[:.\-#]*\s*", "");
            s = Regex.Replace(s, @"\s+", "");
            // Strip leading zeros on pure numbers or number+letter (e.g. 001 -> 1, 01a -> 1a)
            Match m = Regex.Match(s, @"^0*(\d+)([a-z]*)$");
            if (m.Success)
            {
                return m.Groups[1].Value + m.Groups[2].Value;
            }
            return s;
        }

        public static void Reconcile(ExamSet set, ExcelWorkbookData wb)
        {
            if (set == null || set.questions == null) return;

            // 1. Detect duplicate codes in outline
            Dictionary<string, int> outlineCodeCounts = new Dictionary<string, int>();
            for (int i = 0; i < set.questions.Count; i++)
            {
                QuestionItem q = set.questions[i];
                q.order = i + 1;
                if (string.IsNullOrWhiteSpace(q.code)) q.code = "Q" + (i + 1).ToString("000");
                string nc = NormalizeCode(q.code);
                if (!string.IsNullOrEmpty(nc))
                {
                    int cnt = 0;
                    outlineCodeCounts.TryGetValue(nc, out cnt);
                    outlineCodeCounts[nc] = cnt + 1;
                }
            }

            // 2. Collect all answer rows from Excel workbook (excluding HƯỚNG DẪN)
            Dictionary<string, List<ExcelAnswerRow>> excelByCode = new Dictionary<string, List<ExcelAnswerRow>>();
            if (wb != null && wb.sheets != null)
            {
                foreach (ExcelSheetData sheet in wb.sheets)
                {
                    if (sheet.detectedRole == "instructions" || sheet.detectedRole == "empty") continue;
                    int codeCol = -1;
                    if (sheet.columnMap != null && sheet.columnMap.ContainsKey("code"))
                        codeCol = sheet.columnMap["code"];
                    else if (sheet.headers.Count >= 2)
                        codeCol = 0;

                    if (codeCol < 0) continue;

                    for (int r = sheet.headerRowIndex + 1; r < sheet.rows.Count; r++)
                    {
                        List<string> row = sheet.rows[r];
                        if (codeCol >= row.Count) continue;
                        string rawCode = (row[codeCol] ?? "").Trim();
                        if (string.IsNullOrEmpty(rawCode)) continue;

                        string normCode = NormalizeCode(rawCode);
                        if (string.IsNullOrEmpty(normCode)) continue;

                        ExcelAnswerRow er = new ExcelAnswerRow();
                        er.sheetName = sheet.name;
                        er.sheetRole = sheet.detectedRole;
                        er.rowNumber = r + 1;
                        er.rawCode = rawCode;
                        er.normCode = normCode;

                        if (sheet.columnMap != null)
                        {
                            foreach (KeyValuePair<string, int> kv in sheet.columnMap)
                            {
                                if (kv.Value >= 0 && kv.Value < row.Count)
                                {
                                    er.fields[kv.Key] = (row[kv.Value] ?? "").Trim();
                                }
                            }
                        }
                        // Generic fallback: if no "answer" mapped but >=2 cols, take col 1 as answer
                        if (!er.fields.ContainsKey("answer") && row.Count > 1 && codeCol == 0 && sheet.detectedRole == "generic")
                        {
                            er.fields["answer"] = (row[1] ?? "").Trim();
                            if (row.Count > 2) er.fields["explanation"] = (row[2] ?? "").Trim();
                        }

                        List<ExcelAnswerRow> bucket;
                        if (!excelByCode.TryGetValue(normCode, out bucket))
                        {
                            bucket = new List<ExcelAnswerRow>();
                            excelByCode[normCode] = bucket;
                        }
                        bucket.Add(er);
                    }
                }
            }

            // 3. Match each question
            foreach (QuestionItem q in set.questions)
            {
                string nc = NormalizeCode(q.code);
                bool hasOutlineDup = outlineCodeCounts.ContainsKey(nc) && outlineCodeCounts[nc] > 1;

                List<ExcelAnswerRow> rows;
                excelByCode.TryGetValue(nc, out rows);

                if (rows == null || rows.Count == 0)
                {
                    q.excelMatched = false;
                    q.excelFoundAnswer = "Chưa tìm thấy";
                    q.excelSheet = "";
                    q.excelRow = 0;
                    q.matchStatus = hasOutlineDup ? "duplicate_code" : "missing_answer";
                    q.statusDetail = hasOutlineDup
                        ? "Mã câu '" + q.code + "' bị trùng trong đề cương và chưa tìm thấy đáp án."
                        : "Không tìm thấy mã câu '" + q.code + "' trong file Excel đáp án.";
                    continue;
                }

                ExcelAnswerRow first = rows[0];
                q.excelSheet = first.sheetName;
                q.excelRow = first.rowNumber;

                // Apply matched answer based on question type & Excel sheet role
                ApplyMatchedRows(q, rows, hasOutlineDup);
            }

            ComputeQualitySummary(set);
        }

        private static void ApplyMatchedRows(QuestionItem q, List<ExcelAnswerRow> rows, bool hasOutlineDup)
        {
            ExcelAnswerRow first = rows[0];
            string role = first.sheetRole;

            if (hasOutlineDup)
            {
                q.excelMatched = false;
                q.matchStatus = "duplicate_code";
                q.statusDetail = "Mã câu '" + q.code + "' bị trùng trong đề cương.";
                q.excelFoundAnswer = GetField(first, "answer");
                return;
            }

            // Multi-row types: fill_blank, matching, ordering
            if (q.type == "fill_blank" || role == "fill_blank")
            {
                if (q.type != "fill_blank" && q.options.Count >= 2)
                {
                    q.excelMatched = false;
                    q.matchStatus = "conflict";
                    q.excelFoundAnswer = GetField(first, "answer");
                    q.statusDetail = "Mâu thuẫn: đề cương là trắc nghiệm nhưng đáp án nằm ở sheet ĐIỀN KHUYẾT.";
                    return;
                }
                q.type = "fill_blank";
                List<string> summaryParts = new List<string>();
                Dictionary<string, string> slotAnswers = new Dictionary<string, string>();
                foreach (ExcelAnswerRow r in rows)
                {
                    string slot = GetField(r, "slot");
                    if (string.IsNullOrEmpty(slot)) slot = (slotAnswers.Count + 1).ToString();
                    string ans = GetField(r, "answer");
                    if (!string.IsNullOrEmpty(ans))
                    {
                        slotAnswers[slot] = ans;
                        summaryParts.Add("[" + slot + "] " + ans);
                    }
                }
                if (slotAnswers.Count == 0)
                {
                    q.excelMatched = false;
                    q.matchStatus = "missing_answer";
                    q.excelFoundAnswer = "Chưa tìm thấy";
                    q.statusDetail = "Dòng ĐIỀN KHUYẾT chưa có đáp án.";
                    return;
                }
                // Sync into q.subItems
                if (q.subItems.Count == 0)
                {
                    foreach (KeyValuePair<string, string> kv in slotAnswers)
                    {
                        q.subItems.Add(new SubItem { key = kv.Key, text = "Vị trí trống " + kv.Key, correctAnswer = kv.Value });
                    }
                }
                else
                {
                    foreach (SubItem sub in q.subItems)
                    {
                        string ans;
                        if (slotAnswers.TryGetValue(sub.key, out ans)) sub.correctAnswer = ans;
                    }
                }
                q.excelFoundAnswer = string.Join("; ", summaryParts.ToArray());
                q.excelMatched = true;
                q.matchStatus = (q.aiConfidence < 0.75) ? "needs_review" : "matched";
                q.statusDetail = q.matchStatus == "matched" ? "Đã khớp " + slotAnswers.Count + " vị trí trống." : "Độ tin cậy AI thấp, cần kiểm tra.";
                return;
            }

            if (q.type == "matching" || role == "matching")
            {
                q.type = "matching";
                List<SubItem> pairs = new List<SubItem>();
                List<string> summaryParts = new List<string>();
                int idx = 1;
                foreach (ExcelAnswerRow r in rows)
                {
                    string left = GetField(r, "left_item");
                    string right = GetField(r, "right_match");
                    if (string.IsNullOrEmpty(right)) right = GetField(r, "answer");
                    if (!string.IsNullOrEmpty(left) && !string.IsNullOrEmpty(right))
                    {
                        pairs.Add(new SubItem { key = idx.ToString(), text = left, rightText = right, correctAnswer = right });
                        summaryParts.Add(left + " → " + right);
                        idx++;
                    }
                }
                if (pairs.Count == 0)
                {
                    q.excelMatched = false;
                    q.matchStatus = "format_error";
                    q.excelFoundAnswer = "Thiếu cặp ghép";
                    q.statusDetail = "Sheet GHÉP NỐI thiếu cột trái hoặc đáp án tương ứng.";
                    return;
                }
                q.subItems = pairs;
                q.excelFoundAnswer = string.Join("; ", summaryParts.ToArray());
                q.excelMatched = true;
                q.matchStatus = (q.aiConfidence < 0.75) ? "needs_review" : "matched";
                q.statusDetail = "Đã khớp " + pairs.Count + " cặp ghép nối.";
                return;
            }

            if (q.type == "ordering" || role == "ordering")
            {
                q.type = "ordering";
                List<SubItem> steps = new List<SubItem>();
                foreach (ExcelAnswerRow r in rows)
                {
                    string posStr = GetField(r, "order_pos");
                    string content = GetField(r, "content");
                    if (string.IsNullOrEmpty(content)) content = GetField(r, "answer");
                    int pos = steps.Count + 1;
                    int.TryParse(posStr, out pos);
                    if (pos <= 0) pos = steps.Count + 1;
                    if (!string.IsNullOrEmpty(content))
                    {
                        steps.Add(new SubItem { key = "s" + pos, text = content, orderIndex = pos, correctAnswer = pos.ToString() });
                    }
                }
                if (steps.Count < 2)
                {
                    q.excelMatched = false;
                    q.matchStatus = "format_error";
                    q.excelFoundAnswer = "Thiếu bước sắp xếp";
                    q.statusDetail = "Câu SẮP XẾP cần ít nhất 2 bước có thứ tự đúng.";
                    return;
                }
                steps.Sort(delegate(SubItem a, SubItem b) { return a.orderIndex.CompareTo(b.orderIndex); });
                q.subItems = steps;
                List<string> labels = new List<string>();
                foreach (SubItem st in steps) labels.Add(st.orderIndex + ". " + st.text);
                q.excelFoundAnswer = string.Join(" → ", labels.ToArray());
                q.excelMatched = true;
                q.matchStatus = (q.aiConfidence < 0.75) ? "needs_review" : "matched";
                q.statusDetail = "Đã khớp " + steps.Count + " bước sắp xếp.";
                return;
            }

            // Duplicate Excel row check for single-row question types
            if (rows.Count > 1)
            {
                q.excelMatched = false;
                q.matchStatus = "duplicate_code";
                q.excelFoundAnswer = GetField(first, "answer");
                q.statusDetail = "Mã câu '" + q.code + "' xuất hiện " + rows.Count + " lần trong file Excel.";
                return;
            }

            if (q.type == "true_false" || role == "true_false")
            {
                if (q.type == "mcq_single" && q.options.Count >= 3 && role == "true_false")
                {
                    q.excelMatched = false;
                    q.matchStatus = "conflict";
                    q.statusDetail = "Mâu thuẫn: đề cương dạng trắc nghiệm A/B/C/D nhưng đáp án nằm ở sheet ĐÚNG SAI.";
                    return;
                }
                q.type = "true_false";
                string[] keys = new[] { "a", "b", "c", "d" };
                string[] fieldNames = new[] { "statement_a", "statement_b", "statement_c", "statement_d" };
                List<string> parts = new List<string>();
                for (int i = 0; i < 4; i++)
                {
                    string val = NormalizeTrueFalse(GetField(first, fieldNames[i]));
                    if (string.IsNullOrEmpty(val) && i == 0) val = NormalizeTrueFalse(GetField(first, "answer"));
                    if (!string.IsNullOrEmpty(val))
                    {
                        parts.Add(keys[i] + ": " + val);
                        SubItem target = null;
                        foreach (SubItem s in q.subItems)
                        {
                            if (string.Equals(s.key, keys[i], StringComparison.OrdinalIgnoreCase)) { target = s; break; }
                        }
                        if (target != null) target.correctAnswer = val;
                        else if (q.subItems.Count == 0 && i == 0)
                        {
                            q.subItems.Add(new SubItem { key = "a", text = q.prompt, correctAnswer = val });
                        }
                    }
                }
                if (parts.Count == 0)
                {
                    q.excelMatched = false;
                    q.matchStatus = "format_error";
                    q.excelFoundAnswer = "Sai định dạng";
                    q.statusDetail = "Đáp án Đúng/Sai phải là Đúng hoặc Sai (Đ/S).";
                    return;
                }
                q.excelFoundAnswer = string.Join(" | ", parts.ToArray());
                q.correctAnswer = q.excelFoundAnswer;
                q.explanation = GetField(first, "explanation");
                q.excelMatched = true;
                q.matchStatus = (q.aiConfidence < 0.75) ? "needs_review" : "matched";
                q.statusDetail = "Đã khớp đáp án Đúng/Sai.";
                return;
            }

            if (q.type == "essay" || role == "essay")
            {
                q.type = "essay";
                string refAns = GetField(first, "answer");
                string keyPts = GetField(first, "key_points");
                string maxScoreStr = GetField(first, "max_score");
                double ms;
                if (double.TryParse(maxScoreStr.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out ms) && ms > 0)
                    q.maxScore = ms;

                if (string.IsNullOrEmpty(refAns) && string.IsNullOrEmpty(keyPts))
                {
                    q.excelMatched = false;
                    q.matchStatus = "missing_answer";
                    q.excelFoundAnswer = "Chưa có đáp án tham khảo";
                    q.statusDetail = "Câu tự luận cần ít nhất Đáp án tham khảo hoặc Ý chính cần có.";
                    return;
                }
                q.correctAnswer = refAns;
                q.keyPoints = keyPts;
                q.excelFoundAnswer = !string.IsNullOrEmpty(refAns) ? refAns : keyPts;
                q.excelMatched = true;
                q.matchStatus = "matched";
                q.statusDetail = "Đã khớp hướng dẫn chấm tự luận.";
                return;
            }

            if (q.type == "short_answer" || role == "short_answer")
            {
                string ans = GetField(first, "answer");
                if (string.IsNullOrEmpty(ans))
                {
                    q.excelMatched = false;
                    q.matchStatus = "missing_answer";
                    q.excelFoundAnswer = "Chưa tìm thấy";
                    q.statusDetail = "Ô đáp án trong Excel đang trống.";
                    return;
                }
                q.type = "short_answer";
                q.correctAnswer = ans;
                q.acceptableAnswers.Clear();
                q.acceptableAnswers.Add(ans);
                string eqRaw = GetField(first, "equivalents");
                if (!string.IsNullOrEmpty(eqRaw))
                {
                    string[] eqs = eqRaw.Split(new[] { ';', '|' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (string eq in eqs)
                    {
                        string t = eq.Trim();
                        if (t.Length > 0 && !q.acceptableAnswers.Contains(t)) q.acceptableAnswers.Add(t);
                    }
                }
                q.explanation = GetField(first, "explanation");
                q.excelFoundAnswer = ans + (q.acceptableAnswers.Count > 1 ? " (+" + (q.acceptableAnswers.Count - 1) + " tương đương)" : "");
                q.excelMatched = true;
                q.matchStatus = (q.aiConfidence < 0.75) ? "needs_review" : "matched";
                q.statusDetail = "Đã khớp đáp án trả lời ngắn.";
                return;
            }

            // Default: MCQ (single or multi) or generic
            string rawAns = GetField(first, "answer");
            if (string.IsNullOrEmpty(rawAns))
            {
                q.excelMatched = false;
                q.matchStatus = "missing_answer";
                q.excelFoundAnswer = "Chưa tìm thấy";
                q.statusDetail = "Ô đáp án đang trống trong Excel.";
                return;
            }

            q.explanation = GetField(first, "explanation");
            if (q.type == "mcq_single" || q.type == "mcq_multi" || role == "mcq")
            {
                // Validate letters A..H
                string cleaned = Regex.Replace(rawAns.ToUpperInvariant(), @"\s+", "");
                string[] tokens = cleaned.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
                bool validLetters = tokens.Length > 0;
                foreach (string tk in tokens)
                {
                    if (tk.Length != 1 || tk[0] < 'A' || tk[0] > 'H')
                    {
                        validLetters = false;
                        break;
                    }
                }
                if (!validLetters)
                {
                    q.excelMatched = false;
                    q.matchStatus = "format_error";
                    q.excelFoundAnswer = rawAns;
                    q.statusDetail = "Đáp án '" + rawAns + "' không đúng định dạng trắc nghiệm (A, B, C, D hoặc B,D).";
                    return;
                }
                if (tokens.Length > 1) q.type = "mcq_multi";
                else if (q.type != "mcq_multi") q.type = "mcq_single";

                // Verify option letters exist in question options (if options extracted)
                if (q.options != null && q.options.Count > 0)
                {
                    HashSet<string> optKeys = new HashSet<string>();
                    foreach (OptionItem op in q.options) optKeys.Add((op.key ?? "").ToUpperInvariant());
                    foreach (string tk in tokens)
                    {
                        if (!optKeys.Contains(tk))
                        {
                            q.excelMatched = false;
                            q.matchStatus = "conflict";
                            q.excelFoundAnswer = string.Join(",", tokens);
                            q.statusDetail = "Đáp án '" + tk + "' không tồn tại trong các phương án của câu hỏi.";
                            return;
                        }
                    }
                }

                q.correctAnswer = string.Join(",", tokens);
                q.excelFoundAnswer = q.correctAnswer;
                q.excelMatched = true;
                q.matchStatus = (q.aiConfidence < 0.75) ? "needs_review" : "matched";
                q.statusDetail = q.matchStatus == "matched" ? "Đã đối chiếu thành công." : "Độ tin cậy AI thấp, vui lòng kiểm tra lại nội dung câu hỏi.";
                return;
            }

            // Generic / special fallback
            q.correctAnswer = rawAns;
            q.excelFoundAnswer = rawAns;
            q.excelMatched = true;
            q.matchStatus = (q.type == "special" || q.aiConfidence < 0.75) ? "needs_review" : "matched";
            q.statusDetail = q.matchStatus == "matched" ? "Đã khớp đáp án." : "Dạng câu hỏi cần giáo viên xác nhận cách hiển thị.";
        }

        private static string GetField(ExcelAnswerRow r, string key)
        {
            string val;
            if (r.fields.TryGetValue(key, out val)) return val ?? "";
            return "";
        }

        private static string NormalizeTrueFalse(string val)
        {
            string n = XlsxEngine.NormalizeText(val);
            if (n == "dung" || n == "d" || n == "true" || n == "t" || n == "1" || n == "x") return "Đúng";
            if (n == "sai" || n == "s" || n == "false" || n == "f" || n == "0") return "Sai";
            return "";
        }

        public static void ComputeQualitySummary(ExamSet set)
        {
            QualitySummary qs = new QualitySummary();
            if (set.questions == null)
            {
                set.qualitySummary = qs;
                return;
            }

            qs.totalQuestions = set.questions.Count;
            bool allResolved = set.questions.Count > 0;

            foreach (QuestionItem q in set.questions)
            {
                switch (q.type)
                {
                    case "mcq_single":
                    case "mcq_multi": qs.mcqCount++; break;
                    case "true_false": qs.trueFalseCount++; break;
                    case "short_answer": qs.shortAnswerCount++; break;
                    case "fill_blank": qs.fillBlankCount++; break;
                    case "matching": qs.matchingCount++; break;
                    case "ordering": qs.orderingCount++; break;
                    case "essay": qs.essayCount++; break;
                    default: qs.otherCount++; break;
                }

                if (q.matchStatus == "matched") qs.matchedCount++;
                else if (q.matchStatus == "missing_answer") qs.missingAnswerCount++;
                else if (q.matchStatus == "duplicate_code") qs.duplicateCount++;
                else if (q.matchStatus == "conflict" || q.matchStatus == "format_error") qs.conflictCount++;
                else qs.needsReviewCount++;

                if (q.teacherConfirmed) qs.confirmedCount++;

                if (q.matchStatus != "matched" && !q.teacherConfirmed)
                {
                    allResolved = false;
                }
            }

            qs.readyToPublish = allResolved;
            set.qualitySummary = qs;
        }
    }
}
