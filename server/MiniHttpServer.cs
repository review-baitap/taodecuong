using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ExamPlatform
{
    public class MiniHttpRequest
    {
        public string HttpMethod;
        public string RawUrl;
        public string AbsolutePath;
        public NameValueCollection QueryString = new NameValueCollection();
        public NameValueCollection Headers = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
        public string ContentType;
        public long ContentLength64;
        public byte[] BodyBytes = new byte[0];
    }

    public class MiniHttpResponse
    {
        public int StatusCode = 200;
        public string ContentType = "application/octet-stream";
        public Dictionary<string, string> ExtraHeaders = new Dictionary<string, string>();
        private readonly NetworkStream _stream;
        private bool _sent;

        public MiniHttpResponse(NetworkStream stream)
        {
            _stream = stream;
        }

        public void AddHeader(string name, string val)
        {
            ExtraHeaders[name] = val;
        }

        public void SendBytes(byte[] data)
        {
            if (_sent) return;
            _sent = true;
            if (data == null) data = new byte[0];

            StringBuilder sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(StatusCode).Append(" ").Append(StatusReason(StatusCode)).Append("\r\n");
            sb.Append("Content-Type: ").Append(ContentType ?? "application/octet-stream").Append("\r\n");
            sb.Append("Content-Length: ").Append(data.Length).Append("\r\n");
            sb.Append("Connection: close\r\n");
            foreach (KeyValuePair<string, string> kv in ExtraHeaders)
            {
                sb.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
            }
            sb.Append("\r\n");

            byte[] hdr = Encoding.ASCII.GetBytes(sb.ToString());
            _stream.Write(hdr, 0, hdr.Length);
            if (data.Length > 0) _stream.Write(data, 0, data.Length);
            _stream.Flush();
        }

        public void CloseEmpty()
        {
            SendBytes(new byte[0]);
        }

        private static string StatusReason(int code)
        {
            switch (code)
            {
                case 200: return "OK";
                case 204: return "No Content";
                case 400: return "Bad Request";
                case 401: return "Unauthorized";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 500: return "Internal Server Error";
                default: return "OK";
            }
        }
    }

    public static class MiniHttpParser
    {
        public static MiniHttpRequest ReadRequest(NetworkStream stream)
        {
            // Read headers up to \r\n\r\n
            MemoryStream hdrBuf = new MemoryStream();
            byte[] one = new byte[1];
            int match = 0;
            while (true)
            {
                int n = stream.Read(one, 0, 1);
                if (n <= 0)
                {
                    if (hdrBuf.Length == 0) return null;
                    break;
                }
                hdrBuf.WriteByte(one[0]);
                if (hdrBuf.Length > 65536) throw new Exception("Header quá lớn.");

                byte b = one[0];
                if ((match == 0 && b == 13) || (match == 1 && b == 10) || (match == 2 && b == 13) || (match == 3 && b == 10))
                {
                    match++;
                    if (match == 4) break;
                }
                else
                {
                    match = (b == 13) ? 1 : 0;
                }
            }

            string hdrText = Encoding.ASCII.GetString(hdrBuf.ToArray());
            string[] lines = hdrText.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return null;

            string[] reqLine = lines[0].Split(' ');
            if (reqLine.Length < 2) return null;

            MiniHttpRequest req = new MiniHttpRequest();
            req.HttpMethod = reqLine[0].ToUpperInvariant();
            req.RawUrl = reqLine[1];

            int qIdx = req.RawUrl.IndexOf('?');
            if (qIdx >= 0)
            {
                req.AbsolutePath = Uri.UnescapeDataString(req.RawUrl.Substring(0, qIdx));
                string qs = req.RawUrl.Substring(qIdx + 1);
                foreach (string pair in qs.Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int eq = pair.IndexOf('=');
                    if (eq >= 0)
                    {
                        string k = Uri.UnescapeDataString(pair.Substring(0, eq).Replace('+', ' '));
                        string v = Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
                        req.QueryString[k] = v;
                    }
                    else
                    {
                        req.QueryString[Uri.UnescapeDataString(pair)] = "";
                    }
                }
            }
            else
            {
                req.AbsolutePath = Uri.UnescapeDataString(req.RawUrl);
            }

            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0)
                {
                    string k = lines[i].Substring(0, colon).Trim();
                    string v = lines[i].Substring(colon + 1).Trim();
                    req.Headers[k] = v;
                }
            }

            req.ContentType = req.Headers["Content-Type"] ?? "";
            long cl = 0;
            if (!string.IsNullOrEmpty(req.Headers["Content-Length"]))
            {
                long.TryParse(req.Headers["Content-Length"], NumberStyles.Integer, CultureInfo.InvariantCulture, out cl);
            }
            req.ContentLength64 = cl;

            if (cl > 0)
            {
                if (cl > 40 * 1024 * 1024) throw new Exception("Dữ liệu gửi lên vượt quá 40MB.");
                byte[] body = new byte[cl];
                int offset = 0;
                while (offset < body.Length)
                {
                    int read = stream.Read(body, offset, body.Length - offset);
                    if (read <= 0) break;
                    offset += read;
                }
                if (offset < body.Length)
                {
                    byte[] trimmed = new byte[offset];
                    Buffer.BlockCopy(body, 0, trimmed, 0, offset);
                    body = trimmed;
                }
                req.BodyBytes = body;
            }

            return req;
        }
    }
}
