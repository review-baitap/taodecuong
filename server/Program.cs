using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace ExamPlatform
{
    public class MultipartPart
    {
        public string Name;
        public string FileName;
        public string ContentType;
        public byte[] Data;
    }

    public static class Program
    {
        private static readonly Dictionary<string, AnalysisJob> _jobs = new Dictionary<string, AnalysisJob>();
        private static readonly object _jobLock = new object();

        public static void Main(string[] args)
        {
            int port = 8080;
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (File.Exists(Path.Combine(baseDir, "server.exe")) && Directory.Exists(Path.Combine(baseDir, "..", "public")))
            {
                baseDir = Path.GetFullPath(Path.Combine(baseDir, ".."));
            }

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--port" && i + 1 < args.Length)
                {
                    int.TryParse(args[i + 1], out port);
                }
                else if (args[i] == "--root" && i + 1 < args.Length)
                {
                    baseDir = Path.GetFullPath(args[i + 1]);
                }
            }

            Storage.Init(baseDir);

            TcpListener listener = new TcpListener(IPAddress.Loopback, port);
            try
            {
                listener.Start();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Cannot bind port " + port + ": " + ex.Message);
                Environment.Exit(1);
                return;
            }

            Console.WriteLine("ExamPlatform Server running at http://localhost:" + port + "/");
            Console.WriteLine("Project root: " + baseDir);

            while (true)
            {
                try
                {
                    TcpClient client = listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(delegate(object state)
                    {
                        HandleClient((TcpClient)state);
                    }, client);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("Listener error: " + ex.Message);
                }
            }
        }

        private static void HandleClient(TcpClient client)
        {
            using (client)
            {
                client.ReceiveTimeout = 60000;
                client.SendTimeout = 60000;
                using (NetworkStream ns = client.GetStream())
                {
                    MiniHttpResponse resp = new MiniHttpResponse(ns);
                    try
                    {
                        MiniHttpRequest req = MiniHttpParser.ReadRequest(ns);
                        if (req == null) return;

                        string path = req.AbsolutePath ?? "/";
                        string method = req.HttpMethod;

                        resp.AddHeader("Cache-Control", "no-store");

                        if (method == "OPTIONS")
                        {
                            resp.StatusCode = 204;
                            resp.CloseEmpty();
                            return;
                        }

                        if (path.StartsWith("/api/"))
                        {
                            HandleApi(req, resp, path, method);
                        }
                        else
                        {
                            ServeStatic(resp, path);
                        }
                    }
                    catch (Exception ex)
                    {
                        try
                        {
                            SendJson(resp, 500, new Dictionary<string, object> { { "error", ex.Message } });
                        }
                        catch { }
                    }
                }
            }
        }

        private static void HandleApi(MiniHttpRequest req, MiniHttpResponse resp, string path, string method)
        {
            if (path == "/api/health" && method == "GET")
            {
                SendJson(resp, 200, new Dictionary<string, object> { { "ok", true }, { "time", DateTime.UtcNow.ToString("o") } });
                return;
            }

            if (path.StartsWith("/api/media/") && method == "GET")
            {
                string rel = path.Substring("/api/media/".Length);
                string[] segs = rel.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                if (segs.Length == 2)
                {
                    string filePath = Path.Combine(Storage.MediaDir, Storage.SafeFileName(segs[0]), Storage.SafeFileName(Uri.UnescapeDataString(segs[1])));
                    if (File.Exists(filePath))
                    {
                        byte[] bytes = File.ReadAllBytes(filePath);
                        resp.StatusCode = 200;
                        resp.ContentType = GetMimeType(filePath);
                        resp.SendBytes(bytes);
                        return;
                    }
                }
                SendJson(resp, 404, new Dictionary<string, object> { { "error", "Không tìm thấy tệp hình ảnh." } });
                return;
            }

            // --- STUDENT ENDPOINTS ---
            if (path == "/api/student/sets" && method == "GET")
            {
                List<ExamSet> sets = Storage.ListExamSets(true);
                List<Dictionary<string, object>> summaries = new List<Dictionary<string, object>>();
                foreach (ExamSet s in sets) summaries.Add(Storage.BuildStudentSetSummary(s));
                SendJson(resp, 200, new Dictionary<string, object> { { "sets", summaries } });
                return;
            }

            if (path.StartsWith("/api/student/sets/"))
            {
                string rest = path.Substring("/api/student/sets/".Length);
                string[] parts = rest.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 1)
                {
                    string setId = parts[0];
                    ExamSet set = Storage.LoadExamSet(setId);
                    if (set == null || set.status != "published")
                    {
                        SendJson(resp, 404, new Dictionary<string, object> { { "error", "Bộ đề ôn tập chưa được xuất bản hoặc không tồn tại." } });
                        return;
                    }

                    if (parts.Length == 1 && method == "GET")
                    {
                        string mode = req.QueryString["mode"] ?? "practice";
                        if (mode == "exam" && set.settings != null && !set.settings.allowExam) mode = "practice";
                        if (mode == "practice" && set.settings != null && !set.settings.allowPractice) mode = "exam";
                        SendJson(resp, 200, Storage.BuildStudentExamPayload(set, mode));
                        return;
                    }

                    if (parts.Length == 2 && parts[1] == "check-one" && method == "POST")
                    {
                        if (set.settings != null && !set.settings.allowPractice)
                        {
                            SendJson(resp, 403, new Dictionary<string, object> { { "error", "Bộ đề này không bật chế độ luyện tập tức thì." } });
                            return;
                        }
                        Dictionary<string, object> body = ReadJsonBody(req);
                        string qid = JsonHelper.GetStr(body, "questionId", "");
                        QuestionItem target = FindQuestion(set, qid);
                        if (target == null)
                        {
                            SendJson(resp, 404, new Dictionary<string, object> { { "error", "Không tìm thấy câu hỏi." } });
                            return;
                        }
                        StudentAnswerInput inp = ParseStudentInput(body);
                        GradedQuestionResult result = Grader.GradeSingle(target, inp);
                        if (set.settings != null && !set.settings.showExplanationInPractice) result.explanation = "";
                        SendJson(resp, 200, result);
                        return;
                    }

                    if (parts.Length == 2 && parts[1] == "submit" && method == "POST")
                    {
                        Dictionary<string, object> body = ReadJsonBody(req);
                        string studentName = JsonHelper.GetStr(body, "studentName", "Học sinh");
                        string studentClass = JsonHelper.GetStr(body, "studentClass", "");
                        string mode = JsonHelper.GetStr(body, "mode", "practice");
                        int duration = JsonHelper.GetInt(body, "durationSeconds", 0);

                        Dictionary<string, StudentAnswerInput> map = new Dictionary<string, StudentAnswerInput>();
                        Dictionary<string, object> rawAnswers = body.ContainsKey("answers") ? body["answers"] as Dictionary<string, object> : null;
                        if (rawAnswers != null)
                        {
                            foreach (KeyValuePair<string, object> kv in rawAnswers)
                            {
                                Dictionary<string, object> ad = kv.Value as Dictionary<string, object>;
                                map[kv.Key] = ParseStudentInput(ad);
                            }
                        }

                        StudentAttempt att = Grader.GradeFullAttempt(set, studentName, studentClass, mode, duration, map);
                        Storage.SaveAttempt(att);

                        if (mode == "exam" && set.settings != null && !set.settings.showAnswerAfterSubmitInExam)
                        {
                            foreach (GradedQuestionResult r in att.results)
                            {
                                r.correctAnswerSummary = "(Giáo viên ẩn đáp án sau khi nộp bài)";
                                r.explanation = "";
                            }
                        }
                        SendJson(resp, 200, att);
                        return;
                    }

                    if (parts.Length == 2 && parts[1] == "stats" && method == "GET")
                    {
                        List<StudentAttempt> attempts = Storage.LoadAttempts(set.id);
                        SendJson(resp, 200, Grader.BuildSetStats(set, attempts));
                        return;
                    }
                }
            }

            // --- TEACHER AUTH ---
            if (path == "/api/teacher/login" && method == "POST")
            {
                Dictionary<string, object> body = ReadJsonBody(req);
                string pin = JsonHelper.GetStr(body, "pin", "");
                AiConfig cfg = Storage.LoadAiConfig();
                if (string.Equals(pin.Trim(), cfg.teacherPin, StringComparison.Ordinal))
                {
                    string token = Storage.CreateTeacherSession();
                    SendJson(resp, 200, new Dictionary<string, object> { { "ok", true }, { "token", token } });
                }
                else
                {
                    SendJson(resp, 401, new Dictionary<string, object> { { "ok", false }, { "error", "Mã truy cập giáo viên không chính xác." } });
                }
                return;
            }

            if (path.StartsWith("/api/teacher/"))
            {
                string token = req.Headers["X-Teacher-Token"];
                if (string.IsNullOrEmpty(token)) token = req.QueryString["token"];
                if (!Storage.ValidateTeacherSession(token))
                {
                    SendJson(resp, 401, new Dictionary<string, object> { { "error", "Phiên làm việc giáo viên đã hết hạn hoặc chưa đăng nhập." } });
                    return;
                }

                if (path == "/api/teacher/verify" && method == "GET")
                {
                    SendJson(resp, 200, new Dictionary<string, object> { { "ok", true } });
                    return;
                }

                if (path == "/api/teacher/ai-config" && method == "GET")
                {
                    AiConfig cfg = Storage.LoadAiConfig();
                    SendJson(resp, 200, new Dictionary<string, object>
                    {
                        { "provider", cfg.provider },
                        { "model", cfg.model },
                        { "baseUrl", cfg.baseUrl },
                        { "chunkSize", cfg.chunkSize },
                        { "hasApiKey", !string.IsNullOrEmpty(cfg.apiKey) },
                        { "maskedApiKey", Storage.MaskKey(cfg.apiKey) }
                    });
                    return;
                }

                if (path == "/api/teacher/ai-config" && method == "POST")
                {
                    Dictionary<string, object> body = ReadJsonBody(req);
                    AiConfig cfg = Storage.LoadAiConfig();
                    cfg.provider = JsonHelper.GetStr(body, "provider", cfg.provider);
                    cfg.model = JsonHelper.GetStr(body, "model", cfg.model);
                    cfg.baseUrl = JsonHelper.GetStr(body, "baseUrl", cfg.baseUrl);
                    int cs = JsonHelper.GetInt(body, "chunkSize", cfg.chunkSize);
                    if (cs >= 3000) cfg.chunkSize = cs;
                    string newKey = JsonHelper.GetStr(body, "apiKey", "");
                    if (!string.IsNullOrWhiteSpace(newKey)) cfg.apiKey = newKey.Trim();
                    if (JsonHelper.GetBool(body, "clearApiKey", false)) cfg.apiKey = "";
                    string newPin = JsonHelper.GetStr(body, "newTeacherPin", "");
                    if (!string.IsNullOrWhiteSpace(newPin) && newPin.Trim().Length >= 4) cfg.teacherPin = newPin.Trim();
                    Storage.SaveAiConfig(cfg);
                    SendJson(resp, 200, new Dictionary<string, object>
                    {
                        { "ok", true },
                        { "hasApiKey", !string.IsNullOrEmpty(cfg.apiKey) },
                        { "maskedApiKey", Storage.MaskKey(cfg.apiKey) }
                    });
                    return;
                }

                if (path == "/api/teacher/ai-test" && method == "POST")
                {
                    Dictionary<string, object> body = ReadJsonBody(req);
                    AiConfig cfg = Storage.LoadAiConfig();
                    AiConfig testCfg = new AiConfig
                    {
                        provider = JsonHelper.GetStr(body, "provider", cfg.provider),
                        model = JsonHelper.GetStr(body, "model", cfg.model),
                        baseUrl = JsonHelper.GetStr(body, "baseUrl", cfg.baseUrl),
                        apiKey = string.IsNullOrWhiteSpace(JsonHelper.GetStr(body, "apiKey", "")) ? cfg.apiKey : JsonHelper.GetStr(body, "apiKey", "").Trim()
                    };
                    SendJson(resp, 200, AiAnalyzer.TestConnection(testCfg));
                    return;
                }

                if (path == "/api/teacher/excel-template" && method == "GET")
                {
                    byte[] bytes = XlsxEngine.GenerateTemplateXlsx();
                    resp.StatusCode = 200;
                    resp.ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
                    resp.AddHeader("Content-Disposition", "attachment; filename=\"Mau_Dap_An_Chinh_Thuc.xlsx\"");
                    resp.SendBytes(bytes);
                    return;
                }

                if (path == "/api/teacher/upload-outline" && method == "POST")
                {
                    HandleUploadOutline(req, resp);
                    return;
                }

                if (path == "/api/teacher/upload-excel" && method == "POST")
                {
                    HandleUploadExcel(req, resp);
                    return;
                }

                if (path.StartsWith("/api/teacher/jobs/"))
                {
                    string rest = path.Substring("/api/teacher/jobs/".Length);
                    string[] parts = rest.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 1)
                    {
                        string jobId = parts[0];
                        AnalysisJob job;
                        lock (_jobLock) { _jobs.TryGetValue(jobId, out job); }
                        if (job == null)
                        {
                            SendJson(resp, 404, new Dictionary<string, object> { { "error", "Không tìm thấy tiến trình phân tích." } });
                            return;
                        }
                        if (parts.Length == 1 && method == "GET")
                        {
                            SendJson(resp, 200, new Dictionary<string, object>
                            {
                                { "jobId", job.jobId },
                                { "setId", job.setId },
                                { "status", job.status },
                                { "message", job.message },
                                { "totalChunks", job.totalChunks },
                                { "completedChunks", job.completedChunks },
                                { "questionsFound", job.questionsFound },
                                { "method", job.method },
                                { "modelUsed", job.modelUsed },
                                { "errors", job.errors }
                            });
                            return;
                        }
                        if (parts.Length == 2 && parts[1] == "resume" && method == "POST")
                        {
                            ResumeAnalysisJob(job);
                            SendJson(resp, 200, new Dictionary<string, object> { { "ok", true }, { "jobId", job.jobId } });
                            return;
                        }
                    }
                }

                if (path == "/api/teacher/sets" && method == "GET")
                {
                    List<ExamSet> sets = Storage.ListExamSets(false);
                    List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
                    foreach (ExamSet s in sets)
                    {
                        List<StudentAttempt> atts = Storage.LoadAttempts(s.id);
                        list.Add(new Dictionary<string, object>
                        {
                            { "id", s.id },
                            { "title", s.title },
                            { "subject", s.subject },
                            { "grade", s.grade },
                            { "status", s.status },
                            { "questionCount", s.questions != null ? s.questions.Count : 0 },
                            { "qualitySummary", s.qualitySummary },
                            { "analysisMethod", s.analysisMethod },
                            { "analysisModel", s.analysisModel },
                            { "attemptCount", atts.Count },
                            { "updatedAt", s.updatedAt },
                            { "publishedAt", s.publishedAt }
                        });
                    }
                    SendJson(resp, 200, new Dictionary<string, object> { { "sets", list } });
                    return;
                }

                if (path == "/api/teacher/sets" && method == "POST")
                {
                    Dictionary<string, object> body = ReadJsonBody(req);
                    string outlineUploadId = JsonHelper.GetStr(body, "outlineUploadId", "");
                    string excelUploadId = JsonHelper.GetStr(body, "excelUploadId", "");

                    ParsedOutlineDocument outline = Storage.LoadParsedOutline(outlineUploadId);
                    ExcelWorkbookData excel = Storage.LoadParsedExcel(excelUploadId);
                    if (outline == null)
                    {
                        SendJson(resp, 400, new Dictionary<string, object> { { "error", "Vui lòng tải lên tệp đề cương hợp lệ trước." } });
                        return;
                    }
                    if (excel == null)
                    {
                        SendJson(resp, 400, new Dictionary<string, object> { { "error", "Vui lòng tải lên tệp Excel đáp án hợp lệ trước." } });
                        return;
                    }

                    ExamSet set = new ExamSet();
                    set.id = Storage.NewId("set");
                    set.title = JsonHelper.GetStr(body, "title", outline.detectedTitle ?? "Đề cương ôn tập");
                    set.subject = JsonHelper.GetStr(body, "subject", outline.detectedSubject ?? "Chưa phân loại");
                    set.grade = JsonHelper.GetStr(body, "grade", outline.detectedGrade ?? "");
                    set.description = JsonHelper.GetStr(body, "description", "");
                    set.sourceOutlineName = outline.fileName;
                    set.sourceExcelName = excel.fileName;
                    set.outlineUploadId = outlineUploadId;
                    set.excelUploadId = excelUploadId;
                    set.excelData = excel;
                    Storage.SaveExamSet(set);
                    SendJson(resp, 200, set);
                    return;
                }

                if (path.StartsWith("/api/teacher/sets/"))
                {
                    string rest = path.Substring("/api/teacher/sets/".Length);
                    string[] parts = rest.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 1)
                    {
                        string setId = parts[0];
                        ExamSet set = Storage.LoadExamSet(setId);
                        if (set == null)
                        {
                            SendJson(resp, 404, new Dictionary<string, object> { { "error", "Không tìm thấy bộ đề." } });
                            return;
                        }

                        if (parts.Length == 1 && method == "GET")
                        {
                            SendJson(resp, 200, set);
                            return;
                        }

                        if (parts.Length == 1 && method == "PUT")
                        {
                            Dictionary<string, object> body = ReadJsonBody(req);
                            UpdateExamSetFromBody(set, body);
                            Reconciler.ComputeQualitySummary(set);
                            Storage.SaveExamSet(set);
                            SendJson(resp, 200, set);
                            return;
                        }

                        if (parts.Length == 1 && method == "DELETE")
                        {
                            Storage.DeleteExamSet(setId);
                            SendJson(resp, 200, new Dictionary<string, object> { { "ok", true } });
                            return;
                        }

                        if (parts.Length == 2 && parts[1] == "remap-excel" && method == "POST")
                        {
                            Dictionary<string, object> body = ReadJsonBody(req);
                            ApplyManualExcelMapping(set, body);
                            Reconciler.Reconcile(set, set.excelData);
                            Storage.SaveExamSet(set);
                            SendJson(resp, 200, set);
                            return;
                        }

                        if (parts.Length == 2 && parts[1] == "analyze" && method == "POST")
                        {
                            Dictionary<string, object> body = ReadJsonBody(req);
                            string mode = JsonHelper.GetStr(body, "mode", "auto");
                            AnalysisJob job = StartAnalysisJob(set, mode);
                            SendJson(resp, 200, new Dictionary<string, object> { { "jobId", job.jobId }, { "status", job.status } });
                            return;
                        }

                        if (parts.Length == 2 && parts[1] == "reconcile" && method == "POST")
                        {
                            Reconciler.Reconcile(set, set.excelData);
                            Storage.SaveExamSet(set);
                            SendJson(resp, 200, set);
                            return;
                        }

                        if (parts.Length == 2 && parts[1] == "publish" && method == "POST")
                        {
                            Reconciler.ComputeQualitySummary(set);
                            if (set.questions == null || set.questions.Count == 0)
                            {
                                SendJson(resp, 400, new Dictionary<string, object> { { "error", "Bộ đề chưa có câu hỏi nào để xuất bản." } });
                                return;
                            }
                            if (!set.qualitySummary.readyToPublish)
                            {
                                SendJson(resp, 400, new Dictionary<string, object>
                                {
                                    { "error", "Vẫn còn câu hỏi chưa khớp đáp án hoặc chưa được giáo viên kiểm tra xác nhận. Vui lòng xử lý hoặc xác nhận trước khi xuất bản." }
                                });
                                return;
                            }
                            set.status = "published";
                            set.publishedAt = DateTime.UtcNow.ToString("o");
                            Storage.SaveExamSet(set);
                            SendJson(resp, 200, set);
                            return;
                        }

                        if (parts.Length == 2 && parts[1] == "unpublish" && method == "POST")
                        {
                            set.status = "draft";
                            Storage.SaveExamSet(set);
                            SendJson(resp, 200, set);
                            return;
                        }

                        if (parts.Length == 2 && parts[1] == "attempts" && method == "GET")
                        {
                            List<StudentAttempt> attempts = Storage.LoadAttempts(set.id);
                            SendJson(resp, 200, new Dictionary<string, object>
                            {
                                { "attempts", attempts },
                                { "stats", Grader.BuildSetStats(set, attempts) }
                            });
                            return;
                        }

                        if (parts.Length == 2 && parts[1] == "export-questions" && method == "GET")
                        {
                            byte[] bytes = XlsxEngine.ExportExamSetXlsx(set);
                            resp.StatusCode = 200;
                            resp.ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
                            resp.AddHeader("Content-Disposition", "attachment; filename=\"Cau_Hoi_" + Storage.SafeFileName(set.id) + ".xlsx\"");
                            resp.SendBytes(bytes);
                            return;
                        }

                        if (parts.Length == 2 && parts[1] == "export-results" && method == "GET")
                        {
                            List<StudentAttempt> attempts = Storage.LoadAttempts(set.id);
                            byte[] bytes = XlsxEngine.ExportAttemptsXlsx(set, attempts);
                            resp.StatusCode = 200;
                            resp.ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
                            resp.AddHeader("Content-Disposition", "attachment; filename=\"Ket_Qua_" + Storage.SafeFileName(set.id) + ".xlsx\"");
                            resp.SendBytes(bytes);
                            return;
                        }
                    }
                }
            }

            SendJson(resp, 404, new Dictionary<string, object> { { "error", "API endpoint không tồn tại." } });
        }

        private static void HandleUploadOutline(MiniHttpRequest req, MiniHttpResponse resp)
        {
            if (req.ContentLength64 > 35 * 1024 * 1024)
            {
                SendJson(resp, 400, new Dictionary<string, object> { { "error", "Kích thước tệp đề cương vượt quá giới hạn 35MB." } });
                return;
            }
            List<MultipartPart> parts = ParseMultipart(req);
            MultipartPart filePart = FindPart(parts, "file");
            MultipartPart clientTextPart = FindPart(parts, "clientExtractedText");
            string clientText = clientTextPart != null ? Encoding.UTF8.GetString(clientTextPart.Data) : "";

            if (filePart == null || filePart.Data == null || filePart.Data.Length == 0)
            {
                SendJson(resp, 400, new Dictionary<string, object> { { "error", "Không nhận được tệp đề cương." } });
                return;
            }

            string ext = Path.GetExtension(filePart.FileName ?? "").ToLowerInvariant();
            if (ext != ".docx" && ext != ".pdf" && ext != ".xlsx" && ext != ".txt" && ext != ".md" && ext != ".csv")
            {
                SendJson(resp, 400, new Dictionary<string, object> { { "error", "Định dạng đề cương không được hỗ trợ (" + ext + "). Vui lòng tải lên .docx, .pdf, .xlsx hoặc .txt." } });
                return;
            }

            string uploadId = Storage.NewId("out");
            string savedPath = Path.Combine(Storage.UploadsDir, uploadId + ext);
            File.WriteAllBytes(savedPath, filePart.Data);

            ParsedOutlineDocument doc = null;
            if (ext == ".docx")
            {
                doc = DocxParser.Parse(savedPath, uploadId, filePart.FileName);
            }
            else if (ext == ".pdf")
            {
                doc = PdfTextExtractor.Parse(savedPath, uploadId, filePart.FileName, clientText);
            }
            else if (ext == ".xlsx" || ext == ".csv")
            {
                ExcelWorkbookData wb = XlsxEngine.ReadExcel(savedPath, filePart.FileName);
                StringBuilder sb = new StringBuilder();
                foreach (ExcelSheetData sh in wb.sheets)
                {
                    sb.AppendLine("=== " + sh.name + " ===");
                    foreach (List<string> row in sh.rows)
                    {
                        sb.AppendLine(string.Join(" | ", row.ToArray()));
                    }
                }
                doc = new ParsedOutlineDocument
                {
                    uploadId = uploadId,
                    fileName = filePart.FileName,
                    fileType = ext.TrimStart('.'),
                    rawText = sb.ToString()
                };
                doc.charCount = doc.rawText.Length;
                DocxParser.DetectOutlineHeaderMetadata(doc);
            }
            else
            {
                doc = new ParsedOutlineDocument
                {
                    uploadId = uploadId,
                    fileName = filePart.FileName,
                    fileType = ext.TrimStart('.'),
                    rawText = Encoding.UTF8.GetString(filePart.Data)
                };
                doc.charCount = doc.rawText.Length;
                DocxParser.DetectOutlineHeaderMetadata(doc);
            }

            Storage.SaveParsedOutline(doc);
            string preview = doc.rawText ?? "";
            if (preview.Length > 4000) preview = preview.Substring(0, 4000) + "\n... (còn nữa)";

            SendJson(resp, 200, new Dictionary<string, object>
            {
                { "uploadId", doc.uploadId },
                { "fileName", doc.fileName },
                { "fileType", doc.fileType },
                { "charCount", doc.charCount },
                { "detectedTitle", doc.detectedTitle },
                { "detectedSubject", doc.detectedSubject },
                { "detectedGrade", doc.detectedGrade },
                { "extractedMediaCount", doc.extractedMedia.Count },
                { "extractedMedia", doc.extractedMedia },
                { "warnings", doc.warnings },
                { "previewText", preview }
            });
        }

        private static void HandleUploadExcel(MiniHttpRequest req, MiniHttpResponse resp)
        {
            string ct = req.ContentType ?? "";
            if (ct.Contains("application/json"))
            {
                Dictionary<string, object> body = ReadJsonBody(req);
                ExcelWorkbookData wb = new ExcelWorkbookData();
                wb.fileName = JsonHelper.GetStr(body, "fileName", "answers.xls");
                foreach (object so in JsonHelper.GetList(body, "sheets"))
                {
                    Dictionary<string, object> sd = so as Dictionary<string, object>;
                    if (sd == null) continue;
                    ExcelSheetData sheet = new ExcelSheetData();
                    sheet.name = JsonHelper.GetStr(sd, "name", "Sheet");
                    foreach (object ro in JsonHelper.GetList(sd, "rows"))
                    {
                        List<string> row = new List<string>();
                        System.Collections.IEnumerable arr = ro as System.Collections.IEnumerable;
                        if (arr != null)
                        {
                            foreach (object cell in arr) row.Add(Convert.ToString(cell ?? "").Trim());
                        }
                        if (row.Count > 0) sheet.rows.Add(row);
                    }
                    XlsxEngine.AnalyzeSheetStructure(sheet);
                    wb.sheets.Add(sheet);
                }
                string jsonUploadId = Storage.NewId("xls");
                Storage.SaveParsedExcel(jsonUploadId, wb);
                SendJson(resp, 200, new Dictionary<string, object> { { "uploadId", jsonUploadId }, { "workbook", wb } });
                return;
            }

            if (req.ContentLength64 > 25 * 1024 * 1024)
            {
                SendJson(resp, 400, new Dictionary<string, object> { { "error", "Kích thước tệp Excel vượt quá giới hạn 25MB." } });
                return;
            }

            List<MultipartPart> parts = ParseMultipart(req);
            MultipartPart filePart = FindPart(parts, "file");
            if (filePart == null || filePart.Data == null || filePart.Data.Length == 0)
            {
                SendJson(resp, 400, new Dictionary<string, object> { { "error", "Không nhận được tệp Excel đáp án." } });
                return;
            }

            string ext = Path.GetExtension(filePart.FileName ?? "").ToLowerInvariant();
            if (ext != ".xlsx" && ext != ".csv" && ext != ".tsv")
            {
                SendJson(resp, 400, new Dictionary<string, object> { { "error", "Định dạng Excel không hợp lệ (" + ext + "). Vui lòng dùng .xlsx hoặc .csv (hoặc lưu .xls thành .xlsx)." } });
                return;
            }

            string uploadId = Storage.NewId("xls");
            string savedPath = Path.Combine(Storage.UploadsDir, uploadId + ext);
            File.WriteAllBytes(savedPath, filePart.Data);

            ExcelWorkbookData wbParsed = XlsxEngine.ReadExcel(savedPath, filePart.FileName);
            Storage.SaveParsedExcel(uploadId, wbParsed);
            SendJson(resp, 200, new Dictionary<string, object> { { "uploadId", uploadId }, { "workbook", wbParsed } });
        }

        private static AnalysisJob StartAnalysisJob(ExamSet set, string requestedMode)
        {
            AnalysisJob job = new AnalysisJob();
            job.jobId = Storage.NewId("job");
            job.setId = set.id;
            job.status = "running";
            job.message = "Đang chuẩn bị tài liệu để phân tích...";

            lock (_jobLock) { _jobs[job.jobId] = job; }

            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                RunAnalysisJob(job, set, requestedMode);
            });
            return job;
        }

        private static void RunAnalysisJob(AnalysisJob job, ExamSet set, string requestedMode)
        {
            try
            {
                ParsedOutlineDocument outline = Storage.LoadParsedOutline(set.outlineUploadId);
                if (outline == null)
                {
                    job.status = "failed";
                    job.message = "Không tìm thấy dữ liệu đề cương đã tải lên.";
                    return;
                }

                AiConfig cfg = Storage.LoadAiConfig();
                bool useAi = (requestedMode != "structural") && !string.IsNullOrWhiteSpace(cfg.apiKey);

                if (!useAi)
                {
                    job.method = "structural";
                    job.modelUsed = "Bộ phân tích cấu trúc nội bộ";
                    job.totalChunks = 1;
                    job.completedChunks = 0;
                    job.message = "Đang phân tích cấu trúc đề cương (không có AI Key ở máy chủ)...";

                    AiAnalysisResult res = AiAnalyzer.ParseStructurally(outline);
                    ApplyAnalysisResultToSet(set, res, true);
                    set.analysisMethod = "structural";
                    set.analysisModel = job.modelUsed;
                    Reconciler.Reconcile(set, set.excelData);
                    Storage.SaveExamSet(set);

                    job.completedChunks = 1;
                    job.questionsFound = set.questions.Count;
                    job.status = "completed";
                    job.message = "Hoàn tất phân tích cấu trúc và đối chiếu " + set.questions.Count + " câu hỏi.";
                    return;
                }

                job.method = "ai";
                job.modelUsed = cfg.provider + " / " + cfg.model;

                string pdfBase64 = null;
                bool isWholePdfToGemini = false;
                if (outline.fileType == "pdf" && (cfg.provider ?? "").ToLowerInvariant() == "gemini" &&
                    !string.IsNullOrEmpty(outline.pdfBase64Path) && File.Exists(outline.pdfBase64Path))
                {
                    if ((outline.rawText ?? "").StartsWith("[PDF_BINARY_ATTACHED") || (outline.rawText ?? "").Length < 300)
                    {
                        pdfBase64 = File.ReadAllText(outline.pdfBase64Path, Encoding.ASCII);
                        isWholePdfToGemini = true;
                    }
                }

                List<string> chunks = isWholePdfToGemini
                    ? new List<string> { outline.rawText ?? "" }
                    : AiAnalyzer.SplitIntoChunks(outline.rawText ?? "", cfg.chunkSize);

                if (chunks.Count == 0) chunks.Add(outline.rawText ?? "");

                job.totalChunks = chunks.Count;
                job.completedChunks = 0;
                job.pendingChunkTexts = new List<string>(chunks);

                set.questions.Clear();
                set.topics.Clear();
                ProcessPendingChunks(job, set, cfg, pdfBase64);
            }
            catch (Exception ex)
            {
                job.status = "failed";
                job.errors.Add(ex.Message);
                job.message = "Lỗi phân tích: " + ex.Message;
            }
        }

        private static void ResumeAnalysisJob(AnalysisJob job)
        {
            ExamSet set = Storage.LoadExamSet(job.setId);
            AiConfig cfg = Storage.LoadAiConfig();
            if (set == null || job.pendingChunkTexts.Count == 0) return;
            job.status = "running";
            job.message = "Đang tiếp tục xử lý phần còn lại...";
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                ProcessPendingChunks(job, set, cfg, null);
            });
        }

        private static void ProcessPendingChunks(AnalysisJob job, ExamSet set, AiConfig cfg, string pdfBase64)
        {
            while (job.pendingChunkTexts.Count > 0)
            {
                int chunkIdx = job.completedChunks;
                string chunkText = job.pendingChunkTexts[0];
                job.message = "AI (" + cfg.model + ") đang phân tích phần " + (chunkIdx + 1) + "/" + job.totalChunks + "...";

                try
                {
                    AiAnalysisResult part = AiAnalyzer.AnalyzeChunkWithAi(cfg, chunkText, chunkIdx, job.totalChunks, chunkIdx == 0 ? pdfBase64 : null);
                    ApplyAnalysisResultToSet(set, part, chunkIdx == 0);
                    job.pendingChunkTexts.RemoveAt(0);
                    job.completedChunks++;
                    job.questionsFound = set.questions.Count;
                    Storage.SaveExamSet(set);
                }
                catch (Exception ex)
                {
                    job.errors.Add("Phần " + (chunkIdx + 1) + ": " + ex.Message);
                    job.status = "partial";
                    job.message = "Tạm dừng ở phần " + (chunkIdx + 1) + "/" + job.totalChunks + ": " + ex.Message + ". Bạn có thể nhấn 'Tiếp tục xử lý phần còn lại'.";
                    Reconciler.Reconcile(set, set.excelData);
                    Storage.SaveExamSet(set);
                    return;
                }
            }

            set.analysisMethod = "ai";
            set.analysisModel = job.modelUsed;
            Reconciler.Reconcile(set, set.excelData);
            Storage.SaveExamSet(set);
            job.questionsFound = set.questions.Count;
            job.status = "completed";
            job.message = "AI đã phân tích hoàn tất " + set.questions.Count + " câu hỏi và đối chiếu với Excel.";
        }

        private static void ApplyAnalysisResultToSet(ExamSet set, AiAnalysisResult part, bool allowOverwriteMeta)
        {
            if (part == null) return;
            if (allowOverwriteMeta)
            {
                if (!string.IsNullOrWhiteSpace(part.subject) && (string.IsNullOrWhiteSpace(set.subject) || set.subject == "Chưa phân loại"))
                    set.subject = part.subject.Trim();
                if (!string.IsNullOrWhiteSpace(part.grade) && string.IsNullOrWhiteSpace(set.grade))
                    set.grade = part.grade.Trim();
                if (!string.IsNullOrWhiteSpace(part.title) && string.IsNullOrWhiteSpace(set.title))
                    set.title = part.title.Trim();
            }

            if (part.topics != null)
            {
                foreach (string t in part.topics)
                {
                    if (!string.IsNullOrWhiteSpace(t) && !set.topics.Contains(t.Trim()))
                        set.topics.Add(t.Trim());
                }
            }

            if (part.questions != null)
            {
                foreach (QuestionItem q in part.questions)
                {
                    if (!string.IsNullOrWhiteSpace(q.topic) && !set.topics.Contains(q.topic.Trim()))
                        set.topics.Add(q.topic.Trim());
                    q.order = set.questions.Count + 1;
                    if (string.IsNullOrWhiteSpace(q.code)) q.code = "Q" + q.order.ToString("000");
                    set.questions.Add(q);
                }
            }
        }

        private static void ApplyManualExcelMapping(ExamSet set, Dictionary<string, object> body)
        {
            if (set.excelData == null || set.excelData.sheets == null) return;
            List<object> sheetMaps = JsonHelper.GetList(body, "sheets");
            foreach (object smo in sheetMaps)
            {
                Dictionary<string, object> sm = smo as Dictionary<string, object>;
                if (sm == null) continue;
                string sheetName = JsonHelper.GetStr(sm, "name", "");
                ExcelSheetData target = null;
                foreach (ExcelSheetData sh in set.excelData.sheets)
                {
                    if (sh.name == sheetName) { target = sh; break; }
                }
                if (target == null) continue;

                string role = JsonHelper.GetStr(sm, "detectedRole", target.detectedRole);
                int headerRow = JsonHelper.GetInt(sm, "headerRowIndex", target.headerRowIndex);
                target.detectedRole = role;
                if (headerRow >= 0 && headerRow < target.rows.Count)
                {
                    target.headerRowIndex = headerRow;
                    target.headers = new List<string>(target.rows[headerRow]);
                }

                Dictionary<string, object> cm = sm.ContainsKey("columnMap") ? sm["columnMap"] as Dictionary<string, object> : null;
                if (cm != null)
                {
                    target.columnMap.Clear();
                    foreach (KeyValuePair<string, object> kv in cm)
                    {
                        int colIdx;
                        if (kv.Value != null && int.TryParse(Convert.ToString(kv.Value), out colIdx) && colIdx >= 0)
                        {
                            target.columnMap[kv.Key] = colIdx;
                        }
                    }
                }
            }
        }

        private static void UpdateExamSetFromBody(ExamSet set, Dictionary<string, object> body)
        {
            if (body.ContainsKey("title")) set.title = JsonHelper.GetStr(body, "title", set.title);
            if (body.ContainsKey("subject")) set.subject = JsonHelper.GetStr(body, "subject", set.subject);
            if (body.ContainsKey("grade")) set.grade = JsonHelper.GetStr(body, "grade", set.grade);
            if (body.ContainsKey("description")) set.description = JsonHelper.GetStr(body, "description", set.description);
            if (body.ContainsKey("topics")) set.topics = JsonHelper.GetStrList(body, "topics");

            if (body.ContainsKey("settings"))
            {
                Dictionary<string, object> sd = body["settings"] as Dictionary<string, object>;
                if (sd != null)
                {
                    if (set.settings == null) set.settings = new ExamSettings();
                    set.settings.allowPractice = JsonHelper.GetBool(sd, "allowPractice", set.settings.allowPractice);
                    set.settings.allowExam = JsonHelper.GetBool(sd, "allowExam", set.settings.allowExam);
                    set.settings.shuffleQuestions = JsonHelper.GetBool(sd, "shuffleQuestions", set.settings.shuffleQuestions);
                    set.settings.shuffleOptions = JsonHelper.GetBool(sd, "shuffleOptions", set.settings.shuffleOptions);
                    set.settings.showExplanationInPractice = JsonHelper.GetBool(sd, "showExplanationInPractice", set.settings.showExplanationInPractice);
                    set.settings.showAnswerAfterSubmitInExam = JsonHelper.GetBool(sd, "showAnswerAfterSubmitInExam", set.settings.showAnswerAfterSubmitInExam);
                    set.settings.passingScorePercent = JsonHelper.GetInt(sd, "passingScorePercent", set.settings.passingScorePercent);
                }
            }

            if (body.ContainsKey("questions"))
            {
                List<QuestionItem> updated = new List<QuestionItem>();
                int idx = 1;
                foreach (object qo in JsonHelper.GetList(body, "questions"))
                {
                    Dictionary<string, object> qd = qo as Dictionary<string, object>;
                    if (qd == null) continue;
                    QuestionItem q = new QuestionItem();
                    q.id = JsonHelper.GetStr(qd, "id", Storage.NewId("q"));
                    q.code = JsonHelper.GetStr(qd, "code", "Q" + idx.ToString("000"));
                    q.order = idx++;
                    q.topic = JsonHelper.GetStr(qd, "topic", "Chung");
                    q.type = JsonHelper.GetStr(qd, "type", "mcq_single");
                    q.rawTypeLabel = JsonHelper.GetStr(qd, "rawTypeLabel", "");
                    q.sharedContext = JsonHelper.GetStr(qd, "sharedContext", "");
                    q.prompt = JsonHelper.GetStr(qd, "prompt", "");
                    q.correctAnswer = JsonHelper.GetStr(qd, "correctAnswer", "");
                    q.acceptableAnswers = JsonHelper.GetStrList(qd, "acceptableAnswers");
                    q.explanation = JsonHelper.GetStr(qd, "explanation", "");
                    q.keyPoints = JsonHelper.GetStrList(qd, "keyPoints").Count > 0 ? string.Join("; ", JsonHelper.GetStrList(qd, "keyPoints").ToArray()) : JsonHelper.GetStr(qd, "keyPoints", "");
                    q.maxScore = JsonHelper.GetDouble(qd, "maxScore", 1.0);
                    q.aiDetected = JsonHelper.GetBool(qd, "aiDetected", false);
                    q.aiConfidence = JsonHelper.GetDouble(qd, "aiConfidence", 1.0);
                    q.aiNote = JsonHelper.GetStr(qd, "aiNote", "");
                    q.excelMatched = JsonHelper.GetBool(qd, "excelMatched", false);
                    q.excelFoundAnswer = JsonHelper.GetStr(qd, "excelFoundAnswer", q.correctAnswer);
                    q.excelSheet = JsonHelper.GetStr(qd, "excelSheet", "");
                    q.excelRow = JsonHelper.GetInt(qd, "excelRow", 0);
                    q.matchStatus = JsonHelper.GetStr(qd, "matchStatus", "matched");
                    q.statusDetail = JsonHelper.GetStr(qd, "statusDetail", "");
                    q.teacherConfirmed = JsonHelper.GetBool(qd, "teacherConfirmed", false);

                    foreach (object mo in JsonHelper.GetList(qd, "media"))
                    {
                        Dictionary<string, object> md = mo as Dictionary<string, object>;
                        if (md == null) continue;
                        q.media.Add(new MediaItem
                        {
                            id = JsonHelper.GetStr(md, "id", ""),
                            url = JsonHelper.GetStr(md, "url", ""),
                            originalName = JsonHelper.GetStr(md, "originalName", ""),
                            caption = JsonHelper.GetStr(md, "caption", "")
                        });
                    }
                    foreach (object oo in JsonHelper.GetList(qd, "options"))
                    {
                        Dictionary<string, object> od = oo as Dictionary<string, object>;
                        if (od == null) continue;
                        q.options.Add(new OptionItem
                        {
                            key = JsonHelper.GetStr(od, "key", ""),
                            text = JsonHelper.GetStr(od, "text", "")
                        });
                    }
                    foreach (object so in JsonHelper.GetList(qd, "subItems"))
                    {
                        Dictionary<string, object> sd = so as Dictionary<string, object>;
                        if (sd == null) continue;
                        q.subItems.Add(new SubItem
                        {
                            key = JsonHelper.GetStr(sd, "key", ""),
                            text = JsonHelper.GetStr(sd, "text", ""),
                            rightText = JsonHelper.GetStr(sd, "rightText", ""),
                            orderIndex = JsonHelper.GetInt(sd, "orderIndex", 1),
                            correctAnswer = JsonHelper.GetStr(sd, "correctAnswer", ""),
                            equivalents = JsonHelper.GetStrList(sd, "equivalents")
                        });
                    }
                    updated.Add(q);
                }
                set.questions = updated;
            }
        }

        private static QuestionItem FindQuestion(ExamSet set, string qid)
        {
            if (set.questions == null) return null;
            foreach (QuestionItem q in set.questions)
            {
                if (q.id == qid) return q;
            }
            return null;
        }

        private static StudentAnswerInput ParseStudentInput(Dictionary<string, object> d)
        {
            StudentAnswerInput inp = new StudentAnswerInput();
            if (d == null) return inp;
            inp.questionId = JsonHelper.GetStr(d, "questionId", "");
            inp.answer = JsonHelper.GetStr(d, "answer", "");
            inp.multiAnswers = JsonHelper.GetStrList(d, "multiAnswers");
            inp.orderedItems = JsonHelper.GetStrList(d, "orderedItems");
            if (d.ContainsKey("subAnswers"))
            {
                Dictionary<string, object> sa = d["subAnswers"] as Dictionary<string, object>;
                if (sa != null)
                {
                    foreach (KeyValuePair<string, object> kv in sa)
                    {
                        inp.subAnswers[kv.Key] = Convert.ToString(kv.Value ?? "");
                    }
                }
            }
            return inp;
        }

        private static void ServeStatic(MiniHttpResponse resp, string urlPath)
        {
            if (urlPath == "/" || urlPath == "") urlPath = "/index.html";
            string rel = urlPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            string fullPath = Path.GetFullPath(Path.Combine(Storage.PublicDir, rel));

            if (!fullPath.StartsWith(Path.GetFullPath(Storage.PublicDir), StringComparison.OrdinalIgnoreCase))
            {
                resp.StatusCode = 403;
                resp.CloseEmpty();
                return;
            }

            if (!File.Exists(fullPath))
            {
                fullPath = Path.Combine(Storage.PublicDir, "index.html");
            }

            if (!File.Exists(fullPath))
            {
                resp.StatusCode = 404;
                resp.CloseEmpty();
                return;
            }

            byte[] bytes = File.ReadAllBytes(fullPath);
            resp.StatusCode = 200;
            resp.ContentType = GetMimeType(fullPath);
            resp.SendBytes(bytes);
        }

        private static string GetMimeType(string filePath)
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            switch (ext)
            {
                case ".html": return "text/html; charset=utf-8";
                case ".css": return "text/css; charset=utf-8";
                case ".js": return "application/javascript; charset=utf-8";
                case ".json": return "application/json; charset=utf-8";
                case ".svg": return "image/svg+xml";
                case ".png": return "image/png";
                case ".jpg":
                case ".jpeg": return "image/jpeg";
                case ".gif": return "image/gif";
                case ".webp": return "image/webp";
                case ".woff2": return "font/woff2";
                default: return "application/octet-stream";
            }
        }

        private static Dictionary<string, object> ReadJsonBody(MiniHttpRequest req)
        {
            string body = Encoding.UTF8.GetString(req.BodyBytes ?? new byte[0]);
            return JsonHelper.DeserializeDict(body);
        }

        private static void SendJson(MiniHttpResponse resp, int statusCode, object obj)
        {
            string json = JsonHelper.Serialize(obj);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            resp.StatusCode = statusCode;
            resp.ContentType = "application/json; charset=utf-8";
            resp.SendBytes(bytes);
        }

        private static MultipartPart FindPart(List<MultipartPart> parts, string name)
        {
            foreach (MultipartPart p in parts)
            {
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p;
            }
            return null;
        }

        private static List<MultipartPart> ParseMultipart(MiniHttpRequest req)
        {
            List<MultipartPart> result = new List<MultipartPart>();
            string ct = req.ContentType ?? "";
            int bIdx = ct.IndexOf("boundary=", StringComparison.OrdinalIgnoreCase);
            if (bIdx < 0) return result;
            string boundary = ct.Substring(bIdx + 9).Trim().Trim('"');
            int semi = boundary.IndexOf(';');
            if (semi >= 0) boundary = boundary.Substring(0, semi).Trim();

            byte[] raw = req.BodyBytes ?? new byte[0];
            byte[] delim = Encoding.ASCII.GetBytes("--" + boundary);
            byte[] headerSep = new byte[] { 13, 10, 13, 10 };

            int pos = IndexOfBytes(raw, delim, 0);
            while (pos >= 0)
            {
                pos += delim.Length;
                if (pos + 1 < raw.Length && raw[pos] == '-' && raw[pos + 1] == '-') break;
                if (pos + 1 < raw.Length && raw[pos] == 13 && raw[pos + 1] == 10) pos += 2;
                else if (pos < raw.Length && raw[pos] == 10) pos += 1;

                int nextDelim = IndexOfBytes(raw, delim, pos);
                if (nextDelim < 0) break;

                int hdrEnd = IndexOfBytes(raw, headerSep, pos);
                if (hdrEnd < 0 || hdrEnd > nextDelim)
                {
                    pos = nextDelim;
                    continue;
                }

                string hdrText = Encoding.UTF8.GetString(raw, pos, hdrEnd - pos);
                int dataStart = hdrEnd + 4;
                int dataEnd = nextDelim;
                if (dataEnd >= dataStart + 2 && raw[dataEnd - 2] == 13 && raw[dataEnd - 1] == 10)
                    dataEnd -= 2;
                else if (dataEnd >= dataStart + 1 && raw[dataEnd - 1] == 10)
                    dataEnd -= 1;

                MultipartPart part = new MultipartPart();
                part.Data = new byte[Math.Max(0, dataEnd - dataStart)];
                if (part.Data.Length > 0) Buffer.BlockCopy(raw, dataStart, part.Data, 0, part.Data.Length);

                string[] hLines = hdrText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string hl in hLines)
                {
                    if (hl.StartsWith("Content-Disposition:", StringComparison.OrdinalIgnoreCase))
                    {
                        part.Name = ExtractAttr(hl, "name");
                        part.FileName = ExtractAttr(hl, "filename");
                    }
                    else if (hl.StartsWith("Content-Type:", StringComparison.OrdinalIgnoreCase))
                    {
                        part.ContentType = hl.Substring("Content-Type:".Length).Trim();
                    }
                }
                result.Add(part);
                pos = nextDelim;
            }
            return result;
        }

        private static string ExtractAttr(string headerLine, string attrName)
        {
            string quotedKey = attrName + "=\"";
            int idx = headerLine.IndexOf(quotedKey, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                int start = idx + quotedKey.Length;
                int end = headerLine.IndexOf('"', start);
                if (end >= 0) return headerLine.Substring(start, end - start);
            }
            string bareKey = attrName + "=";
            int bIdx = headerLine.IndexOf(bareKey, StringComparison.OrdinalIgnoreCase);
            if (bIdx >= 0)
            {
                int start = bIdx + bareKey.Length;
                int end = headerLine.IndexOf(';', start);
                string val = end >= 0 ? headerLine.Substring(start, end - start) : headerLine.Substring(start);
                return val.Trim().Trim('"');
            }
            return null;
        }

        private static int IndexOfBytes(byte[] haystack, byte[] needle, int start)
        {
            if (needle.Length == 0 || start + needle.Length > haystack.Length) return -1;
            int limit = haystack.Length - needle.Length;
            for (int i = start; i <= limit; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j]) { match = false; break; }
                }
                if (match) return i;
            }
            return -1;
        }
    }
}
