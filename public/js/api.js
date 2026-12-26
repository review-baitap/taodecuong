(function (window) {
  var TOKEN_KEY = "eduprep_teacher_token";

  function getToken() {
    try {
      return sessionStorage.getItem(TOKEN_KEY) || "";
    } catch (e) {
      return "";
    }
  }

  function setToken(tok) {
    try {
      if (tok) sessionStorage.setItem(TOKEN_KEY, tok);
      else sessionStorage.removeItem(TOKEN_KEY);
    } catch (e) {}
  }

  async function request(url, opts) {
    opts = opts || {};
    var headers = Object.assign({}, opts.headers || {});
    var token = getToken();
    if (token) headers["X-Teacher-Token"] = token;
    if (opts.jsonBody !== undefined) {
      headers["Content-Type"] = "application/json; charset=utf-8";
      opts.body = JSON.stringify(opts.jsonBody);
    }
    opts.headers = headers;

    var resp = await fetch(url, opts);
    var ct = resp.headers.get("content-type") || "";
    var data = ct.indexOf("application/json") >= 0 ? await resp.json() : await resp.text();
    if (!resp.ok) {
      if (resp.status === 401 && url.indexOf("/api/teacher/") === 0 && url !== "/api/teacher/login") {
        setToken("");
      }
      var msg = (data && data.error) ? data.error : ("Lỗi máy chủ (" + resp.status + ")");
      throw new Error(msg);
    }
    return data;
  }

  function escHtml(str) {
    if (str === null || str === undefined) return "";
    return String(str)
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;")
      .replace(/'/g, "&#39;");
  }

  function renderAcademicText(text) {
    if (!text) return "";
    var s = String(text);
    // Render [BẢNG]...[/BẢNG] blocks cleanly as HTML tables
    var out = "";
    var idx = 0;
    while (idx < s.length) {
      var start = s.indexOf("[BẢNG]", idx);
      if (start < 0) {
        out += escHtml(s.slice(idx)).replace(/\n/g, "<br>");
        break;
      }
      out += escHtml(s.slice(idx, start)).replace(/\n/g, "<br>");
      var end = s.indexOf("[/BẢNG]", start);
      if (end < 0) {
        out += escHtml(s.slice(start)).replace(/\n/g, "<br>");
        break;
      }
      var block = s.slice(start + 6, end).trim();
      var rows = block.split(/\r?\n/).filter(function (l) { return l.trim().length > 0; });
      if (rows.length > 0) {
        out += '<div class="table-wrap" style="margin:10px 0;"><table class="embedded-table"><tbody>';
        rows.forEach(function (r, rIdx) {
          var cells = r.replace(/^\||\|$/g, "").split("|");
          out += "<tr>";
          cells.forEach(function (c) {
            var tag = rIdx === 0 ? "th" : "td";
            out += "<" + tag + ">" + escHtml(c.trim()) + "</" + tag + ">";
          });
          out += "</tr>";
        });
        out += "</tbody></table></div>";
      }
      idx = end + 7;
    }
    return out;
  }

  async function tryExtractPdfTextInBrowser(file) {
    try {
      if (!window.pdfjsLib) return "";
      if (window.pdfjsLib.GlobalWorkerOptions) {
        window.pdfjsLib.GlobalWorkerOptions.workerSrc =
          "https://cdn.jsdelivr.net/npm/pdfjs-dist@3.11.174/build/pdf.worker.min.js";
      }
      var buf = await file.arrayBuffer();
      var pdf = await window.pdfjsLib.getDocument({ data: buf }).promise;
      var parts = [];
      for (var p = 1; p <= pdf.numPages; p++) {
        var page = await pdf.getPage(p);
        var tc = await page.getTextContent();
        var line = tc.items.map(function (it) { return it.str; }).join(" ");
        parts.push(line);
      }
      return parts.join("\n").trim();
    } catch (e) {
      return "";
    }
  }

  async function tryParseLegacyXlsInBrowser(file) {
    if (!window.XLSX) {
      throw new Error("Trình duyệt đang ngoại tuyến nên không đọc được định dạng .xls cũ. Vui lòng lưu file thành .xlsx.");
    }
    var buf = await file.arrayBuffer();
    var wb = window.XLSX.read(buf, { type: "array" });
    var sheets = wb.SheetNames.map(function (name) {
      var ws = wb.Sheets[name];
      var rows = window.XLSX.utils.sheet_to_json(ws, { header: 1, defval: "" });
      return { name: name, rows: rows };
    });
    return { fileName: file.name, sheets: sheets };
  }

  function typeLabel(type) {
    switch (type) {
      case "mcq_single": return "Trắc nghiệm (1 đáp án)";
      case "mcq_multi": return "Trắc nghiệm (nhiều đáp án)";
      case "true_false": return "Đúng / Sai";
      case "short_answer": return "Trả lời ngắn";
      case "fill_blank": return "Điền khuyết";
      case "matching": return "Ghép nối";
      case "ordering": return "Sắp xếp";
      case "essay": return "Tự luận";
      default: return "Dạng đặc biệt";
    }
  }

  function statusBadge(status, confirmed) {
    if (status === "matched") return '<span class="badge badge-green">Đã khớp</span>';
    if (confirmed) return '<span class="badge badge-blue">Đã xác nhận</span>';
    if (status === "missing_answer") return '<span class="badge badge-amber">Thiếu đáp án</span>';
    if (status === "needs_review") return '<span class="badge badge-amber">Cần kiểm tra</span>';
    if (status === "duplicate_code") return '<span class="badge badge-red">Trùng mã câu</span>';
    if (status === "format_error") return '<span class="badge badge-red">Sai định dạng</span>';
    if (status === "conflict") return '<span class="badge badge-red">Mâu thuẫn dữ liệu</span>';
    return '<span class="badge badge-red">Cần xử lý</span>';
  }

  window.Api = {
    getToken: getToken,
    setToken: setToken,
    request: request,
    escHtml: escHtml,
    renderAcademicText: renderAcademicText,
    tryExtractPdfTextInBrowser: tryExtractPdfTextInBrowser,
    tryParseLegacyXlsInBrowser: tryParseLegacyXlsInBrowser,
    typeLabel: typeLabel,
    statusBadge: statusBadge
  };
})(window);
