using System;
using System.Collections.Generic;

namespace ExamPlatform
{
    public class MediaItem
    {
        public string id { get; set; }
        public string url { get; set; }
        public string originalName { get; set; }
        public string caption { get; set; }
    }

    public class OptionItem
    {
        public string key { get; set; }
        public string text { get; set; }
    }

    public class SubItem
    {
        public string key { get; set; }          // e.g. "a", "b", "c", "d" or "1", "2"
        public string text { get; set; }         // statement text, left text, ordering item text
        public string rightText { get; set; }    // for matching: right side answer
        public int orderIndex { get; set; }      // for ordering: correct position (1-based)
        public string correctAnswer { get; set; }// "Đúng"/"Sai", blank answer, etc.
        public List<string> equivalents { get; set; }

        public SubItem()
        {
            equivalents = new List<string>();
        }
    }

    public class QuestionItem
    {
        public string id { get; set; }
        public string code { get; set; }           // e.g. "Q001" or "Câu 1"
        public int order { get; set; }
        public string topic { get; set; }
        public string type { get; set; }           // mcq_single, mcq_multi, true_false, short_answer, fill_blank, ordering, matching, essay, special
        public string rawTypeLabel { get; set; }
        public string sharedContext { get; set; }
        public string prompt { get; set; }
        public List<MediaItem> media { get; set; }
        public List<OptionItem> options { get; set; }
        public List<SubItem> subItems { get; set; }
        public string correctAnswer { get; set; }
        public List<string> acceptableAnswers { get; set; }
        public string explanation { get; set; }
        public string keyPoints { get; set; }
        public double maxScore { get; set; }

        // AI & Reconciliation metadata
        public bool aiDetected { get; set; }
        public double aiConfidence { get; set; }
        public string aiNote { get; set; }
        public bool excelMatched { get; set; }
        public string excelFoundAnswer { get; set; }
        public string excelSheet { get; set; }
        public int excelRow { get; set; }
        public string matchStatus { get; set; }    // matched, missing_answer, format_error, duplicate_code, conflict, needs_review, unsupported
        public string statusDetail { get; set; }
        public bool teacherConfirmed { get; set; }

        public QuestionItem()
        {
            media = new List<MediaItem>();
            options = new List<OptionItem>();
            subItems = new List<SubItem>();
            acceptableAnswers = new List<string>();
            maxScore = 1.0;
            aiConfidence = 1.0;
            matchStatus = "missing_answer";
        }
    }

    public class ExamSettings
    {
        public bool allowPractice { get; set; }
        public bool allowExam { get; set; }
        public bool shuffleQuestions { get; set; }
        public bool shuffleOptions { get; set; }
        public bool showExplanationInPractice { get; set; }
        public bool showAnswerAfterSubmitInExam { get; set; }
        public int passingScorePercent { get; set; }

        public ExamSettings()
        {
            allowPractice = true;
            allowExam = true;
            shuffleQuestions = false;
            shuffleOptions = false;
            showExplanationInPractice = true;
            showAnswerAfterSubmitInExam = true;
            passingScorePercent = 50;
        }
    }

    public class QualitySummary
    {
        public int totalQuestions { get; set; }
        public int mcqCount { get; set; }
        public int trueFalseCount { get; set; }
        public int shortAnswerCount { get; set; }
        public int fillBlankCount { get; set; }
        public int matchingCount { get; set; }
        public int orderingCount { get; set; }
        public int essayCount { get; set; }
        public int otherCount { get; set; }
        public int matchedCount { get; set; }
        public int missingAnswerCount { get; set; }
        public int needsReviewCount { get; set; }
        public int duplicateCount { get; set; }
        public int conflictCount { get; set; }
        public int confirmedCount { get; set; }
        public bool readyToPublish { get; set; }
    }

    public class ExamSet
    {
        public string id { get; set; }
        public string title { get; set; }
        public string subject { get; set; }
        public string grade { get; set; }
        public string description { get; set; }
        public List<string> topics { get; set; }
        public string status { get; set; } // "draft" or "published"
        public string createdAt { get; set; }
        public string updatedAt { get; set; }
        public string publishedAt { get; set; }
        public string sourceOutlineName { get; set; }
        public string sourceExcelName { get; set; }
        public string outlineUploadId { get; set; }
        public string excelUploadId { get; set; }
        public string analysisMethod { get; set; } // "ai", "structural", "hybrid"
        public string analysisModel { get; set; }
        public ExamSettings settings { get; set; }
        public List<QuestionItem> questions { get; set; }
        public QualitySummary qualitySummary { get; set; }
        public ExcelWorkbookData excelData { get; set; }

        public ExamSet()
        {
            topics = new List<string>();
            settings = new ExamSettings();
            questions = new List<QuestionItem>();
            qualitySummary = new QualitySummary();
            status = "draft";
        }
    }

