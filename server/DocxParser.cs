using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace ExamPlatform
{
    public static class DocxParser
    {
        private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
        private static readonly XNamespace M = "http://schemas.openxmlformats.org/officeDocument/2006/math";
        private static readonly XNamespace V = "urn:schemas-microsoft-com:vml";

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

        public static ParsedOutlineDocument Parse(string filePath, string uploadId, string originalName)
        {
            ParsedOutlineDocument doc = new ParsedOutlineDocument();
            doc.uploadId = uploadId;
            doc.fileName = originalName;
            doc.fileType = "docx";

            string mediaOutDir = Path.Combine(Storage.MediaDir, uploadId);
            Directory.CreateDirectory(mediaOutDir);

            using (ZipArchive zip = ZipFile.OpenRead(filePath))
            {
                // 1. Read relationships (rId -> target path)
                Dictionary<string, string> rels = new Dictionary<string, string>();
                ZipArchiveEntry relsEntry = GetEntryNorm(zip, "word/_rels/document.xml.rels");
                if (relsEntry != null)
                {
                    using (Stream s = relsEntry.Open())
                    {
                        XDocument rdoc = XDocument.Load(s);
                        foreach (XElement rel in rdoc.Descendants())
                        {
                            if (rel.Name.LocalName == "Relationship")
                            {
                                string id = (string)rel.Attribute("Id");
                                string target = (string)rel.Attribute("Target");
                                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(target))
                                {
                                    rels[id] = target;
                                }
                            }
                        }
                    }
                }

                // 2. Extract media files
                Dictionary<string, MediaItem> mediaByTarget = new Dictionary<string, MediaItem>();
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    string normEntryName = entry.FullName.Replace('\\', '/');
                    if (normEntryName.StartsWith("word/media/", StringComparison.OrdinalIgnoreCase) && entry.Length > 0)
                    {
                        string fileName = Path.GetFileName(normEntryName);
                        string safeName = Storage.SafeFileName(fileName);
                        string destPath = Path.Combine(mediaOutDir, safeName);
                        using (Stream es = entry.Open())
                        using (FileStream fs = File.Create(destPath))
                        {
                            es.CopyTo(fs);
                        }
                        MediaItem mi = new MediaItem();
                        mi.id = uploadId + "_" + safeName;
                        mi.originalName = fileName;
                        mi.url = "/api/media/" + uploadId + "/" + Uri.EscapeDataString(safeName);
                        doc.extractedMedia.Add(mi);

                        string relTarget = "media/" + fileName;
                        mediaByTarget[relTarget.ToLowerInvariant()] = mi;
                        mediaByTarget[normEntryName.ToLowerInvariant()] = mi;
                    }
                }

                // 3. Read numbering definitions for ordered/lettered lists
                Dictionary<string, string> numFormats = ReadNumberingFormats(zip);
                Dictionary<string, int> numCounters = new Dictionary<string, int>();

                // 4. Read word/document.xml
                ZipArchiveEntry docEntry = GetEntryNorm(zip, "word/document.xml");
                if (docEntry == null)
                {
                    doc.warnings.Add("Không tìm thấy word/document.xml trong tệp .docx.");
                    return doc;
                }

                XDocument xdoc;
                using (Stream ds = docEntry.Open())
                {
                    xdoc = XDocument.Load(ds);
                }

                XElement body = xdoc.Root != null ? xdoc.Root.Element(W + "body") : null;
                if (body == null)
                {
                    doc.warnings.Add("Tệp .docx không có nội dung body.");
                    return doc;
                }

                StringBuilder sb = new StringBuilder();
                foreach (XElement child in body.Elements())
                {
                    string local = child.Name.LocalName;
                    if (local == "p")
                    {
                        string line = ExtractParagraph(child, rels, mediaByTarget, numFormats, numCounters);
                        if (line.Length > 0) sb.AppendLine(line);
                    }
                    else if (local == "tbl")
                    {
                        sb.AppendLine("[BẢNG]");
                        foreach (XElement tr in child.Elements(W + "tr"))
                        {
                            List<string> cellTexts = new List<string>();
                            foreach (XElement tc in tr.Elements(W + "tc"))
                            {
                                List<string> pTexts = new List<string>();
                                foreach (XElement tp in tc.Elements(W + "p"))
                                {
                                    string pt = ExtractParagraph(tp, rels, mediaByTarget, numFormats, numCounters);
                                    if (pt.Length > 0) pTexts.Add(pt);
                                }
                                cellTexts.Add(string.Join(" / ", pTexts.ToArray()));
                            }
                            sb.AppendLine("| " + string.Join(" | ", cellTexts.ToArray()) + " |");
                        }
                        sb.AppendLine("[/BẢNG]");
                    }
                }

                doc.rawText = sb.ToString();
                doc.charCount = doc.rawText.Length;
                DetectOutlineHeaderMetadata(doc);
            }

            return doc;
        }

        private static Dictionary<string, string> ReadNumberingFormats(ZipArchive zip)
        {
            Dictionary<string, string> result = new Dictionary<string, string>();
            ZipArchiveEntry entry = GetEntryNorm(zip, "word/numbering.xml");
            if (entry == null) return result;

            try
            {
                XDocument ndoc;
                using (Stream s = entry.Open()) ndoc = XDocument.Load(s);

                Dictionary<string, string> absFmt = new Dictionary<string, string>();
                foreach (XElement abs in ndoc.Descendants(W + "abstractNum"))
                {
                    string absId = (string)abs.Attribute(W + "abstractNumId");
                    foreach (XElement lvl in abs.Elements(W + "lvl"))
                    {
                        string ilvl = (string)lvl.Attribute(W + "ilvl") ?? "0";
                        XElement numFmt = lvl.Element(W + "numFmt");
                        string fmtVal = numFmt != null ? (string)numFmt.Attribute(W + "val") : "decimal";
                        absFmt[absId + ":" + ilvl] = fmtVal ?? "decimal";
                    }
                }

                foreach (XElement num in ndoc.Descendants(W + "num"))
                {
                    string numId = (string)num.Attribute(W + "numId");
                    XElement absRef = num.Element(W + "abstractNumId");
                    string absId = absRef != null ? (string)absRef.Attribute(W + "val") : "";
                    foreach (KeyValuePair<string, string> kv in absFmt)
                    {
                        if (kv.Key.StartsWith(absId + ":"))
                        {
                            string ilvl = kv.Key.Substring(absId.Length + 1);
                            result[numId + ":" + ilvl] = kv.Value;
                        }
                    }
                }
            }
            catch { }
            return result;
        }

        private static string ExtractParagraph(
            XElement p,
            Dictionary<string, string> rels,
            Dictionary<string, MediaItem> mediaByTarget,
            Dictionary<string, string> numFormats,
            Dictionary<string, int> numCounters)
        {
            StringBuilder sb = new StringBuilder();

            // Check list numbering
            XElement pPr = p.Element(W + "pPr");
            if (pPr != null)
            {
                XElement numPr = pPr.Element(W + "numPr");
                if (numPr != null)
                {
                    XElement numIdEl = numPr.Element(W + "numId");
                    XElement ilvlEl = numPr.Element(W + "ilvl");
                    string numId = numIdEl != null ? (string)numIdEl.Attribute(W + "val") : null;
                    string ilvl = ilvlEl != null ? ((string)ilvlEl.Attribute(W + "val") ?? "0") : "0";
                    if (!string.IsNullOrEmpty(numId) && numId != "0")
                    {
                        string key = numId + ":" + ilvl;
                        int count = 0;
                        numCounters.TryGetValue(key, out count);
                        count++;
                        numCounters[key] = count;

                        string fmt = "decimal";
                        numFormats.TryGetValue(key, out fmt);
                        if (fmt == "upperLetter") sb.Append(((char)('A' + ((count - 1) % 26))) + ". ");
                        else if (fmt == "lowerLetter") sb.Append(((char)('a' + ((count - 1) % 26))) + ") ");
                        else if (fmt == "decimal") sb.Append(count + ". ");
                        else if (fmt == "bullet") sb.Append("- ");
                    }
                }
            }

            foreach (XElement el in p.Elements())
            {
                string ln = el.Name.LocalName;
                if (ln == "r")
                {
                    sb.Append(ExtractRun(el, rels, mediaByTarget));
                }
                else if (ln == "hyperlink")
                {
                    foreach (XElement hr in el.Elements(W + "r"))
                    {
                        sb.Append(ExtractRun(hr, rels, mediaByTarget));
                    }
                }
                else if (ln == "oMath" || ln == "oMathPara")
                {
                    string math = ExtractOmmlMath(el);
                    if (math.Length > 0) sb.Append(math);
                }
            }

            return sb.ToString().Trim();
        }

        private static string ExtractRun(
            XElement r,
            Dictionary<string, string> rels,
            Dictionary<string, MediaItem> mediaByTarget)
        {
            StringBuilder sb = new StringBuilder();
            string vertAlign = "";
            XElement rPr = r.Element(W + "rPr");
            if (rPr != null)
            {
                XElement va = rPr.Element(W + "vertAlign");
                if (va != null) vertAlign = (string)va.Attribute(W + "val") ?? "";
            }

            foreach (XElement child in r.Elements())
            {
                string ln = child.Name.LocalName;
                if (ln == "t")
                {
                    string txt = child.Value;
                    if (vertAlign == "superscript") txt = ToSuperscript(txt);
                    else if (vertAlign == "subscript") txt = ToSubscript(txt);
                    sb.Append(txt);
                }
                else if (ln == "tab")
                {
                    sb.Append(" ");
                }
                else if (ln == "br")
                {
                    sb.Append("\n");
                }
                else if (ln == "drawing" || ln == "pict")
                {
                    // Find blip embed or imagedata r:id
                    foreach (XElement desc in child.Descendants())
                    {
                        string rId = null;
                        if (desc.Name == A + "blip") rId = (string)desc.Attribute(R + "embed");
                        else if (desc.Name == V + "imagedata") rId = (string)desc.Attribute(R + "id");

                        if (!string.IsNullOrEmpty(rId))
                        {
                            string target;
                            if (rels.TryGetValue(rId, out target))
                            {
                                string norm = target.TrimStart('/').ToLowerInvariant();
                                MediaItem mi;
                                if (mediaByTarget.TryGetValue(norm, out mi))
                                {
                                    sb.Append(" [[IMAGE:" + mi.url + "|" + mi.originalName + "]] ");
                                }
                            }
                        }
                    }
                }
            }
            return sb.ToString();
        }

        private static string ExtractOmmlMath(XElement el)
        {
            StringBuilder sb = new StringBuilder();
            foreach (XNode node in el.Nodes())
            {
                XElement ce = node as XElement;
                if (ce == null) continue;
                string ln = ce.Name.LocalName;
                if (ln == "t")
                {
                    sb.Append(ce.Value);
                }
                else if (ln == "f") // fraction
                {
                    XElement num = ce.Element(M + "num");
                    XElement den = ce.Element(M + "den");
                    string nStr = num != null ? ExtractOmmlMath(num) : "";
                    string dStr = den != null ? ExtractOmmlMath(den) : "";
                    sb.Append("(" + nStr + "/" + dStr + ")");
                }
                else if (ln == "sSup") // superscript
                {
                    XElement eEl = ce.Element(M + "e");
                    XElement supEl = ce.Element(M + "sup");
                    string bStr = eEl != null ? ExtractOmmlMath(eEl) : "";
                    string sStr = supEl != null ? ExtractOmmlMath(supEl) : "";
                    sb.Append(bStr + ToSuperscript(sStr));
                }
                else if (ln == "sSub") // subscript
                {
                    XElement eEl = ce.Element(M + "e");
                    XElement subEl = ce.Element(M + "sub");
                    string bStr = eEl != null ? ExtractOmmlMath(eEl) : "";
                    string sStr = subEl != null ? ExtractOmmlMath(subEl) : "";
                    sb.Append(bStr + ToSubscript(sStr));
                }
                else if (ln == "rad") // radical
                {
                    XElement deg = ce.Element(M + "deg");
                    XElement eEl = ce.Element(M + "e");
                    string dStr = deg != null ? ExtractOmmlMath(deg).Trim() : "";
                    string eStr = eEl != null ? ExtractOmmlMath(eEl) : "";
                    if (dStr.Length > 0) sb.Append(ToSuperscript(dStr) + "√(" + eStr + ")");
                    else sb.Append("√(" + eStr + ")");
                }
                else
                {
                    sb.Append(ExtractOmmlMath(ce));
                }
            }
            return sb.ToString();
        }

        private static string ToSuperscript(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            StringBuilder sb = new StringBuilder();
            foreach (char c in s)
            {
                switch (c)
                {
                    case '0': sb.Append('⁰'); break;
                    case '1': sb.Append('¹'); break;
                    case '2': sb.Append('²'); break;
                    case '3': sb.Append('³'); break;
                    case '4': sb.Append('⁴'); break;
                    case '5': sb.Append('⁵'); break;
                    case '6': sb.Append('⁶'); break;
                    case '7': sb.Append('⁷'); break;
                    case '8': sb.Append('⁸'); break;
                    case '9': sb.Append('⁹'); break;
                    case '+': sb.Append('⁺'); break;
                    case '-': sb.Append('⁻'); break;
                    case 'n': sb.Append('ⁿ'); break;
                    default: return "^(" + s + ")";
                }
            }
            return sb.ToString();
        }

        private static string ToSubscript(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            StringBuilder sb = new StringBuilder();
            foreach (char c in s)
            {
                switch (c)
                {
                    case '0': sb.Append('₀'); break;
                    case '1': sb.Append('₁'); break;
                    case '2': sb.Append('₂'); break;
                    case '3': sb.Append('₃'); break;
                    case '4': sb.Append('₄'); break;
                    case '5': sb.Append('₅'); break;
                    case '6': sb.Append('₆'); break;
                    case '7': sb.Append('₇'); break;
                    case '8': sb.Append('₈'); break;
                    case '9': sb.Append('₉'); break;
                    case '+': sb.Append('₊'); break;
                    case '-': sb.Append('₋'); break;
                    default: return "_" + s;
                }
            }
            return sb.ToString();
        }

        public static void DetectOutlineHeaderMetadata(ParsedOutlineDocument doc)
        {
            if (string.IsNullOrEmpty(doc.rawText)) return;
            string[] lines = doc.rawText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            int limit = Math.Min(20, lines.Length);
            for (int i = 0; i < limit; i++)
            {
                string line = lines[i].Trim();
                string lower = line.ToLowerInvariant();
                if (string.IsNullOrEmpty(doc.detectedTitle) && (lower.Contains("đề cương") || lower.Contains("ôn tập") || lower.Contains("bài tập")))
                {
                    doc.detectedTitle = line;
                }
                if (string.IsNullOrEmpty(doc.detectedSubject))
                {
                    if (lower.Contains("môn:") || lower.Contains("môn "))
                    {
                        int idx = lower.IndexOf("môn");
                        doc.detectedSubject = line.Substring(idx).Replace("Môn:", "").Replace("môn:", "").Replace("MÔN:", "").Trim();
                    }
                    else
                    {
                        string[] subjects = new[] { "Toán", "Vật lí", "Vật lý", "Hóa học", "Sinh học", "Ngữ văn", "Lịch sử", "Địa lí", "Địa lý", "Tiếng Anh", "Tin học", "Công nghệ", "GDCD", "Kinh tế và Pháp luật", "Khoa học tự nhiên" };
                        foreach (string subj in subjects)
                        {
                            if (lower.Contains(subj.ToLowerInvariant()))
                            {
                                doc.detectedSubject = subj;
                                break;
                            }
                        }
                    }
                }
                if (string.IsNullOrEmpty(doc.detectedGrade))
                {
                    for (int g = 12; g >= 1; g--)
                    {
                        if (lower.Contains("lớp " + g) || lower.Contains("khối " + g) || lower.Contains(" " + g + " ") || lower.EndsWith(" " + g))
                        {
                            doc.detectedGrade = "Lớp " + g;
                            break;
                        }
                    }
                }
            }
            if (string.IsNullOrEmpty(doc.detectedTitle))
            {
                doc.detectedTitle = Path.GetFileNameWithoutExtension(doc.fileName);
            }
        }
    }
}
