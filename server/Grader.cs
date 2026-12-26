using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ExamPlatform
{
    public static class Grader
    {
        public static GradedQuestionResult GradeSingle(QuestionItem q, StudentAnswerInput input)
        {
            GradedQuestionResult res = new GradedQuestionResult();
            res.questionId = q.id;
            res.code = q.code;
            res.type = q.type;
            res.topic = q.topic ?? "Chung";
            res.maxScore = q.maxScore > 0 ? q.maxScore : 1.0;
            res.explanation = q.explanation ?? "";
            res.keyPoints = q.keyPoints ?? "";

            if (input == null) input = new StudentAnswerInput();

            if (q.type == "mcq_single")
            {
                string stu = (input.answer ?? "").Trim().ToUpperInvariant();
                string cor = (q.correctAnswer ?? "").Trim().ToUpperInvariant();
                res.isAnswered = stu.Length > 0;
                res.studentAnswerSummary = stu;
                res.correctAnswerSummary = cor;
                res.isCorrect = res.isAnswered && stu == cor;
                res.earnedScore = res.isCorrect ? res.maxScore : 0;
                return res;
            }

            if (q.type == "mcq_multi")
            {
                HashSet<string> stuSet = new HashSet<string>();
                if (input.multiAnswers != null)
                {
                    foreach (string s in input.multiAnswers)
                    {
                        string t = (s ?? "").Trim().ToUpperInvariant();
                        if (t.Length > 0) stuSet.Add(t);
                    }
                }
                else if (!string.IsNullOrEmpty(input.answer))
                {
                    foreach (string s in input.answer.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string t = s.Trim().ToUpperInvariant();
                        if (t.Length > 0) stuSet.Add(t);
                    }
                }

                HashSet<string> corSet = new HashSet<string>();
                foreach (string s in (q.correctAnswer ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string t = s.Trim().ToUpperInvariant();
                    if (t.Length > 0) corSet.Add(t);
                }

                List<string> stuSorted = new List<string>(stuSet);
                stuSorted.Sort(StringComparer.Ordinal);
                List<string> corSorted = new List<string>(corSet);
                corSorted.Sort(StringComparer.Ordinal);

                res.isAnswered = stuSorted.Count > 0;
                res.studentAnswerSummary = string.Join(", ", stuSorted.ToArray());
                res.correctAnswerSummary = string.Join(", ", corSorted.ToArray());
                res.isCorrect = res.isAnswered && stuSet.SetEquals(corSet);
                res.earnedScore = res.isCorrect ? res.maxScore : 0;
                return res;
            }

            if (q.type == "true_false")
            {
                int totalSubs = q.subItems != null ? q.subItems.Count : 0;
                if (totalSubs == 0)
                {
                    string stu = NormalizeTf(input.answer);
                    string cor = NormalizeTf(q.correctAnswer);
                    res.isAnswered = stu.Length > 0;
                    res.studentAnswerSummary = stu;
                    res.correctAnswerSummary = cor;
                    res.isCorrect = res.isAnswered && stu == cor;
                    res.earnedScore = res.isCorrect ? res.maxScore : 0;
                    return res;
                }

                int correctSubs = 0;
                int answeredSubs = 0;
                List<string> stuParts = new List<string>();
                List<string> corParts = new List<string>();

                foreach (SubItem sub in q.subItems)
                {
                    string stuRaw = "";
                    if (input.subAnswers != null && input.subAnswers.ContainsKey(sub.key))
                        stuRaw = input.subAnswers[sub.key];
                    string stuVal = NormalizeTf(stuRaw);
                    string corVal = NormalizeTf(sub.correctAnswer);

                    if (stuVal.Length > 0) answeredSubs++;
                    bool ok = (stuVal.Length > 0 && stuVal == corVal);
                    if (ok) correctSubs++;

                    res.subCorrectness[sub.key] = ok;
                    stuParts.Add(sub.key + ": " + (stuVal.Length > 0 ? stuVal : "—"));
                    corParts.Add(sub.key + ": " + corVal);
                }

                res.isAnswered = answeredSubs > 0;
                res.studentAnswerSummary = string.Join(" | ", stuParts.ToArray());
                res.correctAnswerSummary = string.Join(" | ", corParts.ToArray());
                res.isCorrect = (correctSubs == totalSubs && totalSubs > 0);
                res.isPartial = (correctSubs > 0 && correctSubs < totalSubs);
                // Standard Vietnamese 2025 True/False scoring: proportional or exact
                res.earnedScore = totalSubs > 0 ? Math.Round(res.maxScore * ((double)correctSubs / totalSubs), 2) : 0;
                return res;
            }

            if (q.type == "short_answer")
            {
                string stu = NormalizeShortAnswer(input.answer);
                res.isAnswered = stu.Length > 0;
                res.studentAnswerSummary = (input.answer ?? "").Trim();

                List<string> accepted = new List<string>();
                if (!string.IsNullOrEmpty(q.correctAnswer)) accepted.Add(q.correctAnswer);
                if (q.acceptableAnswers != null)
                {
                    foreach (string a in q.acceptableAnswers)
                    {
                        if (!string.IsNullOrEmpty(a) && !accepted.Contains(a)) accepted.Add(a);
                    }
                }
                res.correctAnswerSummary = string.Join(" | ", accepted.ToArray());

                bool match = false;
                foreach (string a in accepted)
                {
                    if (NormalizeShortAnswer(a) == stu && stu.Length > 0)
                    {
                        match = true;
                        break;
                    }
                }
                res.isCorrect = match;
                res.earnedScore = match ? res.maxScore : 0;
                return res;
            }

            if (q.type == "fill_blank")
            {
                int totalSlots = q.subItems != null ? q.subItems.Count : 0;
                int correctSlots = 0;
                int answeredSlots = 0;
                List<string> stuParts = new List<string>();
                List<string> corParts = new List<string>();

                if (totalSlots > 0)
                {
                    foreach (SubItem sub in q.subItems)
                    {
                        string stuRaw = "";
                        if (input.subAnswers != null && input.subAnswers.ContainsKey(sub.key))
                            stuRaw = input.subAnswers[sub.key];
                        string stuNorm = NormalizeShortAnswer(stuRaw);
                        string corNorm = NormalizeShortAnswer(sub.correctAnswer);
                        if (stuNorm.Length > 0) answeredSlots++;
                        bool ok = stuNorm.Length > 0 && stuNorm == corNorm;
                        if (ok) correctSlots++;
                        res.subCorrectness[sub.key] = ok;
                        stuParts.Add("[" + sub.key + "] " + ((stuRaw ?? "").Trim().Length > 0 ? stuRaw.Trim() : "—"));
                        corParts.Add("[" + sub.key + "] " + (sub.correctAnswer ?? ""));
                    }
                }

                res.isAnswered = answeredSlots > 0;
                res.studentAnswerSummary = string.Join("; ", stuParts.ToArray());
                res.correctAnswerSummary = string.Join("; ", corParts.ToArray());
                res.isCorrect = (totalSlots > 0 && correctSlots == totalSlots);
                res.isPartial = (correctSlots > 0 && correctSlots < totalSlots);
                res.earnedScore = totalSlots > 0 ? Math.Round(res.maxScore * ((double)correctSlots / totalSlots), 2) : 0;
                return res;
            }

            if (q.type == "matching")
            {
                int totalPairs = q.subItems != null ? q.subItems.Count : 0;
                int correctPairs = 0;
                int answeredPairs = 0;
                List<string> stuParts = new List<string>();
                List<string> corParts = new List<string>();

                if (totalPairs > 0)
                {
                    foreach (SubItem sub in q.subItems)
                    {
                        string stuRaw = "";
                        if (input.subAnswers != null && input.subAnswers.ContainsKey(sub.key))
                            stuRaw = input.subAnswers[sub.key];
                        string stuNorm = (stuRaw ?? "").Trim();
                        string corNorm = (sub.rightText ?? sub.correctAnswer ?? "").Trim();
                        if (stuNorm.Length > 0) answeredPairs++;
                        bool ok = string.Equals(stuNorm, corNorm, StringComparison.OrdinalIgnoreCase) && stuNorm.Length > 0;
                        if (ok) correctPairs++;
                        res.subCorrectness[sub.key] = ok;
                        stuParts.Add(sub.text + " → " + (stuNorm.Length > 0 ? stuNorm : "—"));
                        corParts.Add(sub.text + " → " + corNorm);
                    }
                }

                res.isAnswered = answeredPairs > 0;
                res.studentAnswerSummary = string.Join("; ", stuParts.ToArray());
                res.correctAnswerSummary = string.Join("; ", corParts.ToArray());
                res.isCorrect = (totalPairs > 0 && correctPairs == totalPairs);
                res.isPartial = (correctPairs > 0 && correctPairs < totalPairs);
                res.earnedScore = totalPairs > 0 ? Math.Round(res.maxScore * ((double)correctPairs / totalPairs), 2) : 0;
                return res;
            }

            if (q.type == "ordering")
            {
                List<SubItem> expected = new List<SubItem>(q.subItems ?? new List<SubItem>());
                expected.Sort(delegate(SubItem a, SubItem b) { return a.orderIndex.CompareTo(b.orderIndex); });

                List<string> stuList = input.orderedItems ?? new List<string>();
                res.isAnswered = stuList.Count > 0;

                List<string> corTexts = new List<string>();
                foreach (SubItem s in expected) corTexts.Add(s.text);

                // Match by key or text
                bool allMatch = (expected.Count > 0 && stuList.Count == expected.Count);
                List<string> stuDisplay = new List<string>();
                for (int i = 0; i < stuList.Count; i++)
                {
                    string itemVal = stuList[i] ?? "";
                    string displayTxt = itemVal;
                    foreach (SubItem s in expected)
                    {
                        if (s.key == itemVal || s.text == itemVal) { displayTxt = s.text; break; }
                    }
                    stuDisplay.Add((i + 1) + ". " + displayTxt);
                    if (i < expected.Count)
                    {
                        if (expected[i].key != itemVal && expected[i].text != itemVal) allMatch = false;
                    }
                }
                List<string> corDisplay = new List<string>();
                for (int i = 0; i < expected.Count; i++) corDisplay.Add((i + 1) + ". " + expected[i].text);

                res.studentAnswerSummary = string.Join(" → ", stuDisplay.ToArray());
                res.correctAnswerSummary = string.Join(" → ", corDisplay.ToArray());
                res.isCorrect = res.isAnswered && allMatch;
                res.earnedScore = res.isCorrect ? res.maxScore : 0;
                return res;
            }

            if (q.type == "essay")
            {
                string stu = (input.answer ?? "").Trim();
                res.isAnswered = stu.Length > 0;
                res.studentAnswerSummary = stu;
                res.correctAnswerSummary = q.correctAnswer ?? "";
                res.isPendingManual = true; // Never auto-mark essay as right/wrong without rubric grading
                res.isCorrect = false;
                res.earnedScore = 0;
                return res;
            }

            // Special / generic
            string gStu = NormalizeShortAnswer(input.answer);
            string gCor = NormalizeShortAnswer(q.correctAnswer);
            res.isAnswered = gStu.Length > 0;
            res.studentAnswerSummary = (input.answer ?? "").Trim();
            res.correctAnswerSummary = q.correctAnswer ?? "";
            res.isCorrect = res.isAnswered && gCor.Length > 0 && gStu == gCor;
            res.earnedScore = res.isCorrect ? res.maxScore : 0;
            return res;
        }

        public static StudentAttempt GradeFullAttempt(ExamSet set, string studentName, string studentClass, string mode, int durationSeconds, Dictionary<string, StudentAnswerInput> answersByQid)
        {
            StudentAttempt att = new StudentAttempt();
            att.attemptId = Storage.NewId("att");
            att.setId = set.id;
            att.setTitle = set.title;
            att.studentName = string.IsNullOrWhiteSpace(studentName) ? "Học sinh" : studentName.Trim();
            att.studentClass = (studentClass ?? "").Trim();
            att.mode = mode == "exam" ? "exam" : "practice";
            att.submittedAt = DateTime.UtcNow.ToString("o");
            att.durationSeconds = durationSeconds;

            double autoEarned = 0;
            double autoMax = 0;

            if (set.questions != null)
            {
                att.totalQuestions = set.questions.Count;
                foreach (QuestionItem q in set.questions)
                {
                    StudentAnswerInput inp = null;
                    if (answersByQid != null) answersByQid.TryGetValue(q.id, out inp);
                    GradedQuestionResult qr = GradeSingle(q, inp);
                    att.results.Add(qr);

                    if (qr.isAnswered) att.answeredCount++;
                    else att.unansweredCount++;

                    if (qr.isPendingManual)
                    {
                        att.essayCount++;
                    }
                    else
                    {
                        autoEarned += qr.earnedScore;
                        autoMax += qr.maxScore;
                        if (qr.isCorrect) att.correctCount++;
                        else if (qr.isAnswered) att.wrongCount++;
                    }
                }
            }

            att.totalScore = Math.Round(autoEarned, 2);
            att.maxTotalScore = Math.Round(autoMax, 2);
            att.scoreOutOfTen = autoMax > 0 ? Math.Round((autoEarned / autoMax) * 10.0, 2) : 0;
            return att;
        }

        public static Dictionary<string, object> BuildSetStats(ExamSet set, List<StudentAttempt> attempts)
        {
            Dictionary<string, object> stats = new Dictionary<string, object>();
            stats["attemptCount"] = attempts.Count;
            double sumTen = 0;
            Dictionary<string, int> wrongCounts = new Dictionary<string, int>();
            Dictionary<string, int> seenCounts = new Dictionary<string, int>();

            foreach (StudentAttempt att in attempts)
            {
                sumTen += att.scoreOutOfTen;
                if (att.results == null) continue;
                foreach (GradedQuestionResult r in att.results)
                {
                    if (r.isPendingManual) continue;
                    int sc = 0;
                    seenCounts.TryGetValue(r.questionId, out sc);
                    seenCounts[r.questionId] = sc + 1;

                    if (!r.isCorrect && r.isAnswered)
                    {
                        int wc = 0;
                        wrongCounts.TryGetValue(r.questionId, out wc);
                        wrongCounts[r.questionId] = wc + 1;
                    }
                }
            }

            stats["averageScore"] = attempts.Count > 0 ? Math.Round(sumTen / attempts.Count, 2) : 0;

            List<Dictionary<string, object>> frequentWrong = new List<Dictionary<string, object>>();
            if (set.questions != null)
            {
                foreach (QuestionItem q in set.questions)
                {
                    int wc = 0;
                    wrongCounts.TryGetValue(q.id, out wc);
                    if (wc > 0)
                    {
                        int sc = 1;
                        seenCounts.TryGetValue(q.id, out sc);
                        Dictionary<string, object> item = new Dictionary<string, object>();
                        item["questionId"] = q.id;
                        item["code"] = q.code;
                        item["topic"] = q.topic;
                        item["prompt"] = q.prompt;
                        item["wrongCount"] = wc;
                        item["attemptCount"] = sc;
                        item["wrongRatePercent"] = Math.Round((double)wc * 100.0 / Math.Max(1, sc), 1);
                        frequentWrong.Add(item);
                    }
                }
            }
            frequentWrong.Sort(delegate(Dictionary<string, object> a, Dictionary<string, object> b)
            {
                return Convert.ToInt32(b["wrongCount"]).CompareTo(Convert.ToInt32(a["wrongCount"]));
            });
            stats["frequentWrongQuestions"] = frequentWrong;
            return stats;
        }

        private static string NormalizeTf(string val)
        {
            string n = XlsxEngine.NormalizeText(val);
            if (n == "dung" || n == "d" || n == "true" || n == "t" || n == "1") return "Đúng";
            if (n == "sai" || n == "s" || n == "false" || n == "f" || n == "0") return "Sai";
            return "";
        }

        private static string NormalizeShortAnswer(string val)
        {
            if (string.IsNullOrWhiteSpace(val)) return "";
            string s = val.Trim().ToLowerInvariant();
            s = Regex.Replace(s, @"\s+", " ");
            // Normalize numeric comma vs dot if purely numeric (e.g., 25,0 -> 25.0)
            if (Regex.IsMatch(s, @"^-?\d+[.,]\d+$"))
            {
                double num;
                if (double.TryParse(s.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out num))
                {
                    return num.ToString("G", CultureInfo.InvariantCulture);
                }
            }
            return s;
        }
    }
}
