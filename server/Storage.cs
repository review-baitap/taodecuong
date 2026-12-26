using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ExamPlatform
{
    public static class Storage
    {
        public static string BaseDir;
        public static string DataDir;
        public static string ConfigDir;
        public static string SetsDir;
        public static string UploadsDir;
        public static string MediaDir;
        public static string AttemptsDir;
        public static string PublicDir;

        private static readonly object _lock = new object();

        public static void Init(string baseDir)
        {
            BaseDir = baseDir;
            DataDir = Path.Combine(baseDir, "data");
            ConfigDir = Path.Combine(DataDir, "config");
            SetsDir = Path.Combine(DataDir, "sets");
            UploadsDir = Path.Combine(DataDir, "uploads");
            MediaDir = Path.Combine(DataDir, "media");
            AttemptsDir = Path.Combine(DataDir, "attempts");
            PublicDir = Path.Combine(baseDir, "public");

            Directory.CreateDirectory(DataDir);
            Directory.CreateDirectory(ConfigDir);
            Directory.CreateDirectory(SetsDir);
            Directory.CreateDirectory(UploadsDir);
            Directory.CreateDirectory(MediaDir);
            Directory.CreateDirectory(AttemptsDir);
        }

        public static string NewId(string prefix)
        {
            return prefix + "_" + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "_" + Guid.NewGuid().ToString("N").Substring(0, 6);
        }

        public static string SafeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "file";
            char[] invalid = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder();
            foreach (char c in name)
            {
                bool bad = false;
                foreach (char ic in invalid)
                {
                    if (c == ic) { bad = true; break; }
                }
                sb.Append(bad ? '_' : c);
            }
            return sb.ToString();
        }

        // --- AI & Teacher Config (strictly server-side) ---
        public static AiConfig LoadAiConfig()
        {
            lock (_lock)
            {
                string path = Path.Combine(ConfigDir, "ai_config.json");
                AiConfig cfg = new AiConfig();
                if (File.Exists(path))
                {
                    try
                    {
                        string json = File.ReadAllText(path, Encoding.UTF8);
                        AiConfig loaded = JsonHelper.Deserialize<AiConfig>(json);
                        if (loaded != null) cfg = loaded;
                    }
                    catch { }
                }
                // Environment variable fallback if apiKey not saved yet
                if (string.IsNullOrEmpty(cfg.apiKey))
                {
                    string envGemini = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
                    string envOpenAi = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
                    if (cfg.provider == "gemini" && !string.IsNullOrEmpty(envGemini)) cfg.apiKey = envGemini;
                    else if (cfg.provider == "openai" && !string.IsNullOrEmpty(envOpenAi)) cfg.apiKey = envOpenAi;
                    else if (!string.IsNullOrEmpty(envGemini)) { cfg.provider = "gemini"; cfg.apiKey = envGemini; }
                    else if (!string.IsNullOrEmpty(envOpenAi)) { cfg.provider = "openai"; cfg.apiKey = envOpenAi; }
                }
                if (string.IsNullOrEmpty(cfg.teacherPin)) cfg.teacherPin = "giaovien2026";
                if (cfg.chunkSize <= 0) cfg.chunkSize = 12000;
                return cfg;
            }
        }

        public static void SaveAiConfig(AiConfig cfg)
        {
            lock (_lock)
            {
                string path = Path.Combine(ConfigDir, "ai_config.json");
                File.WriteAllText(path, JsonHelper.Serialize(cfg), Encoding.UTF8);
            }
        }

        public static string MaskKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";
            if (key.Length <= 8) return "****";
            return key.Substring(0, 4) + "..." + key.Substring(key.Length - 4);
        }

        // --- Teacher Sessions ---
        private static readonly Dictionary<string, DateTime> _sessions = new Dictionary<string, DateTime>();

        public static string CreateTeacherSession()
        {
            lock (_lock)
            {
                byte[] bytes = new byte[24];
                using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
                {
                    rng.GetBytes(bytes);
                }
                string token = Convert.ToBase64String(bytes).Replace("+", "-").Replace("/", "_").Replace("=", "");
                _sessions[token] = DateTime.UtcNow.AddHours(24);
                return token;
            }
        }

        public static bool ValidateTeacherSession(string token)
        {
            if (string.IsNullOrEmpty(token)) return false;
            lock (_lock)
            {
                DateTime exp;
                if (_sessions.TryGetValue(token, out exp))
                {
                    if (exp > DateTime.UtcNow) return true;
                    _sessions.Remove(token);
                }
                return false;
            }
        }

        // --- Exam Sets ---
        public static List<ExamSet> ListExamSets(bool publishedOnly)
        {
            lock (_lock)
            {
                List<ExamSet> list = new List<ExamSet>();
                if (!Directory.Exists(SetsDir)) return list;
                string[] files = Directory.GetFiles(SetsDir, "*.json");
                foreach (string f in files)
                {
                    try
                    {
                        string json = File.ReadAllText(f, Encoding.UTF8);
                        ExamSet s = JsonHelper.Deserialize<ExamSet>(json);
                        if (s != null)
                        {
                            if (!publishedOnly || s.status == "published")
                            {
                                list.Add(s);
                            }
                        }
                    }
                    catch { }
                }
                list.Sort(delegate(ExamSet a, ExamSet b)
                {
                    return string.Compare(b.updatedAt ?? "", a.updatedAt ?? "", StringComparison.Ordinal);
                });
                return list;
            }
        }

        public static ExamSet LoadExamSet(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            string safeId = SafeFileName(id);
            lock (_lock)
            {
                string path = Path.Combine(SetsDir, safeId + ".json");
                if (!File.Exists(path)) return null;
                string json = File.ReadAllText(path, Encoding.UTF8);
                return JsonHelper.Deserialize<ExamSet>(json);
            }
        }

        public static void SaveExamSet(ExamSet set)
        {
            if (set == null || string.IsNullOrEmpty(set.id)) return;
            set.updatedAt = DateTime.UtcNow.ToString("o");
            if (string.IsNullOrEmpty(set.createdAt)) set.createdAt = set.updatedAt;
            string safeId = SafeFileName(set.id);
            lock (_lock)
            {
                string path = Path.Combine(SetsDir, safeId + ".json");
                File.WriteAllText(path, JsonHelper.Serialize(set), Encoding.UTF8);
            }
        }

        public static bool DeleteExamSet(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            string safeId = SafeFileName(id);
            lock (_lock)
            {
                string path = Path.Combine(SetsDir, safeId + ".json");
                if (File.Exists(path))
                {
                    File.Delete(path);
                    // Also delete associated attempts
                    string attPath = Path.Combine(AttemptsDir, safeId + ".json");
                    if (File.Exists(attPath)) File.Delete(attPath);
                    return true;
                }
                return false;
            }
        }

        // Strip answers when serving ExamSet to student in exam mode or list!
        public static Dictionary<string, object> BuildStudentSetSummary(ExamSet s)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["id"] = s.id;
            d["title"] = s.title;
            d["subject"] = s.subject;
            d["grade"] = s.grade;
            d["description"] = s.description;
            d["topics"] = s.topics ?? new List<string>();
            d["questionCount"] = s.questions != null ? s.questions.Count : 0;
            d["publishedAt"] = s.publishedAt;
            d["settings"] = s.settings;
            // Count distinct question types
            HashSet<string> typeSet = new HashSet<string>();
            if (s.questions != null)
            {
                foreach (QuestionItem q in s.questions)
                {
                    if (!string.IsNullOrEmpty(q.type)) typeSet.Add(q.type);
                }
            }
            d["sectionCount"] = Math.Max(1, typeSet.Count);
            d["questionTypes"] = new List<string>(typeSet);
            return d;
        }

        public static Dictionary<string, object> BuildStudentExamPayload(ExamSet s, string mode)
        {
            bool includeAnswers = (mode == "practice");
            Dictionary<string, object> payload = BuildStudentSetSummary(s);
            payload["mode"] = mode;

            List<Dictionary<string, object>> qList = new List<Dictionary<string, object>>();
            if (s.questions != null)
            {
                foreach (QuestionItem q in s.questions)
                {
                    Dictionary<string, object> qd = new Dictionary<string, object>();
                    qd["id"] = q.id;
                    qd["code"] = q.code;
                    qd["order"] = q.order;
                    qd["topic"] = q.topic;
                    qd["type"] = q.type;
                    qd["rawTypeLabel"] = q.rawTypeLabel;
                    qd["sharedContext"] = q.sharedContext;
                    qd["prompt"] = q.prompt;
                    qd["media"] = q.media;
                    qd["options"] = q.options;
                    qd["maxScore"] = q.maxScore;

                    List<Dictionary<string, object>> subs = new List<Dictionary<string, object>>();
                    if (q.subItems != null)
                    {
                        foreach (SubItem sub in q.subItems)
                        {
                            Dictionary<string, object> sd = new Dictionary<string, object>();
                            sd["key"] = sub.key;
                            sd["text"] = sub.text;
                            if (includeAnswers)
                            {
                                sd["rightText"] = sub.rightText;
                                sd["orderIndex"] = sub.orderIndex;
                                sd["correctAnswer"] = sub.correctAnswer;
                                sd["equivalents"] = sub.equivalents;
                            }
                            else
                            {
                                // For matching in exam mode, never expose which rightText pairs with which subItem directly!
                                // Right choices are sent shuffled separately at question level!
                                // For ordering in exam mode, send items without orderIndex!
                            }
                            subs.Add(sd);
                        }
                    }
                    qd["subItems"] = subs;

                    // For matching: provide shuffled right-column choices list so student can pick without seeing pairing!
                    if (q.type == "matching" && q.subItems != null)
                    {
                        List<string> rightChoices = new List<string>();
                        foreach (SubItem sub in q.subItems)
                        {
                            if (!string.IsNullOrEmpty(sub.rightText)) rightChoices.Add(sub.rightText);
                        }
                        if (!includeAnswers)
                        {
                            rightChoices.Sort(StringComparer.Ordinal);
                        }
                        qd["matchingRightChoices"] = rightChoices;
                    }

                    // For ordering in exam mode: send shuffled pool of items (without orderIndex)
                    if (q.type == "ordering" && q.subItems != null && !includeAnswers)
                    {
                        List<Dictionary<string, object>> shuffledPool = new List<Dictionary<string, object>>();
                        foreach (SubItem sub in q.subItems)
                        {
                            Dictionary<string, object> pd = new Dictionary<string, object>();
                            pd["key"] = sub.key;
                            pd["text"] = sub.text;
                            shuffledPool.Add(pd);
                        }
                        // Deterministic deterministic-looking scramble by text hash so order is not leaked
                        shuffledPool.Sort(delegate(Dictionary<string, object> a, Dictionary<string, object> b)
                        {
                            return string.Compare(Convert.ToString(a["text"]), Convert.ToString(b["text"]), StringComparison.Ordinal);
                        });
                        qd["orderingPool"] = shuffledPool;
                    }

                    if (includeAnswers)
                    {
                        qd["correctAnswer"] = q.correctAnswer;
                        qd["acceptableAnswers"] = q.acceptableAnswers;
                        qd["explanation"] = (s.settings != null && s.settings.showExplanationInPractice) ? q.explanation : "";
                        qd["keyPoints"] = q.keyPoints;
                    }

                    qList.Add(qd);
                }
            }
            payload["questions"] = qList;
            return payload;
        }

        // --- Parsed Outline Storage ---
        public static void SaveParsedOutline(ParsedOutlineDocument doc)
        {
            if (doc == null || string.IsNullOrEmpty(doc.uploadId)) return;
            lock (_lock)
            {
                string path = Path.Combine(UploadsDir, SafeFileName(doc.uploadId) + "_outline.json");
                File.WriteAllText(path, JsonHelper.Serialize(doc), Encoding.UTF8);
            }
        }

        public static ParsedOutlineDocument LoadParsedOutline(string uploadId)
        {
            if (string.IsNullOrEmpty(uploadId)) return null;
            lock (_lock)
            {
                string path = Path.Combine(UploadsDir, SafeFileName(uploadId) + "_outline.json");
                if (!File.Exists(path)) return null;
                return JsonHelper.Deserialize<ParsedOutlineDocument>(File.ReadAllText(path, Encoding.UTF8));
            }
        }

        public static void SaveParsedExcel(string uploadId, ExcelWorkbookData wb)
        {
            if (wb == null || string.IsNullOrEmpty(uploadId)) return;
            lock (_lock)
            {
                string path = Path.Combine(UploadsDir, SafeFileName(uploadId) + "_excel.json");
                File.WriteAllText(path, JsonHelper.Serialize(wb), Encoding.UTF8);
            }
        }

        public static ExcelWorkbookData LoadParsedExcel(string uploadId)
        {
            if (string.IsNullOrEmpty(uploadId)) return null;
            lock (_lock)
            {
                string path = Path.Combine(UploadsDir, SafeFileName(uploadId) + "_excel.json");
                if (!File.Exists(path)) return null;
                return JsonHelper.Deserialize<ExcelWorkbookData>(File.ReadAllText(path, Encoding.UTF8));
            }
        }

        // --- Student Attempts ---
        public static void SaveAttempt(StudentAttempt attempt)
        {
            if (attempt == null || string.IsNullOrEmpty(attempt.setId)) return;
            string safeSetId = SafeFileName(attempt.setId);
            lock (_lock)
            {
                List<StudentAttempt> all = LoadAttemptsInternal(safeSetId);
                all.Insert(0, attempt);
                string path = Path.Combine(AttemptsDir, safeSetId + ".json");
                File.WriteAllText(path, JsonHelper.Serialize(all), Encoding.UTF8);
            }
        }

        public static List<StudentAttempt> LoadAttempts(string setId)
        {
            string safeSetId = SafeFileName(setId);
            lock (_lock)
            {
                return LoadAttemptsInternal(safeSetId);
            }
        }

        private static List<StudentAttempt> LoadAttemptsInternal(string safeSetId)
        {
            string path = Path.Combine(AttemptsDir, safeSetId + ".json");
            if (!File.Exists(path)) return new List<StudentAttempt>();
            try
            {
                List<StudentAttempt> loaded = JsonHelper.Deserialize<List<StudentAttempt>>(File.ReadAllText(path, Encoding.UTF8));
                return loaded ?? new List<StudentAttempt>();
            }
            catch
            {
                return new List<StudentAttempt>();
            }
        }
    }
}
