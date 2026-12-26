using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace ExamPlatform
{
    public static class PdfTextExtractor
    {
        public static ParsedOutlineDocument Parse(string filePath, string uploadId, string originalName, string clientExtractedText)
        {
            ParsedOutlineDocument doc = new ParsedOutlineDocument();
            doc.uploadId = uploadId;
            doc.fileName = originalName;
            doc.fileType = "pdf";

            // Save raw PDF bytes copy for Gemini multimodal native PDF analysis
            byte[] pdfBytes = File.ReadAllBytes(filePath);
            string b64Path = Path.Combine(Storage.UploadsDir, uploadId + "_pdf.b64");
            File.WriteAllText(b64Path, Convert.ToBase64String(pdfBytes), Encoding.ASCII);
            doc.pdfBase64Path = b64Path;

            if (!string.IsNullOrWhiteSpace(clientExtractedText))
            {
                doc.rawText = clientExtractedText.Trim();
            }
            else
            {
                doc.rawText = ExtractTextFromPdfBytes(pdfBytes);
            }

            if (string.IsNullOrWhiteSpace(doc.rawText))
            {
                doc.warnings.Add("File PDF có thể là bản quét ảnh hoặc dùng phông nén đặc biệt. Khi dùng Google Gemini AI, hệ thống sẽ gửi trực tiếp tệp PDF gốc để AI đọc chính xác.");
                doc.rawText = "[PDF_BINARY_ATTACHED: " + originalName + "]";
            }

            doc.charCount = doc.rawText.Length;
            DocxParser.DetectOutlineHeaderMetadata(doc);
            return doc;
        }

        public static string ExtractTextFromPdfBytes(byte[] data)
        {
            try
            {
                string rawAscii = Encoding.GetEncoding("ISO-8859-1").GetString(data);
                StringBuilder sb = new StringBuilder();

                // Extract ToUnicode CMap mappings if present
                Dictionary<int, string> cmap = new Dictionary<int, string>();

                MatchCollection streamMatches = Regex.Matches(rawAscii, @"stream\r?\n(.*?)\r?\nendstream", RegexOptions.Singleline);
                foreach (Match m in streamMatches)
                {
                    int startIdx = m.Groups[1].Index;
                    int len = m.Groups[1].Length;
                    if (len <= 0 || startIdx + len > data.Length) continue;

                    byte[] slice = new byte[len];
                    Buffer.BlockCopy(data, startIdx, slice, 0, len);

                    // Try decompressing FlateDecode (zlib header 0x78)
                    string streamText = TryInflate(slice);
                    if (streamText == null)
                    {
                        streamText = Encoding.GetEncoding("ISO-8859-1").GetString(slice);
                    }

                    if (streamText.Contains("beginbfchar") || streamText.Contains("beginbfrange"))
                    {
                        ParseCMap(streamText, cmap);
                    }
                }

                // Second pass: extract text blocks BT ... ET
                foreach (Match m in streamMatches)
                {
                    int startIdx = m.Groups[1].Index;
                    int len = m.Groups[1].Length;
                    if (len <= 0 || startIdx + len > data.Length) continue;

                    byte[] slice = new byte[len];
                    Buffer.BlockCopy(data, startIdx, slice, 0, len);
                    string streamText = TryInflate(slice);
                    if (streamText == null)
                        streamText = Encoding.GetEncoding("ISO-8859-1").GetString(slice);

                    if (streamText.Contains("BT") && (streamText.Contains("Tj") || streamText.Contains("TJ")))
                    {
                        ExtractTextOperators(streamText, cmap, sb);
                    }
                }

                return Regex.Replace(sb.ToString(), @"[ \t]+", " ").Trim();
            }
            catch
            {
                return "";
            }
        }

        private static string TryInflate(byte[] compressed)
        {
            if (compressed.Length < 4) return null;
            // zlib header usually starts with 0x78
            if (compressed[0] == 0x78)
            {
                try
                {
                    using (MemoryStream ms = new MemoryStream(compressed, 2, compressed.Length - 2))
                    using (DeflateStream ds = new DeflateStream(ms, CompressionMode.Decompress))
                    using (MemoryStream outMs = new MemoryStream())
                    {
                        ds.CopyTo(outMs);
                        return Encoding.GetEncoding("ISO-8859-1").GetString(outMs.ToArray());
                    }
                }
                catch { }
            }
            return null;
        }

        private static void ParseCMap(string text, Dictionary<int, string> cmap)
        {
            MatchCollection bfchars = Regex.Matches(text, @"beginbfchar(.*?)endbfchar", RegexOptions.Singleline);
            foreach (Match m in bfchars)
            {
                MatchCollection pairs = Regex.Matches(m.Groups[1].Value, @"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>");
                foreach (Match p in pairs)
                {
                    int src;
                    if (int.TryParse(p.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out src))
                    {
                        cmap[src] = DecodeUtf16Hex(p.Groups[2].Value);
                    }
                }
            }
        }

        private static string DecodeUtf16Hex(string hex)
        {
            if (hex.Length % 4 == 0 && hex.Length >= 4)
            {
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < hex.Length; i += 4)
                {
                    int code;
                    if (int.TryParse(hex.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                    {
                        sb.Append((char)code);
                    }
                }
                return sb.ToString();
            }
            int c;
            if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out c))
                return ((char)c).ToString();
            return "";
        }

        private static void ExtractTextOperators(string streamText, Dictionary<int, string> cmap, StringBuilder sb)
        {
            MatchCollection btBlocks = Regex.Matches(streamText, @"BT(.*?)ET", RegexOptions.Singleline);
            foreach (Match bt in btBlocks)
            {
                string block = bt.Groups[1].Value;
                MatchCollection tokens = Regex.Matches(block, @"\(([^()\\]*(?:\\.[^()\\]*)*)\)\s*Tj|\[(.*?)\]\s*TJ|<([0-9A-Fa-f]+)>\s*Tj", RegexOptions.Singleline);
                foreach (Match tk in tokens)
                {
                    if (tk.Groups[1].Success)
                    {
                        sb.Append(UnescapePdfStr(tk.Groups[1].Value));
                    }
                    else if (tk.Groups[2].Success)
                    {
                        MatchCollection parts = Regex.Matches(tk.Groups[2].Value, @"\(([^()\\]*(?:\\.[^()\\]*)*)\)|<([0-9A-Fa-f]+)>");
                        foreach (Match p in parts)
                        {
                            if (p.Groups[1].Success) sb.Append(UnescapePdfStr(p.Groups[1].Value));
                            else if (p.Groups[2].Success) sb.Append(DecodeHexTokens(p.Groups[2].Value, cmap));
                        }
                    }
                    else if (tk.Groups[3].Success)
                    {
                        sb.Append(DecodeHexTokens(tk.Groups[3].Value, cmap));
                    }
                }
                sb.AppendLine();
            }
        }

        private static string DecodeHexTokens(string hex, Dictionary<int, string> cmap)
        {
            if (cmap.Count == 0) return "";
            StringBuilder sb = new StringBuilder();
            int step = hex.Length >= 4 ? 4 : 2;
            for (int i = 0; i + step <= hex.Length; i += step)
            {
                int code;
                if (int.TryParse(hex.Substring(i, step), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                {
                    string mapped;
                    if (cmap.TryGetValue(code, out mapped)) sb.Append(mapped);
                }
            }
            return sb.ToString();
        }

        private static string UnescapePdfStr(string s)
        {
            return s.Replace("\\n", "\n").Replace("\\r", "\r").Replace("\\t", "\t")
                    .Replace("\\(", "(").Replace("\\)", ")").Replace("\\\\", "\\");
        }
    }
}
