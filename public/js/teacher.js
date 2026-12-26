(function (window) {
  var E = function (s) { return window.Api.escHtml(s); };
  var req = function (u, o) { return window.Api.request(u, o); };

  var state = {
    view: "dashboard", // "dashboard" | "wizard"
    wizardStep: 1,     // 1: Upload, 2: Analyzing, 3: Reconcile & Publish
    sets: [],
    aiStatus: null,
    outlineUpload: null,
    excelUpload: null,
    activeSet: null,
    activeJobId: null,
    pollTimer: null,
    filterStatus: "all",
    showMappingDrawer: false,
    activeExcelPreviewIdx: 0
  };

  function getRoot() {
    return document.getElementById("mainView");
  }

  async function renderTeacherPortal(navigateCb) {
    if (!window.Api.getToken()) {
      renderLogin();
      return;
    }
    try {
      await req("/api/teacher/verify");
    } catch (e) {
      renderLogin();
      return;
    }

    if (state.view === "wizard" && state.activeSet) {
      renderWizard();
    } else if (state.view === "wizard") {
      renderWizardStep1();
    } else {
      await loadDashboard();
    }
  }

  function renderLogin() {
    getRoot().innerHTML =
      '<div class="card card-blue" style="max-width:480px; margin:36px auto;">' +
      '  <div style="text-align:center; margin-bottom:18px;">' +
      '    <span class="badge badge-blue">Khu Vực Quản Trị Bảo Mật</span>' +
      '    <h2 style="margin:10px 0 6px 0;">Đăng Nhập Giáo Viên</h2>' +
      '    <p style="color:var(--slate-600); margin:0;">Học sinh không được phép truy cập khu vực tải đề, đáp án gốc và cấu hình AI.</p>' +
      '  </div>' +
      '  <form id="teacherLoginForm">' +
      '    <div class="form-group">' +
      '      <label for="teacherPinInput">Mã truy cập giáo viên</label>' +
      '      <input id="teacherPinInput" type="password" class="form-control" placeholder="Nhập mã truy cập..." required />' +
      '      <small style="color:var(--slate-500); display:block; margin-top:6px;">Mã mặc định ban đầu: <strong>giaovien2026</strong> (có thể đổi trong Cài đặt AI &amp; Bảo mật).</small>' +
      '    </div>' +
      '    <button type="submit" class="btn btn-primary" style="width:100%;">Đăng Nhập Khu Vực Giáo Viên</button>' +
      '  </form>' +
      '</div>';

    document.getElementById("teacherLoginForm").onsubmit = async function (ev) {
      ev.preventDefault();
      var pin = document.getElementById("teacherPinInput").value;
      try {
        var res = await req("/api/teacher/login", { method: "POST", jsonBody: { pin: pin } });
        window.Api.setToken(res.token);
        window.AppUI.toast("Đăng nhập giáo viên thành công.", "ok");
        await loadDashboard();
      } catch (err) {
        window.AppUI.toast(err.message, "err");
      }
    };
  }

  async function loadDashboard() {
    state.view = "dashboard";
    clearPoll();
    var root = getRoot();
    root.innerHTML = '<div class="loading-box">Đang tải danh sách bộ đề của giáo viên...</div>';
    try {
      var data = await req("/api/teacher/sets");
      var aiCfg = await req("/api/teacher/ai-config");
      state.sets = data.sets || [];
      state.aiStatus = aiCfg;
      renderDashboard();
    } catch (err) {
      if (!window.Api.getToken()) { renderLogin(); return; }
      root.innerHTML = '<div class="alert alert-err">' + E(err.message) + '</div>';
    }
  }

  function renderDashboard() {
    var ai = state.aiStatus || {};
    var aiBanner = ai.hasApiKey
      ? '<span class="badge badge-green">AI sẵn sàng: ' + E(ai.provider) + ' / ' + E(ai.model) + ' (' + E(ai.maskedApiKey) + ')</span>'
      : '<span class="badge badge-amber">Chưa cấu hình API Key AI trên máy chủ</span>';

    var rowsHtml = "";
    if (state.sets.length === 0) {
      rowsHtml =
        '<div class="alert alert-info" style="margin-top:16px;">' +
        '  Chưa có bộ đề ôn tập nào. Hãy nhấn <strong>+ Tạo Bộ Đề Mới</strong> để tải lên đề cương và file Excel đáp án.' +
        '</div>';
    } else {
      rowsHtml =
        '<div class="table-wrap"><table class="data-table">' +
        '<thead><tr>' +
        '  <th>Tên bộ đề / Đề cương</th>' +
        '  <th>Môn / Khối</th>' +
        '  <th>Số câu</th>' +
        '  <th>Trạng thái đối chiếu</th>' +
        '  <th>Lượt làm bài</th>' +
        '  <th>Thao tác</th>' +
        '</tr></thead><tbody>';

      state.sets.forEach(function (s) {
        var qs = s.qualitySummary || {};
        var statusHtml = s.status === "published"
          ? '<span class="badge badge-green">Đã xuất bản</span>'
          : '<span class="badge badge-slate">Bản nháp</span>';
        var readyHtml = qs.readyToPublish
          ? '<span class="badge badge-green">Khớp ' + (qs.matchedCount || 0) + '/' + (s.questionCount || 0) + '</span>'
          : '<span class="badge badge-amber">Cần kiểm tra (' + ((s.questionCount || 0) - (qs.matchedCount || 0) - (qs.confirmedCount || 0)) + ')</span>';

        rowsHtml +=
          '<tr>' +
          '  <td><strong>' + E(s.title) + '</strong><div style="font-size:0.85rem;color:var(--slate-500);">Phương thức: ' + E(s.analysisModel || "Chưa phân tích") + '</div></td>' +
          '  <td>' + E(s.subject) + (s.grade ? " — " + E(s.grade) : "") + '</td>' +
          '  <td><strong>' + (s.questionCount || 0) + '</strong></td>' +
          '  <td>' + statusHtml + ' ' + readyHtml + '</td>' +
          '  <td>' + (s.attemptCount || 0) + ' lượt</td>' +
          '  <td><div style="display:flex;gap:6px;flex-wrap:wrap;">' +
          '    <button class="btn btn-primary btn-sm" data-act="open-set" data-id="' + E(s.id) + '">Quản lý &amp; Đối chiếu</button>' +
          '    <button class="btn btn-outline btn-sm" data-act="stats-set" data-id="' + E(s.id) + '">Thống kê &amp; Xuất</button>' +
          (s.status === "published"
            ? '<button class="btn btn-success btn-sm" data-act="student-view" data-id="' + E(s.id) + '">Mở trang học sinh</button>'
            : '') +
          '    <button class="btn btn-danger btn-sm" data-act="del-set" data-id="' + E(s.id) + '" data-title="' + E(s.title) + '">Xóa</button>' +
          '  </div></td>' +
          '</tr>';
      });
      rowsHtml += '</tbody></table></div>';
    }

    getRoot().innerHTML =
      '<div class="card card-blue">' +
      '  <div class="section-header">' +
      '    <div>' +
      '      <h2>Bảng Điều Khiển Giáo Viên</h2>' +
      '      <div style="margin-top:6px;">' + aiBanner + '</div>' +
      '    </div>' +
      '    <div style="display:flex;gap:10px;flex-wrap:wrap;">' +
      '      <button class="btn btn-primary" id="btnNewSet">+ Tạo Bộ Đề Mới (Từ Đề Cương &amp; Excel)</button>' +
      '      <button class="btn btn-outline" id="btnDownloadTpl">TẢI FILE EXCEL ĐÁP ÁN MẪU (.XLSX)</button>' +
      '      <button class="btn btn-outline" id="btnAiSettings">Cấu Hình AI &amp; Bảo Mật</button>' +
      '      <button class="btn btn-danger btn-sm" id="btnLogoutTeacher">Đăng xuất</button>' +
      '    </div>' +
      '  </div>' +
      '  <p style="color:var(--slate-600); margin:0;">Quy trình chuẩn: Tải đề cương (.docx, .pdf, .xlsx) &rarr; Tải file Excel đáp án theo mẫu &rarr; AI tự động phân tích &amp; đối chiếu &rarr; Giáo viên kiểm tra xác nhận &rarr; Nhấn "TẠO WEBSITE ÔN TẬP".</p>' +
      '</div>' +
      '<div class="card">' +
      '  <div class="section-header"><h3>Danh Sách Bộ Đề Ôn Tập</h3></div>' +
      rowsHtml +
      '</div>';

    document.getElementById("btnNewSet").onclick = function () {
      state.view = "wizard";
      state.wizardStep = 1;
      state.outlineUpload = null;
      state.excelUpload = null;
      state.activeSet = null;
      renderWizardStep1();
    };
    document.getElementById("btnDownloadTpl").onclick = downloadExcelTemplate;
    document.getElementById("btnAiSettings").onclick = openAiSettingsModal;
    document.getElementById("btnLogoutTeacher").onclick = function () {
      window.Api.setToken("");
      renderLogin();
    };

    getRoot().querySelectorAll("[data-act]").forEach(function (btn) {
      btn.onclick = function () {
        var act = btn.getAttribute("data-act");
        var id = btn.getAttribute("data-id");
        if (act === "open-set") openExistingSet(id);
        else if (act === "stats-set") openStatsModal(id);
        else if (act === "student-view") window.AppUI.openStudentIntro(id);
        else if (act === "del-set") confirmDeleteSet(id, btn.getAttribute("data-title"));
      };
    });
  }

  function downloadExcelTemplate() {
    var tok = window.Api.getToken();
    window.location.href = "/api/teacher/excel-template?token=" + encodeURIComponent(tok);
  }

  async function openExistingSet(setId) {
    try {
      var s = await req("/api/teacher/sets/" + encodeURIComponent(setId));
      state.activeSet = s;
      state.view = "wizard";
      state.wizardStep = 3;
      renderWizard();
    } catch (err) {
      window.AppUI.toast(err.message, "err");
    }
  }

  function confirmDeleteSet(setId, title) {
    window.AppUI.openModal(
      "Xác Nhận Xóa Bộ Đề",
      '<p>Bạn có chắc chắn muốn xóa bộ đề <strong>' + E(title) + '</strong>?</p>' +
      '<div class="alert alert-warn">Hành động này sẽ xóa toàn bộ câu hỏi, đáp án đối chiếu và lịch sử làm bài của học sinh trong bộ đề này, không thể khôi phục.</div>',
      '<button class="btn btn-outline" id="mCancel">Hủy bỏ</button>' +
      '<button class="btn btn-danger" id="mConfirmDel">Xác nhận xóa</button>'
    );
    document.getElementById("mCancel").onclick = window.AppUI.closeModal;
    document.getElementById("mConfirmDel").onclick = async function () {
      try {
        await req("/api/teacher/sets/" + encodeURIComponent(setId), { method: "DELETE" });
        window.AppUI.closeModal();
        window.AppUI.toast("Đã xóa bộ đề.", "ok");
        await loadDashboard();
      } catch (err) {
        window.AppUI.toast(err.message, "err");
      }
    };
  }

  async function openAiSettingsModal() {
    try {
      var cfg = await req("/api/teacher/ai-config");
      var html =
        '<div class="alert alert-info">API Key được mã hóa lưu trữ <strong>chỉ tại máy chủ</strong>, không bao giờ gửi về trình duyệt học sinh hay lưu trong mã nguồn frontend.</div>' +
        '<div class="grid-2">' +
        '  <div class="form-group">' +
        '    <label>Nhà cung cấp AI</label>' +
        '    <select id="aiProvider" class="form-control">' +
        '      <option value="gemini"' + (cfg.provider === "gemini" ? " selected" : "") + '>Google Gemini</option>' +
        '      <option value="openai"' + (cfg.provider === "openai" ? " selected" : "") + '>OpenAI / Tương thích (Groq, DeepSeek, Ollama)</option>' +
        '      <option value="anthropic"' + (cfg.provider === "anthropic" ? " selected" : "") + '>Anthropic Claude</option>' +
        '    </select>' +
        '  </div>' +
        '  <div class="form-group">' +
        '    <label>Mô hình AI (Model ID)</label>' +
        '    <input id="aiModel" class="form-control" value="' + E(cfg.model || "gemini-2.5-flash") + '" placeholder="vd: gemini-2.5-flash, gpt-4o-mini..." />' +
        '  </div>' +
        '</div>' +
        '<div class="form-group">' +
        '  <label>API Key ' + (cfg.hasApiKey ? '<span class="badge badge-green">Đã lưu: ' + E(cfg.maskedApiKey) + '</span>' : '<span class="badge badge-amber">Chưa có key</span>') + '</label>' +
        '  <input id="aiKeyInput" type="password" class="form-control" placeholder="' + (cfg.hasApiKey ? "Để trống nếu giữ nguyên API Key hiện tại..." : "Nhập API Key mới...") + '" />' +
        '</div>' +
        '<div class="grid-2">' +
        '  <div class="form-group">' +
        '    <label>Base URL (tùy chọn cho Custom / Ollama)</label>' +
        '    <input id="aiBaseUrl" class="form-control" value="' + E(cfg.baseUrl || "") + '" placeholder="Mặc định theo nhà cung cấp" />' +
        '  </div>' +
        '  <div class="form-group">' +
        '    <label>Kích thước mỗi phần tài liệu dài (ký tự)</label>' +
        '    <input id="aiChunkSize" type="number" min="3000" max="40000" class="form-control" value="' + (cfg.chunkSize || 12000) + '" />' +
        '  </div>' +
        '</div>' +
        '<div class="form-group">' +
        '  <label>Đổi mã truy cập giáo viên (để trống nếu giữ nguyên)</label>' +
        '  <input id="newPinInput" type="password" class="form-control" placeholder="Tối thiểu 4 ký tự..." />' +
        '</div>' +
        '<div id="aiTestResult"></div>';

      window.AppUI.openModal(
        "Cấu Hình Mô Hình AI & Bảo Mật Máy Chủ",
        html,
        '<button class="btn btn-outline" id="btnTestAi">Kiểm tra kết nối AI</button>' +
        '<button class="btn btn-outline" id="btnCloseAi">Đóng</button>' +
        '<button class="btn btn-primary" id="btnSaveAi">Lưu cấu hình</button>'
      );

      document.getElementById("aiProvider").onchange = function () {
        var p = this.value;
        var m = document.getElementById("aiModel");
        if (p === "gemini") m.value = "gemini-2.5-flash";
        else if (p === "openai") m.value = "gpt-4o-mini";
        else if (p === "anthropic") m.value = "claude-3-5-sonnet-latest";
      };

      document.getElementById("btnCloseAi").onclick = window.AppUI.closeModal;

      document.getElementById("btnTestAi").onclick = async function () {
        var out = document.getElementById("aiTestResult");
        out.innerHTML = '<div class="alert alert-info">Đang kiểm tra kết nối tới mô hình AI...</div>';
        try {
          var res = await req("/api/teacher/ai-test", {
            method: "POST",
            jsonBody: {
              provider: document.getElementById("aiProvider").value,
              model: document.getElementById("aiModel").value,
              baseUrl: document.getElementById("aiBaseUrl").value,
              apiKey: document.getElementById("aiKeyInput").value
            }
          });
          out.innerHTML = '<div class="alert ' + (res.ok ? "alert-ok" : "alert-err") + '">' + E(res.message) + '</div>';
        } catch (err) {
          out.innerHTML = '<div class="alert alert-err">' + E(err.message) + '</div>';
        }
      };

      document.getElementById("btnSaveAi").onclick = async function () {
        try {
          var res = await req("/api/teacher/ai-config", {
            method: "POST",
            jsonBody: {
              provider: document.getElementById("aiProvider").value,
              model: document.getElementById("aiModel").value,
              baseUrl: document.getElementById("aiBaseUrl").value,
              chunkSize: parseInt(document.getElementById("aiChunkSize").value, 10) || 12000,
              apiKey: document.getElementById("aiKeyInput").value,
              newTeacherPin: document.getElementById("newPinInput").value
            }
          });
          state.aiStatus = Object.assign({}, state.aiStatus || {}, {
            provider: document.getElementById("aiProvider").value,
            model: document.getElementById("aiModel").value,
            hasApiKey: res.hasApiKey,
            maskedApiKey: res.maskedApiKey
          });
          window.AppUI.closeModal();
          window.AppUI.toast("Đã lưu cấu hình AI trên máy chủ.", "ok");
          if (state.view === "dashboard") renderDashboard();
        } catch (err) {
          window.AppUI.toast(err.message, "err");
        }
      };
    } catch (err) {
      window.AppUI.toast(err.message, "err");
    }
  }

  // --- WIZARD ---
  function renderWizardHeader(step) {
    return (
      '<div style="display:flex;justify-content:space-between;align-items:center;margin-bottom:14px;flex-wrap:wrap;gap:10px;">' +
      '  <button class="btn btn-outline btn-sm" id="btnBackDash">&larr; Quay lại Bảng điều khiển</button>' +
      '  <div style="display:flex;gap:8px;">' +
      '    <button class="btn btn-outline btn-sm" id="btnWizTpl">TẢI FILE EXCEL ĐÁP ÁN MẪU (.XLSX)</button>' +
      '    <button class="btn btn-outline btn-sm" id="btnWizAiCfg">Cấu hình AI</button>' +
      '  </div>' +
      '</div>' +
      '<div class="wizard-steps">' +
      '  <div class="wizard-step ' + (step === 1 ? "active" : "done") + '"><span class="step-num">1</span><span>Tải Đề Cương &amp; Excel Đáp Án</span></div>' +
      '  <div class="wizard-step ' + (step === 2 ? "active" : (step > 2 ? "done" : "")) + '"><span class="step-num">2</span><span>AI Phân Tích &amp; Nhận Diện</span></div>' +
      '  <div class="wizard-step ' + (step === 3 ? "active" : "") + '"><span class="step-num">3</span><span>Đối Chiếu, Kiểm Tra &amp; Xuất Bản</span></div>' +
      '</div>'
    );
  }

  function bindWizardCommonEvents() {
    var back = document.getElementById("btnBackDash");
    if (back) back.onclick = loadDashboard;
    var tpl = document.getElementById("btnWizTpl");
    if (tpl) tpl.onclick = downloadExcelTemplate;
    var cfg = document.getElementById("btnWizAiCfg");
    if (cfg) cfg.onclick = openAiSettingsModal;
  }

  function renderWizard() {
    if (state.wizardStep === 1) renderWizardStep1();
    else if (state.wizardStep === 2) renderWizardStep2();
    else renderWizardStep3();
  }

  function renderWizardStep1() {
    var out = state.outlineUpload;
    var xls = state.excelUpload;
    var aiReady = state.aiStatus && state.aiStatus.hasApiKey;

    var outPreviewHtml = "";
    if (out) {
      outPreviewHtml =
        '<div class="alert alert-ok" style="margin-top:12px;">' +
        '  <strong>Đã đọc đề cương:</strong> ' + E(out.fileName) + ' (' + out.charCount + ' ký tự' +
        (out.extractedMediaCount ? ', ' + out.extractedMediaCount + ' hình ảnh trích xuất' : '') + ')' +
        '</div>' +
        (out.warnings && out.warnings.length ? '<div class="alert alert-warn">' + out.warnings.map(E).join("<br>") + '</div>' : '') +
        '<div class="preview-box">' + E(out.previewText || "") + '</div>';
    }

    var xlsPreviewHtml = "";
    if (xls && xls.workbook) {
      var wb = xls.workbook;
      var sheets = wb.sheets || [];
      var activeIdx = Math.min(state.activeExcelPreviewIdx || 0, Math.max(0, sheets.length - 1));
      var tabsHtml = '<div style="display:flex;gap:6px;flex-wrap:wrap;margin:10px 0;">';
      sheets.forEach(function (sh, idx) {
        tabsHtml += '<button type="button" class="btn btn-sm ' + (idx === activeIdx ? "btn-primary" : "btn-outline") + '" data-xls-tab="' + idx + '">' + E(sh.name) + ' (' + E(sh.detectedRole) + ')</button>';
      });
      tabsHtml += '</div>';

      var curSheet = sheets[activeIdx];
      var tablePreview = "";
      if (curSheet && curSheet.rows && curSheet.rows.length > 0) {
        tablePreview = '<div class="table-wrap" style="max-height:220px;"><table class="data-table"><tbody>';
        curSheet.rows.slice(0, 8).forEach(function (row, rIdx) {
          tablePreview += "<tr>";
          row.forEach(function (cell) {
            var tag = rIdx === curSheet.headerRowIndex ? "th" : "td";
            tablePreview += "<" + tag + ">" + E(cell) + "</" + tag + ">";
          });
          tablePreview += "</tr>";
        });
        tablePreview += '</tbody></table></div>';
      }

      xlsPreviewHtml =
        '<div class="alert alert-ok" style="margin-top:12px;">' +
        '  <strong>Đã đọc file Excel:</strong> ' + E(wb.fileName) + ' (' + sheets.length + ' sheet)' +
        '</div>' + tabsHtml + tablePreview;
    }

    getRoot().innerHTML =
      renderWizardHeader(1) +
      (!aiReady
        ? '<div class="alert alert-warn"><strong>Lưu ý về AI:</strong> Bạn chưa nhập API Key AI trong <em>Cấu hình AI</em>. Bạn có thể cấu hình AI ngay bây giờ để AI đọc hiểu sâu các dạng bài phức tạp, hoặc dùng chế độ <em>Phân tích cấu trúc nội bộ</em> cho đề cương chuẩn mẫu.</div>'
        : '<div class="alert alert-info"><strong>AI sẵn sàng:</strong> ' + E(state.aiStatus.provider) + ' / ' + E(state.aiStatus.model) + ' sẽ tự động phân tích đề cương theo từng phần.</div>') +
      '<div class="grid-2">' +
      '  <div class="card">' +
      '    <h3>Bước 1: Tải Lên Đề Cương Ôn Tập</h3>' +
      '    <p style="color:var(--slate-600);">Hỗ trợ Word (.docx), PDF (.pdf), Excel (.xlsx), hoặc văn bản (.txt, .md). Giữ nguyên công thức, bảng biểu và hình ảnh.</p>' +
      '    <div class="dropzone" id="dzOutline">' +
      '      <input type="file" id="fileOutline" accept=".docx,.pdf,.xlsx,.txt,.md,.csv" class="hidden" />' +
      '      <div class="dropzone-title">Chọn hoặc kéo thả file Đề Cương vào đây</div>' +
      '      <div class="dropzone-hint">Tối đa 35 MB &bull; .docx, .pdf, .xlsx, .txt</div>' +
      '    </div>' +
      outPreviewHtml +
      '  </div>' +
      '  <div class="card">' +
      '    <div style="display:flex;justify-content:space-between;align-items:center;gap:8px;flex-wrap:wrap;">' +
      '      <h3 style="margin:0;">Bước 2: Tải File Excel Đáp Án</h3>' +
      '      <button type="button" class="btn btn-outline btn-sm" id="btnTplInline">Tải file mẫu (.xlsx)</button>' +
      '    </div>' +
      '    <p style="color:var(--slate-600);">Hệ thống tự động phân tích các sheet và cột thực tế. Hỗ trợ tùy chỉnh ánh xạ cột ở bước kiểm tra.</p>' +
      '    <div class="dropzone" id="dzExcel">' +
      '      <input type="file" id="fileExcel" accept=".xlsx,.xls,.csv,.tsv" class="hidden" />' +
      '      <div class="dropzone-title">Chọn hoặc kéo thả file Excel Đáp Án vào đây</div>' +
      '      <div class="dropzone-hint">Tối đa 25 MB &bull; .xlsx, .xls, .csv</div>' +
      '    </div>' +
      xlsPreviewHtml +
      '  </div>' +
      '</div>' +
      '<div class="card">' +
      '  <h3>Thông Tin Bộ Đề Ôn Tập</h3>' +
      '  <div class="grid-3">' +
      '    <div class="form-group">' +
      '      <label>Tên bộ đề / Đề cương</label>' +
      '      <input id="wizTitle" class="form-control" value="' + E(out ? (out.detectedTitle || "") : "") + '" placeholder="Ví dụ: Đề cương ôn tập Học kì I" />' +
      '    </div>' +
      '    <div class="form-group">' +
      '      <label>Tên môn học</label>' +
      '      <input id="wizSubject" class="form-control" value="' + E(out ? (out.detectedSubject || "") : "") + '" placeholder="Ví dụ: Vật lí, Hóa học, Tin học..." />' +
      '    </div>' +
      '    <div class="form-group">' +
      '      <label>Khối lớp</label>' +
      '      <input id="wizGrade" class="form-control" value="' + E(out ? (out.detectedGrade || "") : "") + '" placeholder="Ví dụ: Lớp 10" />' +
      '    </div>' +
      '  </div>' +
      '  <div style="display:flex;gap:12px;justify-content:flex-end;flex-wrap:wrap;">' +
      (aiReady
        ? '<button type="button" class="btn btn-outline" id="btnRunStructOnly">Phân tích nhanh (Không dùng AI)</button>' +
          '<button type="button" class="btn btn-primary btn-lg" id="btnRunAi" ' + (out && xls ? "" : "disabled") + '>Bắt Đầu Phân Tích Bằng AI &amp; Đối Chiếu Excel &rarr;</button>'
        : '<button type="button" class="btn btn-outline" id="btnOpenAiFromStep1">Cấu hình API Key AI</button>' +
          '<button type="button" class="btn btn-primary btn-lg" id="btnRunStructOnly" ' + (out && xls ? "" : "disabled") + '>Phân Tích Cấu Trúc &amp; Đối Chiếu Excel &rarr;</button>') +
      '  </div>' +
      '</div>';

    bindWizardCommonEvents();
    document.getElementById("btnTplInline").onclick = downloadExcelTemplate;
    var btnOpenAi = document.getElementById("btnOpenAiFromStep1");
    if (btnOpenAi) btnOpenAi.onclick = openAiSettingsModal;

    setupDropzone("dzOutline", "fileOutline", handleOutlineFileSelected);
    setupDropzone("dzExcel", "fileExcel", handleExcelFileSelected);

    getRoot().querySelectorAll("[data-xls-tab]").forEach(function (b) {
      b.onclick = function () {
        state.activeExcelPreviewIdx = parseInt(b.getAttribute("data-xls-tab"), 10) || 0;
        renderWizardStep1();
      };
    });

    var btnAi = document.getElementById("btnRunAi");
    if (btnAi) btnAi.onclick = function () { createSetAndAnalyze("ai"); };
    var btnStruct = document.getElementById("btnRunStructOnly");
    if (btnStruct) btnStruct.onclick = function () { createSetAndAnalyze("structural"); };
  }

  function setupDropzone(dzId, inputId, handler) {
    var dz = document.getElementById(dzId);
    var inp = document.getElementById(inputId);
    dz.onclick = function () { inp.click(); };
    inp.onchange = function () {
      if (inp.files && inp.files[0]) handler(inp.files[0]);
    };
    dz.ondragover = function (e) { e.preventDefault(); dz.classList.add("dragover"); };
    dz.ondragleave = function () { dz.classList.remove("dragover"); };
    dz.ondrop = function (e) {
      e.preventDefault();
      dz.classList.remove("dragover");
      if (e.dataTransfer.files && e.dataTransfer.files[0]) handler(e.dataTransfer.files[0]);
    };
  }

  async function handleOutlineFileSelected(file) {
    window.AppUI.toast("Đang đọc tệp đề cương " + file.name + "...", "ok");
    try {
      var fd = new FormData();
      fd.append("file", file);
      if (file.name.toLowerCase().endsWith(".pdf")) {
        var clientText = await window.Api.tryExtractPdfTextInBrowser(file);
        if (clientText) fd.append("clientExtractedText", clientText);
      }
      var res = await req("/api/teacher/upload-outline", { method: "POST", body: fd });
      state.outlineUpload = res;
      renderWizardStep1();
      window.AppUI.toast("Đã đọc xong đề cương!", "ok");
    } catch (err) {
      window.AppUI.toast(err.message, "err");
    }
  }

  async function handleExcelFileSelected(file) {
    window.AppUI.toast("Đang phân tích cấu trúc Excel " + file.name + "...", "ok");
    try {
      var res;
      if (file.name.toLowerCase().endsWith(".xls")) {
        var parsed = await window.Api.tryParseLegacyXlsInBrowser(file);
        res = await req("/api/teacher/upload-excel", { method: "POST", jsonBody: parsed });
      } else {
        var fd = new FormData();
        fd.append("file", file);
        res = await req("/api/teacher/upload-excel", { method: "POST", body: fd });
      }
      state.excelUpload = res;
      state.activeExcelPreviewIdx = 0;
      renderWizardStep1();
      window.AppUI.toast("Đã đọc cấu trúc file Excel đáp án!", "ok");
    } catch (err) {
      window.AppUI.toast(err.message, "err");
    }
  }

  async function createSetAndAnalyze(mode) {
    if (!state.outlineUpload || !state.excelUpload) {
      window.AppUI.toast("Vui lòng tải đủ cả file Đề cương và file Excel đáp án.", "err");
      return;
    }
    try {
      var title = (document.getElementById("wizTitle").value || "").trim() || state.outlineUpload.detectedTitle || "Đề cương ôn tập";
      var subject = (document.getElementById("wizSubject").value || "").trim() || state.outlineUpload.detectedSubject || "Chưa phân loại";
      var grade = (document.getElementById("wizGrade").value || "").trim() || state.outlineUpload.detectedGrade || "";

      var setObj = await req("/api/teacher/sets", {
        method: "POST",
        jsonBody: {
          outlineUploadId: state.outlineUpload.uploadId,
          excelUploadId: state.excelUpload.uploadId,
          title: title,
          subject: subject,
          grade: grade
        }
      });
      state.activeSet = setObj;
      var jobResp = await req("/api/teacher/sets/" + encodeURIComponent(setObj.id) + "/analyze", {
        method: "POST",
        jsonBody: { mode: mode }
      });
      state.activeJobId = jobResp.jobId;
      state.wizardStep = 2;
      renderWizardStep2();
      startJobPolling();
    } catch (err) {
      window.AppUI.toast(err.message, "err");
    }
  }

  function clearPoll() {
    if (state.pollTimer) {
      clearInterval(state.pollTimer);
      state.pollTimer = null;
    }
  }

  function renderWizardStep2(job) {
    var j = job || { status: "running", message: "Đang khởi tạo tiến trình phân tích tài liệu...", completedChunks: 0, totalChunks: 1, questionsFound: 0 };
    var pct = j.totalChunks > 0 ? Math.round((j.completedChunks / j.totalChunks) * 100) : 15;
    if (j.status === "running" && pct < 10) pct = 10;

    getRoot().innerHTML =
      renderWizardHeader(2) +
      '<div class="card card-blue" style="max-width:720px;margin:20px auto;text-align:center;">' +
      '  <h2>Đang Phân Tích Đề Cương &amp; Đối Chiếu Đáp Án</h2>' +
      '  <p style="color:var(--slate-600);">' + E(j.message) + '</p>' +
      '  <div class="progress-track" style="margin:18px 0;"><div class="progress-fill" style="width:' + pct + '%;"></div></div>' +
      '  <div style="display:flex;justify-content:center;gap:24px;flex-wrap:wrap;margin-bottom:18px;">' +
      '    <div><strong>Phần đã xử lý:</strong> ' + j.completedChunks + ' / ' + j.totalChunks + '</div>' +
      '    <div><strong>Câu hỏi đã nhận diện:</strong> ' + (j.questionsFound || 0) + '</div>' +
      '    <div><strong>Mô hình:</strong> ' + E(j.modelUsed || "Đang xác định") + '</div>' +
      '  </div>' +
      (j.errors && j.errors.length > 0 ? '<div class="alert alert-err" style="text-align:left;">' + j.errors.map(E).join("<br>") + '</div>' : '') +
      '  <div style="display:flex;gap:10px;justify-content:center;flex-wrap:wrap;">' +
      (j.status === "partial"
        ? '<button class="btn btn-primary" id="btnResumeJob">Tiếp tục xử lý phần còn lại</button>' +
          '<button class="btn btn-outline" id="btnProceedPartial">Xem kết quả hiện có &rarr;</button>'
        : '') +
      (j.status === "failed"
        ? '<button class="btn btn-outline" id="btnBackStep1">&larr; Quay lại bước tải file</button>'
        : '') +
      '  </div>' +
      '</div>';

    bindWizardCommonEvents();
    var rBtn = document.getElementById("btnResumeJob");
    if (rBtn) rBtn.onclick = async function () {
      await req("/api/teacher/jobs/" + encodeURIComponent(state.activeJobId) + "/resume", { method: "POST" });
      startJobPolling();
    };
    var pBtn = document.getElementById("btnProceedPartial");
    if (pBtn) pBtn.onclick = async function () {
      clearPoll();
      await openExistingSet(state.activeSet.id);
    };
    var bBtn = document.getElementById("btnBackStep1");
    if (bBtn) bBtn.onclick = function () { clearPoll(); state.wizardStep = 1; renderWizardStep1(); };
  }

  function startJobPolling() {
    clearPoll();
    state.pollTimer = setInterval(async function () {
      if (!state.activeJobId) { clearPoll(); return; }
      try {
        var j = await req("/api/teacher/jobs/" + encodeURIComponent(state.activeJobId));
        if (j.status === "completed") {
          clearPoll();
          var s = await req("/api/teacher/sets/" + encodeURIComponent(state.activeSet.id));
          state.activeSet = s;
          state.wizardStep = 3;
          renderWizardStep3();
          window.AppUI.toast("Hoàn tất phân tích & đối chiếu!", "ok");
        } else {
          renderWizardStep2(j);
          if (j.status === "partial" || j.status === "failed") clearPoll();
        }
      } catch (err) {
        clearPoll();
      }
    }, 1000);
  }

  // --- STEP 3: RECONCILIATION, QUALITY REPORT, EDITOR & PUBLISH ---
  function renderWizardStep3() {
    var set = state.activeSet;
    var qs = set.qualitySummary || {};
    var questions = set.questions || [];
    var filtered = questions.filter(function (q) {
      if (state.filterStatus === "issues") return q.matchStatus !== "matched";
      if (state.filterStatus === "matched") return q.matchStatus === "matched";
      return true;
    });

    var unresolvedCount = questions.filter(function (q) {
      return q.matchStatus !== "matched" && !q.teacherConfirmed;
    }).length;

    var publishGateAlert = qs.readyToPublish
      ? '<div class="alert alert-ok"><strong>Sẵn sàng xuất bản!</strong> Toàn bộ ' + questions.length + ' câu hỏi đã được đối chiếu khớp đáp án hoặc được giáo viên kiểm tra xác nhận.</div>'
      : '<div class="alert alert-warn"><strong>Chưa thể xuất bản:</strong> Còn <strong>' + unresolvedCount + '</strong> câu hỏi chưa khớp đáp án hoặc cần kiểm tra. Vui lòng chỉnh sửa đáp án, ánh xạ lại cột Excel hoặc nhấn "Xác nhận" từng câu.</div>';

    var mappingHtml = state.showMappingDrawer ? renderExcelMappingPanel(set) : "";

    var tableRows = "";
    filtered.forEach(function (q) {
      var rowCls = "";
      if (q.matchStatus === "conflict" || q.matchStatus === "format_error" || q.matchStatus === "duplicate_code") rowCls = "row-error";
      else if (q.matchStatus !== "matched" && !q.teacherConfirmed) rowCls = "row-warn";

      var promptShort = (q.prompt || "").slice(0, 140) + ((q.prompt || "").length > 140 ? "..." : "");
      var confPct = Math.round((q.aiConfidence || 1) * 100);

      tableRows +=
        '<tr class="' + rowCls + '">' +
        '  <td><strong>' + E(q.code) + '</strong><div style="font-size:0.8rem;color:var(--slate-500);">' + E(q.topic) + '</div></td>' +
        '  <td><span class="badge badge-blue">' + E(window.Api.typeLabel(q.type)) + '</span></td>' +
        '  <td style="min-width:240px;">' + (q.sharedContext ? '<span class="badge badge-slate">Có dữ kiện chung</span> ' : '') + E(promptShort) +
        (q.statusDetail ? '<div style="font-size:0.83rem;color:var(--slate-600);margin-top:4px;">' + E(q.statusDetail) + '</div>' : '') + '</td>' +
        '  <td><strong>' + E(q.excelFoundAnswer || "Chưa tìm thấy") + '</strong>' +
        (q.excelSheet ? '<div style="font-size:0.8rem;color:var(--slate-500);">' + E(q.excelSheet) + ' (dòng ' + q.excelRow + ')</div>' : '') + '</td>' +
        '  <td>' + confPct + '%</td>' +
        '  <td>' + window.Api.statusBadge(q.matchStatus, q.teacherConfirmed) + '</td>' +
        '  <td><div style="display:flex;gap:5px;flex-wrap:wrap;">' +
        '    <button class="btn btn-outline btn-sm" data-qact="edit" data-qid="' + E(q.id) + '">Sửa</button>' +
        (q.matchStatus !== "matched" && !q.teacherConfirmed
          ? '<button class="btn btn-success btn-sm" data-qact="confirm" data-qid="' + E(q.id) + '">Xác nhận</button>'
          : '') +
        '    <button class="btn btn-danger btn-sm" data-qact="delete" data-qid="' + E(q.id) + '">Xóa</button>' +
        '  </div></td>' +
        '</tr>';
    });

    var s = set.settings || {};
    getRoot().innerHTML =
      renderWizardHeader(3) +
      '<div class="card card-blue">' +
      '  <div class="section-header">' +
      '    <div>' +
      '      <h2>' + E(set.title) + '</h2>' +
      '      <div style="color:var(--slate-600);">Môn: <strong>' + E(set.subject) + '</strong> &bull; Khối: <strong>' + E(set.grade || "Chung") + '</strong> &bull; Phân tích: <strong>' + E(set.analysisModel || set.analysisMethod) + '</strong></div>' +
      '    </div>' +
      '    <div style="display:flex;gap:10px;flex-wrap:wrap;">' +
      '      <button class="btn btn-outline" id="btnToggleMap">Ánh xạ cột Excel thủ công</button>' +
      '      <button class="btn btn-outline" id="btnReconcile">Đối chiếu lại Excel</button>' +
      (set.status === "published"
        ? '<button class="btn btn-success btn-lg" id="btnOpenStudentPub">Mở Trang Ôn Tập Học Sinh &rarr;</button>'
        : '<button class="btn btn-success btn-lg" id="btnPublishSet" ' + (qs.readyToPublish ? "" : "disabled") + '>TẠO WEBSITE ÔN TẬP</button>') +
      '    </div>' +
      '  </div>' +
      publishGateAlert +
      '  <div class="grid-4" style="margin-top:14px;">' +
      '    <div class="stat-card"><div class="stat-value">' + (qs.totalQuestions || 0) + '</div><div class="stat-label">Tổng số câu nhận diện</div></div>' +
      '    <div class="stat-card"><div class="stat-value" style="color:var(--green-700);">' + (qs.matchedCount || 0) + '</div><div class="stat-label">Đã khớp đáp án</div></div>' +
      '    <div class="stat-card"><div class="stat-value" style="color:var(--amber-800);">' + ((qs.missingAnswerCount || 0) + (qs.needsReviewCount || 0)) + '</div><div class="stat-label">Thiếu / Cần kiểm tra</div></div>' +
      '    <div class="stat-card"><div class="stat-value" style="color:var(--red-700);">' + ((qs.duplicateCount || 0) + (qs.conflictCount || 0)) + '</div><div class="stat-label">Trùng mã / Mâu thuẫn</div></div>' +
      '  </div>' +
      '  <div style="display:flex;gap:10px;flex-wrap:wrap;margin-top:14px;">' +
      '    <span class="badge badge-blue">Trắc nghiệm: ' + (qs.mcqCount || 0) + '</span>' +
      '    <span class="badge badge-blue">Đúng/Sai: ' + (qs.trueFalseCount || 0) + '</span>' +
      '    <span class="badge badge-blue">Trả lời ngắn: ' + (qs.shortAnswerCount || 0) + '</span>' +
      '    <span class="badge badge-blue">Điền khuyết: ' + (qs.fillBlankCount || 0) + '</span>' +
      '    <span class="badge badge-blue">Ghép nối: ' + (qs.matchingCount || 0) + '</span>' +
      '    <span class="badge badge-blue">Sắp xếp: ' + (qs.orderingCount || 0) + '</span>' +
      '    <span class="badge badge-blue">Tự luận: ' + (qs.essayCount || 0) + '</span>' +
      '    <span class="badge badge-slate">Dạng khác: ' + (qs.otherCount || 0) + '</span>' +
      '  </div>' +
      '</div>' +
      mappingHtml +
      '<div class="card">' +
      '  <div class="section-header">' +
      '    <h3>Cấu Hình Bộ Đề &amp; Chế Độ Học Sinh</h3>' +
      '    <button class="btn btn-primary btn-sm" id="btnSaveMeta">Lưu thông tin &amp; cài đặt</button>' +
      '  </div>' +
      '  <div class="grid-3">' +
      '    <div class="form-group"><label>Tên bộ đề</label><input id="edTitle" class="form-control" value="' + E(set.title) + '"></div>' +
      '    <div class="form-group"><label>Môn học</label><input id="edSubject" class="form-control" value="' + E(set.subject) + '"></div>' +
      '    <div class="form-group"><label>Khối lớp</label><input id="edGrade" class="form-control" value="' + E(set.grade || "") + '"></div>' +
      '  </div>' +
      '  <div style="display:flex;gap:18px;flex-wrap:wrap;">' +
      '    <label><input type="checkbox" id="cfgPractice" ' + (s.allowPractice !== false ? "checked" : "") + '> Bật chế độ Luyện tập</label>' +
      '    <label><input type="checkbox" id="cfgExam" ' + (s.allowExam !== false ? "checked" : "") + '> Bật chế độ Kiểm tra</label>' +
      '    <label><input type="checkbox" id="cfgShuffleQ" ' + (s.shuffleQuestions ? "checked" : "") + '> Xáo trộn thứ tự câu hỏi</label>' +
      '    <label><input type="checkbox" id="cfgShuffleOpt" ' + (s.shuffleOptions ? "checked" : "") + '> Xáo trộn phương án A/B/C/D</label>' +
      '    <label><input type="checkbox" id="cfgShowExp" ' + (s.showExplanationInPractice !== false ? "checked" : "") + '> Hiện giải thích khi luyện tập</label>' +
      '    <label><input type="checkbox" id="cfgShowAfter" ' + (s.showAnswerAfterSubmitInExam !== false ? "checked" : "") + '> Hiện đáp án sau khi nộp bài kiểm tra</label>' +
      '  </div>' +
      '</div>' +
      '<div class="card">' +
      '  <div class="section-header">' +
      '    <h3>Bảng Đối Chiếu Câu Hỏi &amp; Đáp Án Excel</h3>' +
      '    <div style="display:flex;gap:8px;flex-wrap:wrap;">' +
      '      <button class="btn btn-sm ' + (state.filterStatus === "all" ? "btn-primary" : "btn-outline") + '" data-flt="all">Tất cả (' + questions.length + ')</button>' +
      '      <button class="btn btn-sm ' + (state.filterStatus === "issues" ? "btn-primary" : "btn-outline") + '" data-flt="issues">Cần kiểm tra (' + questions.filter(function (q) { return q.matchStatus !== "matched"; }).length + ')</button>' +
      '      <button class="btn btn-sm ' + (state.filterStatus === "matched" ? "btn-primary" : "btn-outline") + '" data-flt="matched">Đã khớp (' + (qs.matchedCount || 0) + ')</button>' +
      '      <button class="btn btn-outline btn-sm" id="btnAddQManual">+ Thêm câu hỏi</button>' +
      '    </div>' +
      '  </div>' +
      '  <div class="table-wrap"><table class="data-table">' +
      '    <thead><tr><th>Mã &amp; Chủ đề</th><th>Dạng câu hỏi</th><th>Nội dung câu hỏi</th><th>Đáp án tìm thấy</th><th>Tin cậy AI</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>' +
      '    <tbody>' + (tableRows || '<tr><td colspan="7" style="text-align:center;">Không có câu hỏi nào khớp bộ lọc.</td></tr>') + '</tbody>' +
      '  </table></div>' +
      '</div>';

    bindWizardCommonEvents();
    document.getElementById("btnToggleMap").onclick = function () {
      state.showMappingDrawer = !state.showMappingDrawer;
      renderWizardStep3();
    };
    if (state.showMappingDrawer) bindExcelMappingEvents();

    document.getElementById("btnReconcile").onclick = async function () {
      try {
        state.activeSet = await req("/api/teacher/sets/" + encodeURIComponent(set.id) + "/reconcile", { method: "POST" });
        renderWizardStep3();
        window.AppUI.toast("Đã đối chiếu lại với file Excel.", "ok");
      } catch (err) { window.AppUI.toast(err.message, "err"); }
    };

    var pubBtn = document.getElementById("btnPublishSet");
    if (pubBtn) pubBtn.onclick = async function () {
      try {
        state.activeSet = await req("/api/teacher/sets/" + encodeURIComponent(set.id) + "/publish", { method: "POST" });
        renderWizardStep3();
        window.AppUI.toast("Đã xuất bản website ôn tập thành công!", "ok");
      } catch (err) { window.AppUI.toast(err.message, "err"); }
    };

    var openStu = document.getElementById("btnOpenStudentPub");
    if (openStu) openStu.onclick = function () { window.AppUI.openStudentIntro(set.id); };

    document.getElementById("btnSaveMeta").onclick = saveSetChanges;
    document.getElementById("btnAddQManual").onclick = function () { openQuestionEditor(null); };

    getRoot().querySelectorAll("[data-flt]").forEach(function (b) {
      b.onclick = function () {
        state.filterStatus = b.getAttribute("data-flt");
        renderWizardStep3();
      };
    });

    getRoot().querySelectorAll("[data-qact]").forEach(function (b) {
      b.onclick = async function () {
        var act = b.getAttribute("data-qact");
        var qid = b.getAttribute("data-qid");
        var q = questions.find(function (x) { return x.id === qid; });
        if (!q) return;
        if (act === "edit") openQuestionEditor(q);
        else if (act === "confirm") {
          q.teacherConfirmed = true;
          await saveQuestionsSilent();
        } else if (act === "delete") {
          if (confirm("Xóa câu hỏi " + q.code + "?")) {
            set.questions = set.questions.filter(function (x) { return x.id !== qid; });
            await saveQuestionsSilent();
          }
        }
      };
    });
  }

  function renderExcelMappingPanel(set) {
    var sheets = (set.excelData && set.excelData.sheets) ? set.excelData.sheets : [];
    if (sheets.length === 0) return '<div class="card"><div class="alert alert-warn">Không có dữ liệu sheet Excel để ánh xạ.</div></div>';

    var html = '<div class="card"><h3>Tùy Chỉnh Ánh Xạ Sheet &amp; Cột Excel</h3><p style="color:var(--slate-600);">Chọn vai trò của từng sheet và vị trí cột Mã câu, Đáp án, Giải thích nếu file Excel của bạn khác mẫu chuẩn.</p>';
    sheets.forEach(function (sh, idx) {
      if (sh.detectedRole === "empty") return;
      var headers = sh.headers || [];
      var cm = sh.columnMap || {};
      var makeOpts = function (selectedCol) {
        var o = '<option value="-1">-- Không dùng --</option>';
        headers.forEach(function (h, cIdx) {
          o += '<option value="' + cIdx + '"' + (selectedCol === cIdx ? " selected" : "") + '>Cột ' + (cIdx + 1) + ': ' + E(h || "(Trống)") + '</option>';
        });
        return o;
      };
      html +=
        '<div style="border:1px solid var(--slate-200);border-radius:8px;padding:14px;margin-bottom:12px;" data-map-sheet="' + E(sh.name) + '">' +
        '  <strong>Sheet: ' + E(sh.name) + '</strong>' +
        '  <div class="grid-4" style="margin-top:10px;">' +
        '    <div class="form-group"><label>Loại dữ liệu</label><select class="form-control map-role">' +
        '      <option value="instructions"' + (sh.detectedRole === "instructions" ? " selected" : "") + '>Hướng dẫn (Bỏ qua)</option>' +
        '      <option value="mcq"' + (sh.detectedRole === "mcq" ? " selected" : "") + '>Trắc nghiệm</option>' +
        '      <option value="true_false"' + (sh.detectedRole === "true_false" ? " selected" : "") + '>Đúng / Sai</option>' +
        '      <option value="short_answer"' + (sh.detectedRole === "short_answer" ? " selected" : "") + '>Trả lời ngắn</option>' +
        '      <option value="fill_blank"' + (sh.detectedRole === "fill_blank" ? " selected" : "") + '>Điền khuyết</option>' +
        '      <option value="matching"' + (sh.detectedRole === "matching" ? " selected" : "") + '>Ghép nối</option>' +
        '      <option value="ordering"' + (sh.detectedRole === "ordering" ? " selected" : "") + '>Sắp xếp</option>' +
        '      <option value="essay"' + (sh.detectedRole === "essay" ? " selected" : "") + '>Tự luận</option>' +
        '      <option value="generic"' + (sh.detectedRole === "generic" ? " selected" : "") + '>Tổng quát</option>' +
        '    </select></div>' +
        '    <div class="form-group"><label>Cột Mã câu / STT</label><select class="form-control map-col" data-key="code">' + makeOpts(cm.code !== undefined ? cm.code : -1) + '</select></div>' +
        '    <div class="form-group"><label>Cột Đáp án</label><select class="form-control map-col" data-key="answer">' + makeOpts(cm.answer !== undefined ? cm.answer : -1) + '</select></div>' +
        '    <div class="form-group"><label>Cột Giải thích</label><select class="form-control map-col" data-key="explanation">' + makeOpts(cm.explanation !== undefined ? cm.explanation : -1) + '</select></div>' +
        '  </div>' +
        '</div>';
    });
    html += '<button class="btn btn-primary" id="btnApplyMapping">Áp dụng ánh xạ &amp; Đối chiếu lại</button></div>';
    return html;
  }

  function bindExcelMappingEvents() {
    var btn = document.getElementById("btnApplyMapping");
    if (!btn) return;
    btn.onclick = async function () {
      var sheetsPayload = [];
      getRoot().querySelectorAll("[data-map-sheet]").forEach(function (box) {
        var name = box.getAttribute("data-map-sheet");
        var role = box.querySelector(".map-role").value;
        var columnMap = {};
        box.querySelectorAll(".map-col").forEach(function (sel) {
          var v = parseInt(sel.value, 10);
          if (v >= 0) columnMap[sel.getAttribute("data-key")] = v;
        });
        sheetsPayload.push({ name: name, detectedRole: role, columnMap: columnMap });
      });
      try {
        state.activeSet = await req("/api/teacher/sets/" + encodeURIComponent(state.activeSet.id) + "/remap-excel", {
          method: "POST",
          jsonBody: { sheets: sheetsPayload }
        });
        state.showMappingDrawer = false;
        renderWizardStep3();
        window.AppUI.toast("Đã cập nhật ánh xạ và đối chiếu lại!", "ok");
      } catch (err) { window.AppUI.toast(err.message, "err"); }
    };
  }

  async function saveSetChanges() {
    var set = state.activeSet;
    var payload = {
      title: document.getElementById("edTitle").value,
      subject: document.getElementById("edSubject").value,
      grade: document.getElementById("edGrade").value,
      settings: {
        allowPractice: document.getElementById("cfgPractice").checked,
        allowExam: document.getElementById("cfgExam").checked,
        shuffleQuestions: document.getElementById("cfgShuffleQ").checked,
        shuffleOptions: document.getElementById("cfgShuffleOpt").checked,
        showExplanationInPractice: document.getElementById("cfgShowExp").checked,
        showAnswerAfterSubmitInExam: document.getElementById("cfgShowAfter").checked
      }
    };
    try {
      state.activeSet = await req("/api/teacher/sets/" + encodeURIComponent(set.id), { method: "PUT", jsonBody: payload });
      renderWizardStep3();
      window.AppUI.toast("Đã lưu thông tin bộ đề.", "ok");
    } catch (err) { window.AppUI.toast(err.message, "err"); }
  }

  async function saveQuestionsSilent() {
    var set = state.activeSet;
    try {
      state.activeSet = await req("/api/teacher/sets/" + encodeURIComponent(set.id), {
        method: "PUT",
        jsonBody: { questions: set.questions }
      });
      renderWizardStep3();
      window.AppUI.toast("Đã cập nhật câu hỏi.", "ok");
    } catch (err) { window.AppUI.toast(err.message, "err"); }
  }

  function openQuestionEditor(existingQ) {
    var isNew = !existingQ;
    var q = existingQ ? JSON.parse(JSON.stringify(existingQ)) : {
      id: "",
      code: "Q" + String((state.activeSet.questions || []).length + 1).padStart(3, "0"),
      topic: (state.activeSet.topics && state.activeSet.topics[0]) || "Nội dung chung",
      type: "mcq_single",
      sharedContext: "",
      prompt: "",
      options: [{ key: "A", text: "" }, { key: "B", text: "" }, { key: "C", text: "" }, { key: "D", text: "" }],
      subItems: [],
      correctAnswer: "",
      acceptableAnswers: [],
      explanation: "",
      keyPoints: "",
      maxScore: 1
    };

    var optText = (q.options || []).map(function (o) { return o.key + ". " + o.text; }).join("\n");
    var subText = (q.subItems || []).map(function (s) {
      if (q.type === "matching") return s.text + " => " + (s.rightText || s.correctAnswer || "");
      if (q.type === "ordering") return (s.orderIndex || "") + ". " + s.text;
      if (q.type === "fill_blank") return s.key + " => " + (s.correctAnswer || "");
      return s.key + ") " + s.text + " => " + (s.correctAnswer || "");
    }).join("\n");

    var bodyHtml =
      '<div class="grid-3">' +
      '  <div class="form-group"><label>Mã câu</label><input id="qeCode" class="form-control" value="' + E(q.code) + '"></div>' +
      '  <div class="form-group"><label>Chủ đề</label><input id="qeTopic" class="form-control" value="' + E(q.topic) + '"></div>' +
      '  <div class="form-group"><label>Dạng câu hỏi</label><select id="qeType" class="form-control">' +
      '    <option value="mcq_single"' + (q.type === "mcq_single" ? " selected" : "") + '>Trắc nghiệm (1 đáp án)</option>' +
      '    <option value="mcq_multi"' + (q.type === "mcq_multi" ? " selected" : "") + '>Trắc nghiệm (nhiều đáp án)</option>' +
      '    <option value="true_false"' + (q.type === "true_false" ? " selected" : "") + '>Đúng / Sai</option>' +
      '    <option value="short_answer"' + (q.type === "short_answer" ? " selected" : "") + '>Trả lời ngắn</option>' +
      '    <option value="fill_blank"' + (q.type === "fill_blank" ? " selected" : "") + '>Điền khuyết</option>' +
      '    <option value="matching"' + (q.type === "matching" ? " selected" : "") + '>Ghép nối</option>' +
      '    <option value="ordering"' + (q.type === "ordering" ? " selected" : "") + '>Sắp xếp</option>' +
      '    <option value="essay"' + (q.type === "essay" ? " selected" : "") + '>Tự luận</option>' +
      '    <option value="special"' + (q.type === "special" ? " selected" : "") + '>Dạng đặc biệt</option>' +
      '  </select></div>' +
      '</div>' +
      '<div class="form-group"><label>Dữ kiện chung / Đoạn văn / Bảng biểu (nếu có)</label><textarea id="qeShared" class="form-control">' + E(q.sharedContext || "") + '</textarea></div>' +
      '<div class="form-group"><label>Nội dung câu hỏi (dùng {{1}}, {{2}} cho chỗ trống điền khuyết)</label><textarea id="qePrompt" class="form-control">' + E(q.prompt || "") + '</textarea></div>' +
      '<div class="form-group"><label>Các phương án trắc nghiệm (mỗi dòng 1 phương án dạng A. Nội dung)</label><textarea id="qeOptions" class="form-control">' + E(optText) + '</textarea></div>' +
      '<div class="form-group"><label>Các ý thành phần / Cặp ghép / Bước sắp xếp / Chỗ trống (mỗi dòng: a) Nội dung => Đáp án)</label><textarea id="qeSubItems" class="form-control">' + E(subText) + '</textarea></div>' +
      '<div class="grid-2">' +
      '  <div class="form-group"><label>Đáp án đúng chính thức</label><input id="qeCorrect" class="form-control" value="' + E(q.correctAnswer || "") + '" placeholder="vd: A hoặc B,D hoặc 25"></div>' +
      '  <div class="form-group"><label>Đáp án tương đương (cách nhau bởi ;)</label><input id="qeEquiv" class="form-control" value="' + E((q.acceptableAnswers || []).join("; ")) + '"></div>' +
      '</div>' +
      '<div class="grid-2">' +
      '  <div class="form-group"><label>Giải thích / Lời giải</label><textarea id="qeExp" class="form-control">' + E(q.explanation || "") + '</textarea></div>' +
      '  <div class="form-group"><label>Ý chính tự luận &amp; Điểm tối đa</label><textarea id="qeKeys" class="form-control" placeholder="Ý chính...">' + E(q.keyPoints || "") + '</textarea><input id="qeMaxScore" type="number" step="0.25" class="form-control" style="margin-top:6px;" value="' + (q.maxScore || 1) + '"></div>' +
      '</div>';

    window.AppUI.openModal(
      isNew ? "Thêm Câu Hỏi Mới" : "Chỉnh Sửa Câu Hỏi " + E(q.code),
      bodyHtml,
      '<button class="btn btn-outline" id="qeCancel">Hủy</button>' +
      '<button class="btn btn-primary" id="qeSave">Lưu &amp; Xác nhận câu hỏi</button>'
    );

    document.getElementById("qeCancel").onclick = window.AppUI.closeModal;
    document.getElementById("qeSave").onclick = async function () {
      q.code = document.getElementById("qeCode").value.trim() || q.code;
      q.topic = document.getElementById("qeTopic").value.trim() || "Chung";
      q.type = document.getElementById("qeType").value;
      q.sharedContext = document.getElementById("qeShared").value.trim();
      q.prompt = document.getElementById("qePrompt").value.trim();
      q.correctAnswer = document.getElementById("qeCorrect").value.trim();
      q.acceptableAnswers = document.getElementById("qeEquiv").value.split(";").map(function (s) { return s.trim(); }).filter(Boolean);
      q.explanation = document.getElementById("qeExp").value.trim();
      q.keyPoints = document.getElementById("qeKeys").value.trim();
      q.maxScore = parseFloat(document.getElementById("qeMaxScore").value) || 1;

      // Parse options
      q.options = [];
      document.getElementById("qeOptions").value.split(/\r?\n/).forEach(function (line) {
        var m = line.trim().match(/^([A-H])[\.\)]\s*(.+)$/);
        if (m) q.options.push({ key: m[1].toUpperCase(), text: m[2].trim() });
      });

      // Parse subItems
      q.subItems = [];
      var subLines = document.getElementById("qeSubItems").value.split(/\r?\n/).filter(function (l) { return l.trim().length > 0; });
      subLines.forEach(function (line, idx) {
        var parts = line.split("=>");
        var leftPart = parts[0].trim();
        var rightPart = parts[1] ? parts[1].trim() : "";
        if (q.type === "matching") {
          q.subItems.push({ key: String(idx + 1), text: leftPart, rightText: rightPart, correctAnswer: rightPart });
        } else if (q.type === "ordering") {
          var om = leftPart.match(/^(\d+)[\.\)]\s*(.+)$/);
          q.subItems.push({ key: "s" + (idx + 1), text: om ? om[2].trim() : leftPart, orderIndex: om ? parseInt(om[1], 10) : (idx + 1) });
        } else if (q.type === "fill_blank") {
          q.subItems.push({ key: leftPart.replace(/[^\d]/g, "") || String(idx + 1), text: "Vị trí " + (idx + 1), correctAnswer: rightPart });
        } else {
          var tm = leftPart.match(/^([a-d])[\.\)]\s*(.+)$/i);
          q.subItems.push({ key: tm ? tm[1].toLowerCase() : String.fromCharCode(97 + idx), text: tm ? tm[2].trim() : leftPart, correctAnswer: rightPart });
        }
      });

      q.excelFoundAnswer = q.correctAnswer || (q.subItems.length ? q.subItems.map(function (s) { return s.key + ":" + (s.correctAnswer || s.rightText || s.text); }).join(" | ") : "");
      q.matchStatus = "matched";
      q.teacherConfirmed = true;
      q.statusDetail = "Giáo viên đã chỉnh sửa & xác nhận.";

      if (isNew) {
        q.id = "q_manual_" + Date.now();
        state.activeSet.questions.push(q);
      } else {
        var idx = state.activeSet.questions.findIndex(function (x) { return x.id === q.id; });
        if (idx >= 0) state.activeSet.questions[idx] = q;
      }

      window.AppUI.closeModal();
      await saveQuestionsSilent();
    };
  }

  async function openStatsModal(setId) {
    try {
      var data = await req("/api/teacher/sets/" + encodeURIComponent(setId) + "/attempts");
      var attempts = data.attempts || [];
      var stats = data.stats || {};
      var tok = encodeURIComponent(window.Api.getToken());

      var wrongHtml = "";
      if (stats.frequentWrongQuestions && stats.frequentWrongQuestions.length > 0) {
        wrongHtml = '<h4>Câu Hỏi Học Sinh Thường Trả Lời Sai</h4><div class="table-wrap"><table class="data-table"><thead><tr><th>Mã</th><th>Nội dung</th><th>Số lần sai</th><th>Tỷ lệ sai</th></tr></thead><tbody>';
        stats.frequentWrongQuestions.slice(0, 10).forEach(function (w) {
          wrongHtml += '<tr><td><strong>' + E(w.code) + '</strong></td><td>' + E((w.prompt || "").slice(0, 90)) + '</td><td>' + w.wrongCount + '/' + w.attemptCount + '</td><td><span class="badge badge-red">' + w.wrongRatePercent + '%</span></td></tr>';
        });
        wrongHtml += '</tbody></table></div>';
      }

      var attHtml = attempts.length === 0
        ? '<div class="alert alert-info">Chưa có học sinh nào nộp bài trong bộ đề này.</div>'
        : '<div class="table-wrap"><table class="data-table"><thead><tr><th>Học sinh</th><th>Lớp</th><th>Chế độ</th><th>Đúng</th><th>Sai</th><th>Điểm (/10)</th></tr></thead><tbody>' +
          attempts.slice(0, 30).map(function (a) {
            return '<tr><td>' + E(a.studentName) + '</td><td>' + E(a.studentClass || "—") + '</td><td>' + (a.mode === "exam" ? "Kiểm tra" : "Luyện tập") + '</td><td>' + a.correctCount + '</td><td>' + a.wrongCount + '</td><td><strong>' + a.scoreOutOfTen + '</strong></td></tr>';
          }).join("") +
          '</tbody></table></div>';

      window.AppUI.openModal(
        "Thống Kê Kết Quả & Xuất Dữ Liệu",
        '<div class="grid-2" style="margin-bottom:16px;">' +
        '  <div class="stat-card"><div class="stat-value">' + (stats.attemptCount || 0) + '</div><div class="stat-label">Tổng lượt nộp bài</div></div>' +
        '  <div class="stat-card"><div class="stat-value">' + (stats.averageScore || 0) + ' / 10</div><div class="stat-label">Điểm trung bình</div></div>' +
        '</div>' +
        wrongHtml +
        '<h4 style="margin-top:16px;">Lịch Sử Nộp Bài Gần Đây</h4>' + attHtml,
        '<a class="btn btn-outline" href="/api/teacher/sets/' + encodeURIComponent(setId) + '/export-questions?token=' + tok + '">Xuất Câu Hỏi (.xlsx)</a>' +
        '<a class="btn btn-primary" href="/api/teacher/sets/' + encodeURIComponent(setId) + '/export-results?token=' + tok + '">Xuất Kết Quả (.xlsx)</a>' +
        '<button class="btn btn-outline" id="stClose">Đóng</button>'
      );
      document.getElementById("stClose").onclick = window.AppUI.closeModal;
    } catch (err) {
      window.AppUI.toast(err.message, "err");
    }
  }

  window.TeacherUI = {
    render: renderTeacherPortal
  };
})(window);
