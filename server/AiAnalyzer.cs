using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ExamPlatform
{
    public class AiAnalysisResult
    {
        public string subject;
        public string grade;
        public string title;
        public List<string> topics = new List<string>();
        public List<QuestionItem> questions = new List<QuestionItem>();
    }

    public static class AiAnalyzer
    {
        static AiAnalyzer()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)3072;
        }

        private static string BuildSystemPrompt()
        {
            return
                "Bạn là chuyên gia khảo thí giáo dục và phân tích đề cương tiếng Việt. " +
                "Nhiệm vụ: đọc hiểu toàn bộ nội dung đề cương được cung cấp, nhận diện chính xác TẤT CẢ các câu hỏi (không bỏ sót câu nào, không bỏ câu con), " +
                "phân loại đúng dạng câu hỏi và giữ nguyên tuyệt đối nội dung chuyên môn, công thức toán/lý/hóa, ký hiệu, bảng biểu và thẻ ảnh [[IMAGE:...]].\n\n" +
                "QUY TẮC BẮT BUỘC:\n" +
                "1. KHÔNG tự ý bổ sung câu hỏi không có trong tài liệu.\n" +
                "2. KHÔNG tự bịa đáp án để lấp chỗ trống. Nếu tài liệu không ghi đáp án, để correctAnswer rỗng \"\".\n" +
                "3. KHÔNG biến câu tự luận thành trắc nghiệm. KHÔNG sửa kiến thức chuyên môn.\n" +
                "4. Bảo toàn dữ kiện chung (đoạn văn, bảng số liệu, đề bài chung nhiều ý nhỏ) vào trường sharedContext cho các câu liên quan.\n" +
                "5. Trả về DUY NHẤT JSON hợp lệ (không markdown ```json), đúng schema sau:\n" +
                "{\n" +
                "  \"subject\": \"Tên môn học (hoặc rỗng nếu không rõ)\",\n" +
                "  \"grade\": \"Khối lớp (vd: Lớp 10)\",\n" +
                "  \"title\": \"Tên đề cương\",\n" +
                "  \"topics\": [\"Chủ đề 1\", \"Chủ đề 2\"],\n" +
                "  \"questions\": [\n" +
                "    {\n" +
                "      \"code\": \"Q001 (hoặc mã câu gốc như Câu 1, Q001)\",\n" +
                "      \"topic\": \"Tên chủ đề chứa câu này\",\n" +
                "      \"type\": \"Một trong: mcq_single | mcq_multi | true_false | short_answer | fill_blank | matching | ordering | essay | special\",\n" +
                "      \"rawTypeLabel\": \"Tên dạng bài gốc trong đề cương\",\n" +
                "      \"sharedContext\": \"Dữ kiện chung / đoạn văn / bảng biểu nếu có\",\n" +
                "      \"prompt\": \"Nội dung câu hỏi (giữ nguyên công thức, ký hiệu, thẻ [[IMAGE:...]])\",\n" +
                "      \"options\": [{\"key\": \"A\", \"text\": \"...\"}, {\"key\": \"B\", \"text\": \"...\"}],\n" +
                "      \"subItems\": [\n" +
                "        {\"key\": \"a\", \"text\": \"Nội dung ý a (cho Đúng/Sai) hoặc nội dung cột trái (Ghép nối) hoặc bước (Sắp xếp) hoặc chỗ trống số 1 (Điền khuyết)\", \"rightText\": \"\", \"orderIndex\": 1}\n" +
                "      ],\n" +
                "      \"aiConfidence\": 0.95,\n" +
                "      \"aiNote\": \"Ghi chú nếu dạng đặc biệt hoặc độ tin cậy thấp\"\n" +
                "    }\n" +
                "  ]\n" +
                "}";
        }

        public static Dictionary<string, object> TestConnection(AiConfig cfg)
        {
            Dictionary<string, object> res = new Dictionary<string, object>();
            if (cfg == null || string.IsNullOrWhiteSpace(cfg.apiKey))
            {
                res["ok"] = false;
                res["message"] = "Chưa nhập API Key.";
                return res;
            }
            try
            {
                string reply = CallModel(cfg, "Bạn là trợ lý kiểm tra kết nối. Chỉ trả lời: OK.", "Trả lời ngắn gọn chữ OK.", null);
                res["ok"] = !string.IsNullOrEmpty(reply);
                res["message"] = "Kết nối thành công tới " + cfg.provider + " (" + cfg.model + ").";
                res["reply"] = reply;
            }
            catch (Exception ex)
            {
                res["ok"] = false;
                res["message"] = "Lỗi kết nối AI: " + ex.Message;
            }
            return res;
        }

        public static List<string> SplitIntoChunks(string text, int chunkSize)
        {
            List<string> chunks = new List<string>();
            if (string.IsNullOrEmpty(text)) return chunks;
            if (chunkSize < 3000) chunkSize = 8000;
            if (text.Length <= chunkSize)
            {
                chunks.Add(text);
                return chunks;
            }

            string[] lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            StringBuilder current = new StringBuilder();
            string lastTopicLine = "";

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                string trimmed = line.Trim();
                if (Regex.IsMatch(trimmed, @"^(Phần|PHẦN|Chủ đề|CHỦ ĐỀ|Chương|CHƯƠNG|Bài|BÀI|[IVX]+\.)\s"))
                {
                    lastTopicLine = trimmed;
                }

                bool isQuestionBoundary = Regex.IsMatch(trimmed, @"^(Câu|CÂU|Question|Bài|Q)\s*\d+", RegexOptions.IgnoreCase);
                if (current.Length > chunkSize && isQuestionBoundary)
                {
                    chunks.Add(current.ToString());
                    current.Clear();
                    if (!string.IsNullOrEmpty(lastTopicLine))
                    {
                        current.AppendLine("[Ngữ cảnh chủ đề hiện tại: " + lastTopicLine + "]");
                    }
                }
                current.AppendLine(line);
            }

            if (current.Length > 0) chunks.Add(current.ToString());
            return chunks;
        }

        public static AiAnalysisResult AnalyzeChunkWithAi(AiConfig cfg, string chunkText, int chunkIdx, int totalChunks, string pdfBase64IfWhole)
        {
            string sysPrompt = BuildSystemPrompt();
            string userPrompt = "Phân tích phần " + (chunkIdx + 1) + "/" + totalChunks + " của đề cương sau và trích xuất ĐẦY ĐỦ tất cả câu hỏi theo đúng JSON schema:\n\n" + chunkText;
            if (!string.IsNullOrEmpty(pdfBase64IfWhole))
            {
                userPrompt = "Đọc toàn bộ tệp PDF đề cương đính kèm và trích xuất ĐẦY ĐỦ tất cả câu hỏi theo đúng JSON schema. Nếu có text trích xuất kèm theo:\n" + chunkText;
            }

            string rawResponse = CallModel(cfg, sysPrompt, userPrompt, pdfBase64IfWhole);
            return ParseAiJsonResponse(rawResponse);
        }

        private static string CallModel(AiConfig cfg, string systemPrompt, string userPrompt, string pdfBase64)
        {
            string provider = (cfg.provider ?? "gemini").ToLowerInvariant();
            if (provider == "gemini")
            {
                return CallGemini(cfg, systemPrompt, userPrompt, pdfBase64);
            }
            if (provider == "anthropic")
            {
                return CallAnthropic(cfg, systemPrompt, userPrompt);
            }
            return CallOpenAiCompatible(cfg, systemPrompt, userPrompt);
        }

        private static string CallGemini(AiConfig cfg, string systemPrompt, string userPrompt, string pdfBase64)
        {
            string model = string.IsNullOrWhiteSpace(cfg.model) ? "gemini-2.5-flash" : cfg.model.Trim();
            string baseUrl = string.IsNullOrWhiteSpace(cfg.baseUrl) ? "https://generativelanguage.googleapis.com" : cfg.baseUrl.TrimEnd('/');
            string url = baseUrl + "/v1beta/models/" + Uri.EscapeDataString(model) + ":generateContent?key=" + Uri.EscapeDataString(cfg.apiKey.Trim());

            List<object> parts = new List<object>();
            if (!string.IsNullOrEmpty(pdfBase64))
            {
                Dictionary<string, object> inlineData = new Dictionary<string, object>();
                inlineData["mimeType"] = "application/pdf";
                inlineData["data"] = pdfBase64;
                Dictionary<string, object> pdfPart = new Dictionary<string, object>();
                pdfPart["inlineData"] = inlineData;
                parts.Add(pdfPart);
            }
            Dictionary<string, object> textPart = new Dictionary<string, object>();
            textPart["text"] = userPrompt;
            parts.Add(textPart);

            Dictionary<string, object> sysPart = new Dictionary<string, object>();
            sysPart["text"] = systemPrompt;
            Dictionary<string, object> sysInstruction = new Dictionary<string, object>();
            sysInstruction["parts"] = new object[] { sysPart };

            Dictionary<string, object> content = new Dictionary<string, object>();
            content["role"] = "user";
            content["parts"] = parts.ToArray();

            Dictionary<string, object> genCfg = new Dictionary<string, object>();
            genCfg["temperature"] = 0.1;

            Dictionary<string, object> body = new Dictionary<string, object>();
            body["systemInstruction"] = sysInstruction;
            body["contents"] = new object[] { content };
            body["generationConfig"] = genCfg;

            string respJson = HttpPostJson(url, JsonHelper.Serialize(body), null);
            Dictionary<string, object> resp = JsonHelper.DeserializeDict(respJson);
            List<object> cands = JsonHelper.GetList(resp, "candidates");
            if (cands.Count == 0) throw new Exception("Gemini không trả về kết quả.");
            Dictionary<string, object> c0 = cands[0] as Dictionary<string, object>;
            Dictionary<string, object> contentObj = c0 != null && c0.ContainsKey("content") ? c0["content"] as Dictionary<string, object> : null;
            List<object> respParts = JsonHelper.GetList(contentObj, "parts");
            StringBuilder sb = new StringBuilder();
            foreach (object p in respParts)
            {
                Dictionary<string, object> pd = p as Dictionary<string, object>;
                if (pd != null && pd.ContainsKey("text")) sb.Append(Convert.ToString(pd["text"]));
            }
            return sb.ToString();
        }

        private static string CallOpenAiCompatible(AiConfig cfg, string systemPrompt, string userPrompt)
        {
            string model = string.IsNullOrWhiteSpace(cfg.model) ? "gpt-4o-mini" : cfg.model.Trim();
            string baseUrl = string.IsNullOrWhiteSpace(cfg.baseUrl) ? "https://api.openai.com/v1" : cfg.baseUrl.TrimEnd('/');
            string url = baseUrl.EndsWith("/chat/completions") ? baseUrl : (baseUrl + "/chat/completions");

            Dictionary<string, object> sysMsg = new Dictionary<string, object>();
            sysMsg["role"] = "system";
            sysMsg["content"] = systemPrompt;

            Dictionary<string, object> usrMsg = new Dictionary<string, object>();
            usrMsg["role"] = "user";
            usrMsg["content"] = userPrompt;

            Dictionary<string, object> body = new Dictionary<string, object>();
            body["model"] = model;
            body["temperature"] = 0.1;
            body["messages"] = new object[] { sysMsg, usrMsg };

            Dictionary<string, string> headers = new Dictionary<string, string>();
            headers["Authorization"] = "Bearer " + cfg.apiKey.Trim();

            string respJson = HttpPostJson(url, JsonHelper.Serialize(body), headers);
            Dictionary<string, object> resp = JsonHelper.DeserializeDict(respJson);
            List<object> choices = JsonHelper.GetList(resp, "choices");
            if (choices.Count == 0) throw new Exception("OpenAI API không trả về choices.");
            Dictionary<string, object> c0 = choices[0] as Dictionary<string, object>;
            Dictionary<string, object> msg = c0 != null && c0.ContainsKey("message") ? c0["message"] as Dictionary<string, object> : null;
            return JsonHelper.GetStr(msg, "content", "");
        }

        private static string CallAnthropic(AiConfig cfg, string systemPrompt, string userPrompt)
        {
            string model = string.IsNullOrWhiteSpace(cfg.model) ? "claude-3-5-sonnet-latest" : cfg.model.Trim();
            string baseUrl = string.IsNullOrWhiteSpace(cfg.baseUrl) ? "https://api.anthropic.com" : cfg.baseUrl.TrimEnd('/');
            string url = baseUrl + "/v1/messages";

            Dictionary<string, object> usrMsg = new Dictionary<string, object>();
            usrMsg["role"] = "user";
            usrMsg["content"] = userPrompt;

            Dictionary<string, object> body = new Dictionary<string, object>();
            body["model"] = model;
            body["max_tokens"] = 8192;
            body["temperature"] = 0.1;
            body["system"] = systemPrompt;
            body["messages"] = new object[] { usrMsg };

            Dictionary<string, string> headers = new Dictionary<string, string>();
            headers["x-api-key"] = cfg.apiKey.Trim();
            headers["anthropic-version"] = "2023-06-01";

            string respJson = HttpPostJson(url, JsonHelper.Serialize(body), headers);
            Dictionary<string, object> resp = JsonHelper.DeserializeDict(respJson);
            List<object> contentList = JsonHelper.GetList(resp, "content");
            StringBuilder sb = new StringBuilder();
            foreach (object item in contentList)
            {
                Dictionary<string, object> id = item as Dictionary<string, object>;
                if (id != null && id.ContainsKey("text")) sb.Append(Convert.ToString(id["text"]));
            }
            return sb.ToString();
        }

        private static string HttpPostJson(string url, string jsonBody, Dictionary<string, string> headers)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/json; charset=utf-8";
            req.Timeout = 180000;
            req.ReadWriteTimeout = 180000;
            if (headers != null)
            {
                foreach (KeyValuePair<string, string> kv in headers)
                {
                    req.Headers[kv.Key] = kv.Value;
                }
            }

            byte[] bytes = Encoding.UTF8.GetBytes(jsonBody);
            req.ContentLength = bytes.Length;
            using (Stream rs = req.GetRequestStream())
            {
                rs.Write(bytes, 0, bytes.Length);
            }

            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    return sr.ReadToEnd();
                }
            }
            catch (WebException wex)
            {
                string errBody = "";
                if (wex.Response != null)
                {
                    using (StreamReader er = new StreamReader(wex.Response.GetResponseStream(), Encoding.UTF8))
                    {
                        errBody = er.ReadToEnd();
                    }
                }
                throw new Exception(wex.Message + (errBody.Length > 0 ? " | " + errBody : ""));
            }
        }

        public static AiAnalysisResult ParseAiJsonResponse(string raw)
        {
            AiAnalysisResult res = new AiAnalysisResult();
            if (string.IsNullOrWhiteSpace(raw)) return res;

            string cleaned = raw.Trim();
            int firstBrace = cleaned.IndexOf('{');
            int lastBrace = cleaned.LastIndexOf('}');
            if (firstBrace >= 0 && lastBrace > firstBrace)
            {
                cleaned = cleaned.Substring(firstBrace, lastBrace - firstBrace + 1);
            }

            Dictionary<string, object> root = JsonHelper.DeserializeDict(cleaned);
            res.subject = JsonHelper.GetStr(root, "subject", "");
            res.grade = JsonHelper.GetStr(root, "grade", "");
            res.title = JsonHelper.GetStr(root, "title", "");
            res.topics = JsonHelper.GetStrList(root, "topics");

            List<object> qArr = JsonHelper.GetList(root, "questions");
            foreach (object qo in qArr)
            {
                Dictionary<string, object> qd = qo as Dictionary<string, object>;
                if (qd == null) continue;

                QuestionItem q = new QuestionItem();
                q.id = Storage.NewId("q");
                q.code = JsonHelper.GetStr(qd, "code", "");
                q.topic = JsonHelper.GetStr(qd, "topic", "Chung");
                q.type = NormalizeQuestionType(JsonHelper.GetStr(qd, "type", "mcq_single"));
                q.rawTypeLabel = JsonHelper.GetStr(qd, "rawTypeLabel", "");
                q.sharedContext = JsonHelper.GetStr(qd, "sharedContext", "");
                q.prompt = JsonHelper.GetStr(qd, "prompt", "");
                q.aiDetected = true;
                q.aiConfidence = JsonHelper.GetDouble(qd, "aiConfidence", 0.9);
                q.aiNote = JsonHelper.GetStr(qd, "aiNote", "");

                // Extract [[IMAGE:url|name]] markers embedded in prompt/sharedContext into media list
                ExtractImageMarkers(q);

                foreach (object oo in JsonHelper.GetList(qd, "options"))
                {
                    Dictionary<string, object> od = oo as Dictionary<string, object>;
                    if (od == null) continue;
                    OptionItem opt = new OptionItem();
                    opt.key = JsonHelper.GetStr(od, "key", "").Trim();
                    opt.text = JsonHelper.GetStr(od, "text", "").Trim();
                    if (opt.key.Length > 0 || opt.text.Length > 0) q.options.Add(opt);
                }

                int subIdx = 1;
                foreach (object so in JsonHelper.GetList(qd, "subItems"))
                {
                    Dictionary<string, object> sd = so as Dictionary<string, object>;
                    if (sd == null) continue;
                    SubItem sub = new SubItem();
                    sub.key = JsonHelper.GetStr(sd, "key", subIdx.ToString());
                    sub.text = JsonHelper.GetStr(sd, "text", "");
                    sub.rightText = JsonHelper.GetStr(sd, "rightText", "");
                    sub.orderIndex = JsonHelper.GetInt(sd, "orderIndex", subIdx);
                    q.subItems.Add(sub);
                    subIdx++;
                }

                // Never allow AI to fabricate an answer
                q.correctAnswer = "";
                q.matchStatus = "missing_answer";
                res.questions.Add(q);
            }
            return res;
        }

        private static string NormalizeQuestionType(string t)
        {
            string s = (t ?? "").Trim().ToLowerInvariant();
            if (s == "mcq_single" || s == "mcq_multi" || s == "true_false" || s == "short_answer" ||
                s == "fill_blank" || s == "matching" || s == "ordering" || s == "essay" || s == "special")
                return s;
            if (s.Contains("multi")) return "mcq_multi";
            if (s.Contains("mcq") || s.Contains("trắc nghiệm")) return "mcq_single";
            if (s.Contains("true") || s.Contains("đúng")) return "true_false";
            if (s.Contains("short") || s.Contains("ngắn")) return "short_answer";
            if (s.Contains("fill") || s.Contains("điền")) return "fill_blank";
            if (s.Contains("match") || s.Contains("ghép")) return "matching";
            if (s.Contains("order") || s.Contains("sắp xếp")) return "ordering";
            if (s.Contains("essay") || s.Contains("tự luận")) return "essay";
            return "special";
        }

        public static void ExtractImageMarkers(QuestionItem q)
        {
            string combined = (q.sharedContext ?? "") + "\n" + (q.prompt ?? "");
            MatchCollection matches = Regex.Matches(combined, @"\[\[IMAGE:([^|\]]+)(?:\|([^\]]*))?\]\]");
            foreach (Match m in matches)
            {
                string url = m.Groups[1].Value.Trim();
                string name = m.Groups[2].Success ? m.Groups[2].Value.Trim() : "Hình minh họa";
                bool exists = false;
                foreach (MediaItem existing in q.media)
                {
                    if (existing.url == url) { exists = true; break; }
                }
                if (!exists)
                {
                    MediaItem mi = new MediaItem();
                    mi.id = Storage.NewId("img");
                    mi.url = url;
                    mi.originalName = name;
                    mi.caption = name;
                    q.media.Add(mi);
                }
            }
            if (!string.IsNullOrEmpty(q.prompt))
                q.prompt = Regex.Replace(q.prompt, @"\[\[IMAGE:[^\]]+\]\]", "").Trim();
            if (!string.IsNullOrEmpty(q.sharedContext))
                q.sharedContext = Regex.Replace(q.sharedContext, @"\[\[IMAGE:[^\]]+\]\]", "").Trim();
        }

        // --- STRUCTURAL FALLBACK PARSER (used when AI API key is not configured) ---
        public static AiAnalysisResult ParseStructurally(ParsedOutlineDocument doc)
        {
            AiAnalysisResult res = new AiAnalysisResult();
            res.subject = doc.detectedSubject ?? "";
            res.grade = doc.detectedGrade ?? "";
            res.title = doc.detectedTitle ?? Path.GetFileNameWithoutExtension(doc.fileName);

            string text = doc.rawText ?? "";
            string[] lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);

            string currentTopic = "Nội dung chung";
            string currentSectionHint = "";
            string pendingSharedContext = "";
            QuestionItem currentQ = null;
            bool inTable = false;
            StringBuilder tableBuf = new StringBuilder();

            Action finalizeCurrent = delegate()
            {
                if (currentQ == null) return;
                FinalizeStructuralQuestion(currentQ, currentSectionHint);
                ExtractImageMarkers(currentQ);
                if (!string.IsNullOrWhiteSpace(currentQ.prompt) || currentQ.subItems.Count > 0 || currentQ.options.Count > 0)
                {
                    res.questions.Add(currentQ);
                }
                currentQ = null;
            };

            for (int i = 0; i < lines.Length; i++)
            {
                string rawLine = lines[i];
                string line = rawLine.Trim();
                if (line.Length == 0) continue;

                if (line == "[BẢNG]")
                {
                    inTable = true;
                    tableBuf.Clear();
                    tableBuf.AppendLine("[BẢNG]");
                    continue;
                }
                if (line == "[/BẢNG]")
                {
                    inTable = false;
                    tableBuf.AppendLine("[/BẢNG]");
                    if (currentQ != null) currentQ.prompt = (currentQ.prompt + "\n" + tableBuf.ToString()).Trim();
                    else pendingSharedContext = (pendingSharedContext + "\n" + tableBuf.ToString()).Trim();
                    continue;
                }
                if (inTable)
                {
                    tableBuf.AppendLine(line);
                    continue;
                }

                // Topic / Section detection
                if (Regex.IsMatch(line, @"^(PHẦN|Phần|CHỦ ĐỀ|Chủ đề|CHƯƠNG|Chương)\s+", RegexOptions.None) ||
                    Regex.IsMatch(line, @"^[IVX]+\.\s+.+"))
                {
                    finalizeCurrent();
                    currentTopic = line;
                    string lower = line.ToLowerInvariant();
                    if (lower.Contains("trắc nghiệm")) currentSectionHint = "mcq";
                    else if (lower.Contains("đúng") && lower.Contains("sai")) currentSectionHint = "true_false";
                    else if (lower.Contains("trả lời ngắn")) currentSectionHint = "short_answer";
                    else if (lower.Contains("điền khuyết") || lower.Contains("điền từ")) currentSectionHint = "fill_blank";
                    else if (lower.Contains("ghép nối") || lower.Contains("nối")) currentSectionHint = "matching";
                    else if (lower.Contains("sắp xếp")) currentSectionHint = "ordering";
                    else if (lower.Contains("tự luận")) currentSectionHint = "essay";
                    else currentSectionHint = "";

                    if (!res.topics.Contains(currentTopic)) res.topics.Add(currentTopic);
                    pendingSharedContext = "";
                    continue;
                }

                // Shared context cue
                if (Regex.IsMatch(line, @"^(Dữ kiện chung|Đoạn văn|Đọc đoạn|Văn bản|Bài tập chung)\b", RegexOptions.IgnoreCase))
                {
                    finalizeCurrent();
                    pendingSharedContext = line;
                    continue;
                }

                // New question header: "Câu 1:", "Câu 1.", "Q001:", "Q001.", "Bài 1:"
                Match qMatch = Regex.Match(line, @"^(?:(Q\d+)|(?:Câu|Bài)\s*(\d+[a-z]?))\s*[:.\-–]?\s*(.*)$", RegexOptions.IgnoreCase);
                if (qMatch.Success)
                {
                    finalizeCurrent();
                    currentQ = new QuestionItem();
                    currentQ.id = Storage.NewId("q");
                    currentQ.order = res.questions.Count + 1;
                    if (qMatch.Groups[1].Success && !string.IsNullOrEmpty(qMatch.Groups[1].Value))
                    {
                        currentQ.code = qMatch.Groups[1].Value.ToUpperInvariant();
                    }
                    else
                    {
                        int qNum;
                        string rawNum = qMatch.Groups[2].Value;
                        if (int.TryParse(rawNum, out qNum))
                            currentQ.code = "Q" + qNum.ToString("000");
                        else
                            currentQ.code = "Q" + rawNum.ToUpperInvariant();
                    }
                    currentQ.topic = currentTopic;
                    currentQ.sharedContext = pendingSharedContext;
                    currentQ.prompt = qMatch.Groups[3].Value.Trim();
                    currentQ.aiDetected = false;
                    currentQ.aiConfidence = 0.78;
                    currentQ.aiNote = "Nhận diện bằng bộ phân tích cấu trúc cơ bản (chưa dùng AI).";
                    continue;
                }

                if (currentQ != null)
                {
                    // Check MCQ options A., B., C., D. (including multiple on one line!)
                    if (Regex.IsMatch(line, @"^[A-H][\.\)]\s+"))
                    {
                        MatchCollection inlineOpts = Regex.Matches(line, @"(?:^|\s+)([A-H])[\.\)]\s+(.+?)(?=(?:\s+[A-H][\.\)]\s+)|$)");
                        if (inlineOpts.Count > 0)
                        {
                            foreach (Match om in inlineOpts)
                            {
                                currentQ.options.Add(new OptionItem
                                {
                                    key = om.Groups[1].Value.Trim().ToUpperInvariant(),
                                    text = om.Groups[2].Value.Trim()
                                });
                            }
                            continue;
                        }
                    }

                    // Check sub-statements a), b), c), d)
                    Match subMatch = Regex.Match(line, @"^([a-d])\)\s*(.+)$");
                    if (subMatch.Success)
                    {
                        currentQ.subItems.Add(new SubItem
                        {
                            key = subMatch.Groups[1].Value.ToLowerInvariant(),
                            text = subMatch.Groups[2].Value.Trim()
                        });
                        continue;
                    }

                    // Append continuation to prompt
                    currentQ.prompt = string.IsNullOrEmpty(currentQ.prompt) ? line : (currentQ.prompt + "\n" + line);
                }
                else
                {
                    // Context before any question (could be shared passage)
                    if (line.Length > 40)
                    {
                        pendingSharedContext = string.IsNullOrEmpty(pendingSharedContext) ? line : (pendingSharedContext + "\n" + line);
                    }
                }
            }

            finalizeCurrent();
            if (res.topics.Count == 0) res.topics.Add("Nội dung chung");
            return res;
        }

        private static void FinalizeStructuralQuestion(QuestionItem q, string sectionHint)
        {
            string p = q.prompt ?? "";
            string lower = p.ToLowerInvariant();

            if (q.options.Count >= 2)
            {
                q.type = (lower.Contains("chọn nhiều") || lower.Contains("các đáp án đúng")) ? "mcq_multi" : "mcq_single";
                q.rawTypeLabel = q.type == "mcq_multi" ? "Trắc nghiệm nhiều đáp án" : "Trắc nghiệm";
                return;
            }

            if (sectionHint == "true_false" || q.subItems.Count >= 2 || lower.Contains("đúng hay sai") || lower.Contains("đúng/sai"))
            {
                q.type = "true_false";
                q.rawTypeLabel = "Đúng / Sai";
                if (q.subItems.Count == 0)
                {
                    q.subItems.Add(new SubItem { key = "a", text = p });
                }
                return;
            }

            if (sectionHint == "fill_blank" || Regex.IsMatch(p, @"_{3,}|\.\.\.\.|\[ ?\d+ ?\]|\{\{\d+\}\}"))
            {
                q.type = "fill_blank";
                q.rawTypeLabel = "Điền khuyết";
                // Count blanks
                MatchCollection blanks = Regex.Matches(p, @"_{3,}|\{\{\d+\}\}|\[ ?\d+ ?\]");
                int count = Math.Max(1, blanks.Count);
                for (int b = 1; b <= count; b++)
                {
                    q.subItems.Add(new SubItem { key = b.ToString(), text = "Vị trí trống " + b });
                }
                return;
            }

            if (sectionHint == "ordering" || lower.Contains("sắp xếp"))
            {
                q.type = "ordering";
                q.rawTypeLabel = "Sắp xếp";
                return;
            }

            if (sectionHint == "matching" || lower.Contains("ghép nối") || lower.Contains("nối cột"))
            {
                q.type = "matching";
                q.rawTypeLabel = "Ghép nối";
                return;
            }

            if (sectionHint == "short_answer" || lower.Contains("trả lời ngắn") || lower.Contains("tính giá trị"))
            {
                q.type = "short_answer";
                q.rawTypeLabel = "Trả lời ngắn";
                return;
            }

            if (sectionHint == "essay" || lower.Contains("trình bày") || lower.Contains("phân tích") || lower.Contains("giải thích") || lower.Contains("chứng minh"))
            {
                q.type = "essay";
                q.rawTypeLabel = "Tự luận";
                return;
            }

            q.type = "short_answer";
            q.rawTypeLabel = "Cần kiểm tra dạng câu hỏi";
            q.aiConfidence = 0.6;
        }
    }
}