    public class ExcelSheetData
    {
        public string name { get; set; }
        public string detectedRole { get; set; } // instructions, mcq, true_false, short_answer, fill_blank, matching, ordering, essay, generic
        public int headerRowIndex { get; set; }  // 0-based row index in rows
        public List<string> headers { get; set; }
        public List<List<string>> rows { get; set; }
        public Dictionary<string, int> columnMap { get; set; } // logical col -> column index

        public ExcelSheetData()
        {
            headers = new List<string>();
            rows = new List<List<string>>();
            columnMap = new Dictionary<string, int>();
        }
    }

    public class ExcelWorkbookData
    {
        public string fileName { get; set; }
        public List<ExcelSheetData> sheets { get; set; }
        public List<string> warnings { get; set; }

        public ExcelWorkbookData()
        {
            sheets = new List<ExcelSheetData>();
            warnings = new List<string>();
        }
    }

    public class ParsedOutlineDocument
    {
        public string uploadId { get; set; }
        public string fileName { get; set; }
        public string fileType { get; set; }
        public string rawText { get; set; }
        public int charCount { get; set; }
        public List<MediaItem> extractedMedia { get; set; }
        public string pdfBase64Path { get; set; }
        public string detectedTitle { get; set; }
        public string detectedSubject { get; set; }
        public string detectedGrade { get; set; }
        public List<string> warnings { get; set; }

        public ParsedOutlineDocument()
        {
            extractedMedia = new List<MediaItem>();
            warnings = new List<string>();
        }
    }

    public class AiConfig
    {
        public string provider { get; set; } // "gemini", "openai", "anthropic", "custom"
        public string model { get; set; }
        public string apiKey { get; set; }
        public string baseUrl { get; set; }
        public int chunkSize { get; set; }
        public string teacherPin { get; set; }

        public AiConfig()
        {
            provider = "gemini";
            model = "gemini-2.5-flash";
            apiKey = "";
            baseUrl = "";
            chunkSize = 12000;
            teacherPin = "giaovien2026";
        }
    }

    public class AnalysisJob
    {
        public string jobId { get; set; }
        public string setId { get; set; }
        public string status { get; set; } // "running", "completed", "partial", "failed"
        public string message { get; set; }
        public int totalChunks { get; set; }
        public int completedChunks { get; set; }
        public int questionsFound { get; set; }
        public string method { get; set; }
        public string modelUsed { get; set; }
        public List<string> errors { get; set; }
        public List<string> pendingChunkTexts { get; set; }
        public string sharedHeaderContext { get; set; }

        public AnalysisJob()
        {
            errors = new List<string>();
            pendingChunkTexts = new List<string>();
        }
    }

    public class StudentAnswerInput
    {
        public string questionId { get; set; }
        public string answer { get; set; }
        public List<string> multiAnswers { get; set; }
        public Dictionary<string, string> subAnswers { get; set; } // key -> answer (for true_false, fill_blank, matching)
        public List<string> orderedItems { get; set; }            // for ordering

        public StudentAnswerInput()
        {
            multiAnswers = new List<string>();
            subAnswers = new Dictionary<string, string>();
            orderedItems = new List<string>();
        }
    }

    public class GradedQuestionResult
    {
        public string questionId { get; set; }
        public string code { get; set; }
        public string type { get; set; }
        public string topic { get; set; }
        public bool isAnswered { get; set; }
        public bool isCorrect { get; set; }
        public bool isPartial { get; set; }
        public bool isPendingManual { get; set; }
        public double earnedScore { get; set; }
        public double maxScore { get; set; }
        public string studentAnswerSummary { get; set; }
        public string correctAnswerSummary { get; set; }
        public string explanation { get; set; }
        public string keyPoints { get; set; }
        public Dictionary<string, bool> subCorrectness { get; set; }

        public GradedQuestionResult()
        {
            subCorrectness = new Dictionary<string, bool>();
        }
    }

    public class StudentAttempt
    {
        public string attemptId { get; set; }
        public string setId { get; set; }
        public string setTitle { get; set; }
        public string studentName { get; set; }
        public string studentClass { get; set; }
        public string mode { get; set; } // "practice" or "exam"
        public string submittedAt { get; set; }
        public int durationSeconds { get; set; }
        public int totalQuestions { get; set; }
        public int answeredCount { get; set; }
        public int correctCount { get; set; }
        public int wrongCount { get; set; }
        public int unansweredCount { get; set; }
        public int essayCount { get; set; }
        public double totalScore { get; set; }
        public double maxTotalScore { get; set; }
        public double scoreOutOfTen { get; set; }
        public List<GradedQuestionResult> results { get; set; }

        public StudentAttempt()
        {
            results = new List<GradedQuestionResult>();
        }
    }
}
