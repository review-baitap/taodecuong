(function (window) {
  var E = function (s) { return window.Api.escHtml(s); };
  var req = function (u, o) { return window.Api.request(u, o); };

  var state = {
    view: "catalog", // "catalog" | "intro" | "quiz" | "result"
    sets: [],
    searchQuery: "",
    introSet: null,
    introStats: null,
    exam: null,          // loaded exam payload
    questions: [],       // active (possibly shuffled or wrong-only) questions
    currentIndex: 0,
    answers: {},         // qid -> { answer, multiAnswers, subAnswers, orderedItems }
    bookmarks: {},       // qid -> true
    practiceChecked: {}, // qid -> GradedQuestionResult (in practice mode)
    elapsedSeconds: 0,
    timerHandle: null,
    lastAttemptResult: null
  };

  function getRoot() {
    return document.getElementById("mainView");
  }

  function stopTimer() {
    if (state.timerHandle) {
      clearInterval(state.timerHandle);
      state.timerHandle = null;
    }
  }

  function startTimer() {
    stopTimer();
    state.timerHandle = setInterval(function () {
      state.elapsedSeconds++;
      var el = document.getElementById("quizTimerText");
      if (el) el.textContent = formatTime(state.elapsedSeconds);
    }, 1000);
  }

  function formatTime(sec) {
    var m = Math.floor(sec / 60);
    var s = sec % 60;
    return String(m).padStart(2, "0") + ":" + String(s).padStart(2, "0");
  }

  function progressKey(setId, mode) {
    return "eduprep_progress_" + setId + "_" + mode;
  }

  function saveProgress() {
    if (!state.exam) return;
    try {
      localStorage.setItem(progressKey(state.exam.id, state.exam.mode), JSON.stringify({
        currentIndex: state.currentIndex,
        answers: state.answers,
        bookmarks: state.bookmarks,
        practiceChecked: state.practiceChecked,
        elapsedSeconds: state.elapsedSeconds,
        savedAt: Date.now()
      }));
    } catch (e) {}
  }

  function loadSavedProgress(setId, mode) {
    try {
      var raw = localStorage.getItem(progressKey(setId, mode));
      return raw ? JSON.parse(raw) : null;
    } catch (e) {
      return null;
    }
  }

  function clearSavedProgress(setId, mode) {
    try {
      localStorage.removeItem(progressKey(setId, mode));
    } catch (e) {}
  }

  async function renderCatalog() {
    stopTimer();
    state.view = "catalog";
    var root = getRoot();
    root.innerHTML = '<div class="loading-box">Đang tải danh sách môn học ôn tập...</div>';
    try {
      var data = await req("/api/student/sets");
      state.sets = data.sets || [];
      drawCatalog();
    } catch (err) {
      root.innerHTML = '<div class="alert alert-err">' + E(err.message) + '</div>';
    }
  }

  function drawCatalog() {
    var q = (state.searchQuery || "").trim().toLowerCase();
    var filtered = state.sets.filter(function (s) {
      if (!q) return true;
      return (s.title || "").toLowerCase().indexOf(q) >= 0 ||
             (s.subject || "").toLowerCase().indexOf(q) >= 0 ||
             (s.grade || "").toLowerCase().indexOf(q) >= 0;
    });

    var cardsHtml = "";
    if (filtered.length === 0) {
      cardsHtml =
        '<div class="card" style="text-align:center;padding:40px 20px;">' +
        '  <h3>Chưa có bộ đề ôn tập nào được xuất bản</h3>' +
        '  <p style="color:var(--slate-600);">Giáo viên có thể vào <strong>Khu Vực Giáo Viên</strong> để tải đề cương, đối chiếu Excel và xuất bản bộ đề.</p>' +
        '  <button class="btn btn-primary" id="btnGoTeacherEmpty">Mở Khu Vực Giáo Viên</button>' +
        '</div>';
    } else {
      cardsHtml = '<div class="grid-3">';
      filtered.forEach(function (s) {
        var topicsHtml = (s.topics || []).slice(0, 3).map(function (t) {
          return '<span class="badge badge-slate" style="margin:2px;">' + E(t) + '</span>';
        }).join("");
        cardsHtml +=
          '<div class="card card-blue" style="display:flex;flex-direction:column;justify-content:space-between;">' +
          '  <div>' +
          '    <div style="display:flex;justify-content:space-between;gap:8px;align-items:center;margin-bottom:8px;">' +
          '      <span class="badge badge-blue">' + E(s.subject) + '</span>' +
          (s.grade ? '<span class="badge badge-slate">' + E(s.grade) + '</span>' : '') +
          '    </div>' +
          '    <h3 style="margin:6px 0 8px 0;">' + E(s.title) + '</h3>' +
          '    <div style="color:var(--slate-600);font-size:0.95rem;margin-bottom:10px;"><strong>' + s.questionCount + '</strong> câu hỏi &bull; <strong>' + s.sectionCount + '</strong> dạng bài</div>' +
          '    <div style="margin-bottom:14px;">' + topicsHtml + '</div>' +
          '  </div>' +
          '  <button class="btn btn-primary" style="width:100%;" data-open-intro="' + E(s.id) + '">Xem Đề Cương &amp; Ôn Tập &rarr;</button>' +
          '</div>';
      });
      cardsHtml += '</div>';
    }

    getRoot().innerHTML =
      '<div class="hero-banner">' +
      '  <h1>Hệ Thống Ôn Tập Trực Tuyến Chuẩn Đề Cương</h1>' +
      '  <p>Luyện tập tương tác đa dạng bài tập, phản hồi tức thì, thống kê tiến độ và chấm điểm kiểm tra tự động.</p>' +
      '</div>' +
      '<div class="card">' +
      '  <div class="section-header">' +
      '    <h2>Danh Mục Môn Học Đang Mở</h2>' +
      '    <input id="stuSearch" class="form-control" style="max-width:320px;" value="' + E(state.searchQuery) + '" placeholder="Tìm theo môn, khối lớp, tên đề..." />' +
      '  </div>' +
      cardsHtml +
      '</div>';

    var searchEl = document.getElementById("stuSearch");
    if (searchEl) {
      searchEl.oninput = function () {
        state.searchQuery = this.value;
        drawCatalog();
      };
    }
    var emptyBtn = document.getElementById("btnGoTeacherEmpty");
    if (emptyBtn) emptyBtn.onclick = function () { window.AppUI.switchToTeacher(); };

    getRoot().querySelectorAll("[data-open-intro]").forEach(function (btn) {
      btn.onclick = function () { openIntro(btn.getAttribute("data-open-intro")); };
    });
  }

  async function openIntro(setId) {
    stopTimer();
    state.view = "intro";
    var root = getRoot();
    root.innerHTML = '<div class="loading-box">Đang tải thông tin môn học...</div>';
    try {
      var listData = await req("/api/student/sets");
      var found = (listData.sets || []).find(function (x) { return x.id === setId; });
      if (!found) {
        root.innerHTML = '<div class="alert alert-err">Không tìm thấy bộ đề ôn tập này.</div>';
        return;
      }
      state.introSet = found;
      state.introStats = await req("/api/student/sets/" + encodeURIComponent(setId) + "/stats");
      drawIntro();
    } catch (err) {
      root.innerHTML = '<div class="alert alert-err">' + E(err.message) + '</div>';
    }
  }

  function drawIntro() {
    var s = state.introSet;
    var st = state.introStats || {};
    var cfg = s.settings || {};
    var savedPractice = loadSavedProgress(s.id, "practice");
    var savedExam = loadSavedProgress(s.id, "exam");

    var savedName = "";
    var savedClass = "";
    try {
      savedName = localStorage.getItem("eduprep_student_name") || "";
      savedClass = localStorage.getItem("eduprep_student_class") || "";
    } catch (e) {}

    var topicsHtml = (s.topics || []).map(function (t) {
      return '<span class="badge badge-blue" style="margin:3px;">' + E(t) + '</span>';
    }).join("") || '<span class="badge badge-slate">Tổng hợp</span>';

    var wrongSummary = "";
    if (st.frequentWrongQuestions && st.frequentWrongQuestions.length > 0) {
      wrongSummary =
        '<div class="card">' +
        '  <h3>Những Câu Học Sinh Thường Trả Lời Sai</h3>' +
        '  <div class="table-wrap"><table class="data-table"><thead><tr><th>Mã</th><th>Chủ đề</th><th>Nội dung</th><th>Tỷ lệ sai</th></tr></thead><tbody>' +
        st.frequentWrongQuestions.slice(0, 5).map(function (w) {
          return '<tr><td><strong>' + E(w.code) + '</strong></td><td>' + E(w.topic) + '</td><td>' + E((w.prompt || "").slice(0, 100)) + '</td><td><span class="badge badge-red">' + w.wrongRatePercent + '%</span></td></tr>';
        }).join("") +
        '  </tbody></table></div>' +
        '</div>';
    }

    getRoot().innerHTML =
      '<div style="margin-bottom:14px;"><button class="btn btn-outline btn-sm" id="btnBackCatalog">&larr; Danh sách môn học</button></div>' +
      '<div class="card card-blue">' +
      '  <div style="display:flex;gap:8px;flex-wrap:wrap;margin-bottom:10px;">' +
      '    <span class="badge badge-blue">' + E(s.subject) + '</span>' +
      (s.grade ? '<span class="badge badge-slate">' + E(s.grade) + '</span>' : '') +
      (cfg.shuffleQuestions ? '<span class="badge badge-amber">Có xáo trộn câu hỏi</span>' : '') +
      '  </div>' +
      '  <h1 style="margin:6px 0 10px 0;">' + E(s.title) + '</h1>' +
      '  <div class="grid-4" style="margin:16px 0;">' +
      '    <div class="stat-card"><div class="stat-value">' + s.questionCount + '</div><div class="stat-label">Tổng số câu hỏi</div></div>' +
      '    <div class="stat-card"><div class="stat-value">' + s.sectionCount + '</div><div class="stat-label">Số phần / Dạng bài</div></div>' +
      '    <div class="stat-card"><div class="stat-value">' + (st.attemptCount || 0) + '</div><div class="stat-label">Lượt đã ôn tập</div></div>' +
      '    <div class="stat-card"><div class="stat-value">' + (st.averageScore || 0) + '</div><div class="stat-label">Điểm trung bình (/10)</div></div>' +
      '  </div>' +
      '  <div style="margin-bottom:18px;"><strong>Chủ đề ôn tập:</strong><div style="margin-top:6px;">' + topicsHtml + '</div></div>' +
      '  <div class="grid-2">' +
      '    <div class="form-group"><label>Họ và tên học sinh (tùy chọn)</label><input id="stuNameIn" class="form-control" value="' + E(savedName) + '" placeholder="Ví dụ: Nguyễn Văn An"></div>' +
      '    <div class="form-group"><label>Lớp (tùy chọn)</label><input id="stuClassIn" class="form-control" value="' + E(savedClass) + '" placeholder="Ví dụ: 10A1"></div>' +
      '  </div>' +
      '  <div class="grid-2" style="margin-top:8px;">' +
      (cfg.allowPractice !== false
        ? '<div class="card" style="margin:0;border-color:var(--blue-400);">' +
          '  <h3>Chế Độ Luyện Tập</h3>' +
          '  <p style="color:var(--slate-600);">Trả lời từng câu, nhận phản hồi đúng/sai ngay lập tức kèm âm thanh, xem giải thích và làm lại câu sai.</p>' +
          '  <div style="display:flex;gap:8px;flex-wrap:wrap;">' +
          '    <button class="btn btn-primary" id="btnStartPractice">Bắt Đầu Ôn Tập (Luyện Tập)</button>' +
          (savedPractice ? '<button class="btn btn-outline" id="btnResumePractice">Tiếp tục bài đang làm</button>' : '') +
          '  </div>' +
          '</div>'
        : '') +
      (cfg.allowExam !== false
        ? '<div class="card" style="margin:0;border-color:var(--green-700);">' +
          '  <h3>Chế Độ Kiểm Tra</h3>' +
          '  <p style="color:var(--slate-600);">Hoàn thành toàn bộ bài thi rồi mới nộp. Không tiết lộ đáp án trước khi nộp bài, tự động chấm điểm (/10).</p>' +
          '  <div style="display:flex;gap:8px;flex-wrap:wrap;">' +
          '    <button class="btn btn-success" id="btnStartExam">Bắt Đầu Làm Bài Kiểm Tra</button>' +
          (savedExam ? '<button class="btn btn-outline" id="btnResumeExam">Tiếp tục bài kiểm tra</button>' : '') +
          '  </div>' +
          '</div>'
        : '') +
      '  </div>' +
      '</div>' +
      wrongSummary;

    document.getElementById("btnBackCatalog").onclick = renderCatalog;
    var bp = document.getElementById("btnStartPractice");
    if (bp) bp.onclick = function () { startSession(s.id, "practice", false); };
    var rp = document.getElementById("btnResumePractice");
    if (rp) rp.onclick = function () { startSession(s.id, "practice", true); };
    var be = document.getElementById("btnStartExam");
    if (be) be.onclick = function () { startSession(s.id, "exam", false); };
    var re = document.getElementById("btnResumeExam");
    if (re) re.onclick = function () { startSession(s.id, "exam", true); };
  }

  function shuffleArray(arr) {
    var copy = arr.slice();
    for (var i = copy.length - 1; i > 0; i--) {
      var j = Math.floor(Math.random() * (i + 1));
      var tmp = copy[i];
      copy[i] = copy[j];
      copy[j] = tmp;
    }
    return copy;
  }

  async function startSession(setId, mode, resumeSaved) {
    var nameEl = document.getElementById("stuNameIn");
    var clsEl = document.getElementById("stuClassIn");
    if (nameEl) {
      try { localStorage.setItem("eduprep_student_name", nameEl.value.trim()); } catch (e) {}
    }
    if (clsEl) {
      try { localStorage.setItem("eduprep_student_class", clsEl.value.trim()); } catch (e) {}
    }

    try {
      var payload = await req("/api/student/sets/" + encodeURIComponent(setId) + "?mode=" + encodeURIComponent(mode));
      state.exam = payload;
      var qs = (payload.questions || []).slice();
      var cfg = payload.settings || {};

      if (!resumeSaved && cfg.shuffleQuestions) {
        qs = shuffleArray(qs);
      }
      if (!resumeSaved && cfg.shuffleOptions) {
        qs.forEach(function (q) {
          if (q.options && q.options.length > 1) {
            q.options = shuffleArray(q.options);
          }
        });
      }

      state.questions = qs;
      state.currentIndex = 0;
      state.answers = {};
      state.bookmarks = {};
      state.practiceChecked = {};
      state.elapsedSeconds = 0;

      if (resumeSaved) {
        var saved = loadSavedProgress(setId, mode);
        if (saved) {
          state.currentIndex = Math.min(saved.currentIndex || 0, Math.max(0, qs.length - 1));
          state.answers = saved.answers || {};
          state.bookmarks = saved.bookmarks || {};
          state.practiceChecked = saved.practiceChecked || {};
          state.elapsedSeconds = saved.elapsedSeconds || 0;
        }
      } else {
        clearSavedProgress(setId, mode);
      }

      state.view = "quiz";
      startTimer();
      renderQuizWorkspace();
    } catch (err) {
      window.AppUI.toast(err.message, "err");
    }
  }

  function isQuestionAnswered(q) {
    var a = state.answers[q.id];
    if (!a) return false;
    if (q.type === "mcq_multi") return (a.multiAnswers && a.multiAnswers.length > 0);
    if (q.type === "true_false" || q.type === "fill_blank" || q.type === "matching") {
      return a.subAnswers && Object.keys(a.subAnswers).some(function (k) { return String(a.subAnswers[k] || "").trim().length > 0; });
    }
    if (q.type === "ordering") return (a.orderedItems && a.orderedItems.length > 0);
    return String(a.answer || "").trim().length > 0;
  }

  function renderQuizWorkspace() {
    var ex = state.exam;
    var qs = state.questions;
    if (!qs || qs.length === 0) {
      getRoot().innerHTML = '<div class="alert alert-warn">Bộ đề không có câu hỏi nào.</div>';
      return;
    }

    var idx = Math.max(0, Math.min(state.currentIndex, qs.length - 1));
    state.currentIndex = idx;
    var q = qs[idx];

    var answeredCount = qs.filter(isQuestionAnswered).length;
    var unansweredCount = qs.length - answeredCount;
    var flaggedCount = qs.filter(function (x) { return !!state.bookmarks[x.id]; }).length;
    var pct = Math.round((answeredCount / qs.length) * 100);

    var navHtml = qs.map(function (item, i) {
      var cls = ["q-nav-btn"];
      if (i === idx) cls.push("current");
      var chk = state.practiceChecked[item.id];
      if (ex.mode === "practice" && chk) {
        if (chk.isCorrect) cls.push("correct");
        else if (!chk.isPendingManual) cls.push("wrong");
        else cls.push("answered");
      } else if (isQuestionAnswered(item)) {
        cls.push("answered");
      }
      if (state.bookmarks[item.id]) cls.push("flagged");
      return '<button type="button" class="' + cls.join(" ") + '" data-nav-idx="' + i + '">' + (i + 1) + '</button>';
    }).join("");

    var isFlagged = !!state.bookmarks[q.id];
    var mediaHtml = "";
    if (q.media && q.media.length > 0) {
      mediaHtml = '<div class="question-media">' +
        q.media.map(function (m) {
          return '<img src="' + E(m.url) + '" alt="' + E(m.caption || "Hình minh họa") + '" />';
        }).join("") + '</div>';
    }

    var sharedHtml = q.sharedContext
      ? '<div class="shared-context-box"><strong>Dữ kiện chung:</strong><br>' + window.Api.renderAcademicText(q.sharedContext) + '</div>'
      : '';

    var bodyHtml = renderQuestionInteractiveBody(q);
    var feedbackHtml = renderPracticeFeedback(q);

    getRoot().innerHTML =
      '<div class="card" style="padding:14px 20px;margin-bottom:18px;">' +
      '  <div style="display:flex;justify-content:space-between;align-items:center;gap:12px;flex-wrap:wrap;">' +
      '    <div>' +
      '      <strong>' + E(ex.title) + '</strong> ' +
      '      <span class="badge ' + (ex.mode === "exam" ? "badge-green" : "badge-blue") + '">' + (ex.mode === "exam" ? "Chế độ Kiểm tra" : "Chế độ Luyện tập") + '</span>' +
      '    </div>' +
      '    <div style="display:flex;align-items:center;gap:10px;flex-wrap:wrap;">' +
      '      <span class="badge badge-slate">Thời gian: <span id="quizTimerText">' + formatTime(state.elapsedSeconds) + '</span></span>' +
      '      <button type="button" class="btn btn-outline btn-sm" id="btnQuitQuiz">Thoát ra</button>' +
      '      <button type="button" class="btn btn-success" id="btnSubmitQuiz">Nộp Bài &amp; Xem Kết Quả</button>' +
      '    </div>' +
      '  </div>' +
      '  <div style="margin-top:10px;">' +
      '    <div style="display:flex;justify-content:space-between;font-size:0.88rem;color:var(--slate-600);margin-bottom:4px;">' +
      '      <span>Tiến độ: <strong>' + answeredCount + '/' + qs.length + '</strong> câu đã làm (' + pct + '%)</span>' +
      '      <span>Chưa làm: <strong>' + unansweredCount + '</strong> &bull; Đánh dấu xem lại: <strong>' + flaggedCount + '</strong></span>' +
      '    </div>' +
      '    <div class="progress-track"><div class="progress-fill" style="width:' + pct + '%;"></div></div>' +
      '  </div>' +
      '</div>' +
      '<div class="quiz-layout">' +
      '  <div>' +
      '    <div class="question-card">' +
      '      <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;margin-bottom:14px;flex-wrap:wrap;">' +
      '        <div style="display:flex;gap:8px;align-items:center;flex-wrap:wrap;">' +
      '          <span class="badge badge-blue">Câu ' + (idx + 1) + ' / ' + qs.length + ' (' + E(q.code) + ')</span>' +
      '          <span class="badge badge-slate">' + E(window.Api.typeLabel(q.type)) + '</span>' +
      (q.topic ? '<span class="badge badge-slate">' + E(q.topic) + '</span>' : '') +
      '        </div>' +
      '        <button type="button" class="btn btn-sm ' + (isFlagged ? "btn-primary" : "btn-outline") + '" id="btnBookmarkQ">' + (isFlagged ? "★ Đã đánh dấu xem lại" : "☆ Đánh dấu xem lại") + '</button>' +
      '      </div>' +
      sharedHtml +
      mediaHtml +
      bodyHtml +
      feedbackHtml +
      '      <div style="display:flex;justify-content:space-between;margin-top:22px;padding-top:16px;border-top:1px solid var(--slate-200);">' +
      '        <button type="button" class="btn btn-outline" id="btnPrevQ" ' + (idx === 0 ? "disabled" : "") + '>&larr; Câu trước</button>' +
      '        <button type="button" class="btn btn-primary" id="btnNextQ" ' + (idx === qs.length - 1 ? "disabled" : "") + '>Câu tiếp theo &rarr;</button>' +
      '      </div>' +
      '    </div>' +
      '  </div>' +
      '  <aside class="quiz-sidebar">' +
      '    <div class="card">' +
      '      <h4 style="margin-bottom:8px;">Danh Sách Câu Hỏi</h4>' +
      '      <div style="font-size:0.85rem;color:var(--slate-600);">Đã làm: ' + answeredCount + ' | Chưa làm: ' + unansweredCount + '</div>' +
      '      <div class="q-nav-grid">' + navHtml + '</div>' +
      '    </div>' +
      '  </aside>' +
      '</div>';

    bindQuizEvents(q);
  }

  function ensureAns(qid) {
    if (!state.answers[qid]) {
      state.answers[qid] = { answer: "", multiAnswers: [], subAnswers: {}, orderedItems: [] };
    }
    return state.answers[qid];
  }

  function renderQuestionInteractiveBody(q) {
    var a = ensureAns(q.id);
    var isPrac = state.exam.mode === "practice";
    var chk = state.practiceChecked[q.id];

    if (q.type === "fill_blank") {
      return renderFillBlankBody(q, a, isPrac);
    }

    var html = '<div class="question-prompt">' + window.Api.renderAcademicText(q.prompt) + '</div>';

    if (q.type === "mcq_single") {
      html += '<div class="option-list">';
      (q.options || []).forEach(function (op) {
        var selected = (a.answer === op.key);
        var cls = "option-item" + (selected ? " selected" : "");
        if (isPrac && chk) {
          if (op.key === chk.correctAnswerSummary) cls += " correct-opt";
          else if (selected && !chk.isCorrect) cls += " wrong-opt";
        }
        html +=
          '<button type="button" class="' + cls + '" data-mcq-single="' + E(op.key) + '">' +
          '  <span class="option-key">' + E(op.key) + '</span>' +
          '  <span>' + window.Api.renderAcademicText(op.text) + '</span>' +
          '</button>';
      });
      html += '</div>';
      return html;
    }

    if (q.type === "mcq_multi") {
      html += '<div class="option-list">';
      (q.options || []).forEach(function (op) {
        var selected = a.multiAnswers.indexOf(op.key) >= 0;
        html +=
          '<button type="button" class="option-item' + (selected ? " selected" : "") + '" data-mcq-multi="' + E(op.key) + '">' +
          '  <span class="option-key">' + (selected ? "✓" : E(op.key)) + '</span>' +
          '  <span><strong>' + E(op.key) + '.</strong> ' + window.Api.renderAcademicText(op.text) + '</span>' +
          '</button>';
      });
      html += '</div>';
      if (isPrac) html += '<div style="margin-top:14px;"><button type="button" class="btn btn-primary" id="btnCheckOne">Kiểm tra đáp án</button></div>';
      return html;
    }

    if (q.type === "true_false") {
      var subs = q.subItems || [];
      if (subs.length === 0) subs = [{ key: "a", text: "Nhận định trên là Đúng hay Sai?" }];
      subs.forEach(function (sub) {
        var cur = a.subAnswers[sub.key] || "";
        html +=
          '<div class="tf-row">' +
          '  <div><strong>' + E(sub.key) + ')</strong> ' + window.Api.renderAcademicText(sub.text) + '</div>' +
          '  <div class="tf-actions">' +
          '    <button type="button" class="tf-btn ' + (cur === "Đúng" ? "selected" : "") + '" data-tf-key="' + E(sub.key) + '" data-tf-val="Đúng">Đúng</button>' +
          '    <button type="button" class="tf-btn ' + (cur === "Sai" ? "selected" : "") + '" data-tf-key="' + E(sub.key) + '" data-tf-val="Sai">Sai</button>' +
          '  </div>' +
          '</div>';
      });
      if (isPrac) html += '<div style="margin-top:14px;"><button type="button" class="btn btn-primary" id="btnCheckOne">Kiểm tra đáp án</button></div>';
      return html;
    }

    if (q.type === "short_answer") {
      html +=
        '<div class="form-group">' +
        '  <label>Nhập câu trả lời ngắn của bạn:</label>' +
        '  <input id="shortAnsInput" class="form-control" value="' + E(a.answer || "") + '" placeholder="Nhập kết quả (số, từ hoặc cụm từ)..." />' +
        '</div>';
      if (isPrac) html += '<button type="button" class="btn btn-primary" id="btnCheckOne">Kiểm tra đáp án</button>';
      return html;
    }

    if (q.type === "ordering") {
      var pool = q.orderingPool || q.subItems || [];
      var placedKeys = a.orderedItems || [];
      var remaining = pool.filter(function (it) { return placedKeys.indexOf(it.key) < 0; });

      html += '<p style="color:var(--slate-600);margin-bottom:8px;">Nhấn vào từng thẻ bên dưới theo thứ tự đúng để xếp vào khung:</p>';
      html += '<div class="ordering-zone"><strong>Thứ tự bạn đã chọn:</strong><div style="margin-top:8px;">';
      if (placedKeys.length === 0) {
        html += '<span style="color:var(--slate-500);">Chưa có thẻ nào được xếp. Hãy nhấn chọn thẻ bên dưới.</span>';
      } else {
        placedKeys.forEach(function (k, pIdx) {
          var found = pool.find(function (x) { return x.key === k; }) || { text: k };
          html +=
            '<div class="order-chip">' +
            '  <span><strong>' + (pIdx + 1) + '.</strong> ' + E(found.text) + '</span>' +
            '  <div style="display:flex;gap:5px;">' +
            '    <button type="button" class="btn btn-outline btn-sm" data-ord-up="' + pIdx + '" ' + (pIdx === 0 ? "disabled" : "") + '>&uarr;</button>' +
            '    <button type="button" class="btn btn-outline btn-sm" data-ord-dn="' + pIdx + '" ' + (pIdx === placedKeys.length - 1 ? "disabled" : "") + '>&darr;</button>' +
            '    <button type="button" class="btn btn-danger btn-sm" data-ord-rm="' + pIdx + '">&times;</button>' +
            '  </div>' +
            '</div>';
        });
      }
      html += '</div></div>';
      html += '<div><strong>Các thẻ còn lại:</strong><div style="margin-top:6px;">';
      if (remaining.length === 0) {
        html += '<span style="color:var(--green-700);font-weight:700;">Đã xếp hết tất cả các thẻ.</span>';
      } else {
        remaining.forEach(function (it) {
          html += '<button type="button" class="pool-chip" data-ord-add="' + E(it.key) + '">+ ' + E(it.text) + '</button>';
        });
      }
      html += '</div></div>';
      if (isPrac) html += '<div style="margin-top:14px;"><button type="button" class="btn btn-primary" id="btnCheckOne">Kiểm tra thứ tự</button></div>';
      return html;
    }

    if (q.type === "matching") {
      var pairs = q.subItems || [];
      var rightChoices = q.matchingRightChoices || pairs.map(function (p) { return p.rightText; }).filter(Boolean);
      html += '<p style="color:var(--slate-600);margin-bottom:10px;">Chọn đáp án tương ứng bên cột phải cho mỗi nội dung bên cột trái:</p>';
      pairs.forEach(function (p, idx) {
        var curVal = a.subAnswers[p.key] || "";
        var optsHtml = '<option value="">-- Chọn đáp án ghép --</option>' +
          rightChoices.map(function (rc) {
            return '<option value="' + E(rc) + '"' + (curVal === rc ? " selected" : "") + '>' + E(rc) + '</option>';
          }).join("");
        html +=
          '<div class="matching-row">' +
          '  <div><strong>' + (idx + 1) + '.</strong> ' + window.Api.renderAcademicText(p.text) + '</div>' +
          '  <div style="color:var(--blue-700);font-weight:700;">&harr;</div>' +
          '  <div><select class="form-control" data-match-key="' + E(p.key) + '">' + optsHtml + '</select></div>' +
          '</div>';
      });
      if (isPrac) html += '<div style="margin-top:14px;"><button type="button" class="btn btn-primary" id="btnCheckOne">Kiểm tra ghép nối</button></div>';
      return html;
    }

    if (q.type === "essay") {
      html +=
        '<div class="form-group">' +
        '  <label>Bài làm tự luận của bạn:</label>' +
        '  <textarea id="essayAnsInput" class="form-control" style="min-height:140px;" placeholder="Trình bày câu trả lời của bạn tại đây...">' + E(a.answer || "") + '</textarea>' +
        '</div>';
      if (isPrac) {
        html += '<button type="button" class="btn btn-primary" id="btnCheckOne">Xem Đáp Án Tham Khảo &amp; Ý Chính</button>';
      }
      return html;
    }

    html +=
      '<div class="form-group">' +
      '  <label>Câu trả lời của bạn:</label>' +
      '  <textarea id="shortAnsInput" class="form-control" placeholder="Nhập câu trả lời...">' + E(a.answer || "") + '</textarea>' +
      '</div>';
    if (isPrac) html += '<button type="button" class="btn btn-primary" id="btnCheckOne">Kiểm tra</button>';
    return html;
  }

  function renderFillBlankBody(q, a, isPrac) {
    var raw = q.prompt || "";
    var subs = q.subItems || [];
    var slotIndex = 0;
    var hasMarker = /\{\{\d+\}\}|\[ ?\d+ ?\]|_{3,}/.test(raw);
    var promptHtml = "";
    if (hasMarker) {
      var parts = raw.split(/(\{\{\d+\}\}|\[ ?\d+ ?\]|_{3,})/g);
      promptHtml = parts.map(function (seg) {
        if (/^(\{\{\d+\}\}|\[ ?\d+ ?\]|_{3,})$/.test(seg)) {
          slotIndex++;
          var mNum = seg.match(/\d+/);
          var key = mNum ? mNum[0] : String(slotIndex);
          var val = a.subAnswers[key] || "";
          return '<input type="text" class="inline-blank-input" data-blank-key="' + E(key) + '" value="' + E(val) + '" placeholder="Chỗ trống ' + E(key) + '" />';
        }
        return window.Api.renderAcademicText(seg);
      }).join("");
    } else {
      promptHtml = window.Api.renderAcademicText(raw);
    }

    var extraInputs = "";
    if (!hasMarker) {
      var list = subs.length > 0 ? subs : [{ key: "1", text: "Vị trí trống 1" }];
      extraInputs = '<div style="margin-top:12px;">' + list.map(function (s) {
        return '<div class="form-group"><label>Chỗ trống ' + E(s.key) + ':</label>' +
          '<input type="text" class="form-control" data-blank-key="' + E(s.key) + '" value="' + E(a.subAnswers[s.key] || "") + '" placeholder="Nhập từ/cụm từ còn thiếu..."></div>';
      }).join("") + '</div>';
    }

    return '<div class="question-prompt">' + promptHtml + '</div>' + extraInputs +
      (isPrac ? '<button type="button" class="btn btn-primary" id="btnCheckOne">Kiểm tra điền khuyết</button>' : '');
  }

  function renderPracticeFeedback(q) {
    if (state.exam.mode !== "practice") return "";
    var chk = state.practiceChecked[q.id];
    if (!chk) return "";

    if (chk.isPendingManual) {
      return (
        '<div class="feedback-box info">' +
        '  <strong>Hướng dẫn đối chiếu câu tự luận:</strong>' +
        (chk.correctAnswerSummary ? '<div style="margin-top:6px;"><strong>Đáp án tham khảo:</strong> ' + window.Api.renderAcademicText(chk.correctAnswerSummary) + '</div>' : '') +
        (chk.keyPoints ? '<div style="margin-top:6px;"><strong>Ý chính cần đạt:</strong> ' + window.Api.renderAcademicText(chk.keyPoints) + '</div>' : '') +
        '</div>'
      );
    }

    var cls = chk.isCorrect ? "ok" : "err";
    var title = chk.isCorrect
      ? "Chính xác! Bạn đã trả lời đúng."
      : (chk.isPartial ? "Đúng một phần. Hãy kiểm tra lại các ý chưa đúng." : "Chưa chính xác. Hãy xem đáp án đúng bên dưới.");

    return (
      '<div class="feedback-box ' + cls + '">' +
      '  <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap;">' +
      '    <strong>' + title + '</strong>' +
      (!chk.isCorrect ? '<button type="button" class="btn btn-outline btn-sm" id="btnRetryThisQ">Làm lại câu này</button>' : '') +
      '  </div>' +
      '  <div style="margin-top:6px;"><strong>Đáp án đúng:</strong> ' + E(chk.correctAnswerSummary) + '</div>' +
      (chk.explanation ? '<div style="margin-top:6px;"><strong>Giải thích:</strong> ' + window.Api.renderAcademicText(chk.explanation) + '</div>' : '') +
      '</div>'
    );
  }

  function bindQuizEvents(q) {
    var isPrac = state.exam.mode === "practice";
    var a = ensureAns(q.id);

    document.getElementById("btnQuitQuiz").onclick = function () {
      saveProgress();
      stopTimer();
      openIntro(state.exam.id);
    };

    document.getElementById("btnSubmitQuiz").onclick = confirmAndSubmitExam;

    document.getElementById("btnBookmarkQ").onclick = function () {
      state.bookmarks[q.id] = !state.bookmarks[q.id];
      saveProgress();
      renderQuizWorkspace();
    };

    document.getElementById("btnPrevQ").onclick = function () {
      if (state.currentIndex > 0) {
        state.currentIndex--;
        saveProgress();
        renderQuizWorkspace();
      }
    };

    document.getElementById("btnNextQ").onclick = function () {
      if (state.currentIndex < state.questions.length - 1) {
        state.currentIndex++;
        saveProgress();
        renderQuizWorkspace();
      }
    };

    getRoot().querySelectorAll("[data-nav-idx]").forEach(function (btn) {
      btn.onclick = function () {
        state.currentIndex = parseInt(btn.getAttribute("data-nav-idx"), 10) || 0;
        saveProgress();
        renderQuizWorkspace();
      };
    });

    getRoot().querySelectorAll("[data-mcq-single]").forEach(function (btn) {
      btn.onclick = async function () {
        a.answer = btn.getAttribute("data-mcq-single");
        saveProgress();
        if (isPrac) {
          await checkSingleQuestion(q);
        } else {
          renderQuizWorkspace();
        }
      };
    });

    getRoot().querySelectorAll("[data-mcq-multi]").forEach(function (btn) {
      btn.onclick = function () {
        var k = btn.getAttribute("data-mcq-multi");
        var i = a.multiAnswers.indexOf(k);
        if (i >= 0) a.multiAnswers.splice(i, 1);
        else a.multiAnswers.push(k);
        saveProgress();
        renderQuizWorkspace();
      };
    });

    getRoot().querySelectorAll("[data-tf-key]").forEach(function (btn) {
      btn.onclick = function () {
        a.subAnswers[btn.getAttribute("data-tf-key")] = btn.getAttribute("data-tf-val");
        saveProgress();
        renderQuizWorkspace();
      };
    });

    var saIn = document.getElementById("shortAnsInput");
    if (saIn) saIn.oninput = function () { a.answer = this.value; saveProgress(); };
    var esIn = document.getElementById("essayAnsInput");
    if (esIn) esIn.oninput = function () { a.answer = this.value; saveProgress(); };

    getRoot().querySelectorAll("[data-blank-key]").forEach(function (inp) {
      inp.oninput = function () {
        a.subAnswers[inp.getAttribute("data-blank-key")] = inp.value;
        saveProgress();
      };
    });

    getRoot().querySelectorAll("[data-ord-add]").forEach(function (btn) {
      btn.onclick = function () {
        a.orderedItems.push(btn.getAttribute("data-ord-add"));
        saveProgress();
        renderQuizWorkspace();
      };
    });
    getRoot().querySelectorAll("[data-ord-rm]").forEach(function (btn) {
      btn.onclick = function () {
        a.orderedItems.splice(parseInt(btn.getAttribute("data-ord-rm"), 10), 1);
        saveProgress();
        renderQuizWorkspace();
      };
    });
    getRoot().querySelectorAll("[data-ord-up]").forEach(function (btn) {
      btn.onclick = function () {
        var idx = parseInt(btn.getAttribute("data-ord-up"), 10);
        if (idx > 0) {
          var t = a.orderedItems[idx - 1];
          a.orderedItems[idx - 1] = a.orderedItems[idx];
          a.orderedItems[idx] = t;
          saveProgress();
          renderQuizWorkspace();
        }
      };
    });
    getRoot().querySelectorAll("[data-ord-dn]").forEach(function (btn) {
      btn.onclick = function () {
        var idx = parseInt(btn.getAttribute("data-ord-dn"), 10);
        if (idx < a.orderedItems.length - 1) {
          var t = a.orderedItems[idx + 1];
          a.orderedItems[idx + 1] = a.orderedItems[idx];
          a.orderedItems[idx] = t;
          saveProgress();
          renderQuizWorkspace();
        }
      };
    });

    getRoot().querySelectorAll("[data-match-key]").forEach(function (sel) {
      sel.onchange = function () {
        a.subAnswers[sel.getAttribute("data-match-key")] = sel.value;
        saveProgress();
      };
    });

    var chkBtn = document.getElementById("btnCheckOne");
    if (chkBtn) chkBtn.onclick = function () { checkSingleQuestion(q); };

    var retryBtn = document.getElementById("btnRetryThisQ");
    if (retryBtn) {
      retryBtn.onclick = function () {
        delete state.practiceChecked[q.id];
        state.answers[q.id] = { answer: "", multiAnswers: [], subAnswers: {}, orderedItems: [] };
        saveProgress();
        renderQuizWorkspace();
      };
    }
  }

  async function checkSingleQuestion(q) {
    var a = ensureAns(q.id);
    try {
      var res = await req("/api/student/sets/" + encodeURIComponent(state.exam.id) + "/check-one", {
        method: "POST",
        jsonBody: {
          questionId: q.id,
          answer: a.answer,
          multiAnswers: a.multiAnswers,
          subAnswers: a.subAnswers,
          orderedItems: a.orderedItems
        }
      });
      state.practiceChecked[q.id] = res;
      if (!res.isPendingManual) {
        if (res.isCorrect) window.AudioFeedback.playCorrect();
        else window.AudioFeedback.playIncorrect();
      }
      saveProgress();
      renderQuizWorkspace();
    } catch (err) {
      window.AppUI.toast(err.message, "err");
    }
  }

  function confirmAndSubmitExam() {
    var unanswered = state.questions.filter(function (q) { return !isQuestionAnswered(q); }).length;
    var msg = unanswered > 0
      ? '<p>Bạn còn <strong>' + unanswered + '</strong> câu chưa trả lời. Bạn có chắc muốn nộp bài ngay bây giờ?</p>'
      : '<p>Bạn đã trả lời đầy đủ tất cả câu hỏi. Xác nhận nộp bài để hệ thống chấm điểm?</p>';

    window.AppUI.openModal(
      "Xác Nhận Nộp Bài",
      msg,
      '<button class="btn btn-outline" id="subCancel">Tiếp tục làm bài</button>' +
      '<button class="btn btn-success" id="subConfirm">Xác nhận nộp bài</button>'
    );
    document.getElementById("subCancel").onclick = window.AppUI.closeModal;
    document.getElementById("subConfirm").onclick = async function () {
      window.AppUI.closeModal();
      await submitAll();
    };
  }

  async function submitAll() {
    stopTimer();
    var name = "";
    var cls = "";
    try {
      name = localStorage.getItem("eduprep_student_name") || "Học sinh";
      cls = localStorage.getItem("eduprep_student_class") || "";
    } catch (e) {}

    try {
      var res = await req("/api/student/sets/" + encodeURIComponent(state.exam.id) + "/submit", {
        method: "POST",
        jsonBody: {
          studentName: name,
          studentClass: cls,
          mode: state.exam.mode,
          durationSeconds: state.elapsedSeconds,
          answers: state.answers
        }
      });
      clearSavedProgress(state.exam.id, state.exam.mode);
      state.lastAttemptResult = res;
      state.view = "result";
      renderResultView();
    } catch (err) {
      window.AppUI.toast(err.message, "err");
    }
  }

  function renderResultView() {
    var r = state.lastAttemptResult;
    if (!r) return;

    var wrongIds = (r.results || []).filter(function (x) { return !x.isPendingManual && !x.isCorrect; }).map(function (x) { return x.questionId; });

    var rowsHtml = (r.results || []).map(function (item, idx) {
      var badge = item.isPendingManual
        ? '<span class="badge badge-blue">Tự luận (đối chiếu mẫu)</span>'
        : (item.isCorrect
          ? '<span class="badge badge-green">Đúng</span>'
          : (item.isAnswered ? '<span class="badge badge-red">Sai</span>' : '<span class="badge badge-amber">Chưa làm</span>'));

      return (
        '<tr>' +
        '  <td><strong>' + (idx + 1) + '. ' + E(item.code) + '</strong><div style="font-size:0.8rem;color:var(--slate-500);">' + E(item.topic) + '</div></td>' +
        '  <td>' + badge + '</td>' +
        '  <td>' + E(item.studentAnswerSummary || "—") + '</td>' +
        '  <td><strong>' + E(item.correctAnswerSummary || "—") + '</strong>' +
        (item.explanation ? '<div style="font-size:0.86rem;color:var(--slate-600);margin-top:4px;">' + window.Api.renderAcademicText(item.explanation) + '</div>' : '') +
        (item.keyPoints ? '<div style="font-size:0.86rem;color:var(--blue-900);margin-top:4px;">Ý chính: ' + window.Api.renderAcademicText(item.keyPoints) + '</div>' : '') +
        '  </td>' +
        '</tr>'
      );
    }).join("");

    getRoot().innerHTML =
      '<div class="card card-blue">' +
      '  <div class="section-header">' +
      '    <div>' +
      '      <span class="badge badge-blue">' + (r.mode === "exam" ? "Kết Quả Kiểm Tra" : "Kết Quả Luyện Tập") + '</span>' +
      '      <h2 style="margin:8px 0 0 0;">' + E(r.setTitle) + '</h2>' +
      '      <div style="color:var(--slate-600);">Học sinh: <strong>' + E(r.studentName) + '</strong> &bull; Thời gian: <strong>' + formatTime(r.durationSeconds || 0) + '</strong></div>' +
      '    </div>' +
      '    <div style="display:flex;gap:10px;flex-wrap:wrap;">' +
      '      <button class="btn btn-outline" id="btnResIntro">Về trang môn học</button>' +
      (wrongIds.length > 0 ? '<button class="btn btn-primary" id="btnRetryWrong">Làm lại ' + wrongIds.length + ' câu chưa đúng</button>' : '') +
      '      <button class="btn btn-success" id="btnRetryFull">Làm lại toàn bộ</button>' +
      '    </div>' +
      '  </div>' +
      '  <div class="grid-4" style="margin-top:16px;">' +
      '    <div class="stat-card"><div class="stat-value">' + r.scoreOutOfTen + ' / 10</div><div class="stat-label">Điểm số tự động</div></div>' +
      '    <div class="stat-card"><div class="stat-value" style="color:var(--green-700);">' + r.correctCount + '</div><div class="stat-label">Số câu đúng</div></div>' +
      '    <div class="stat-card"><div class="stat-value" style="color:var(--red-700);">' + r.wrongCount + '</div><div class="stat-label">Số câu sai</div></div>' +
      '    <div class="stat-card"><div class="stat-value" style="color:var(--amber-800);">' + r.unansweredCount + '</div><div class="stat-label">Chưa hoàn thành</div></div>' +
      '  </div>' +
      '</div>' +
      '<div class="card">' +
      '  <h3>Chi Tiết Từng Câu Hỏi</h3>' +
      '  <div class="table-wrap"><table class="data-table">' +
      '    <thead><tr><th>Câu hỏi</th><th>Kết quả</th><th>Bài làm của bạn</th><th>Đáp án đúng &amp; Lời giải</th></tr></thead>' +
      '    <tbody>' + rowsHtml + '</tbody>' +
      '  </table></div>' +
      '</div>';

    document.getElementById("btnResIntro").onclick = function () { openIntro(r.setId); };
    document.getElementById("btnRetryFull").onclick = function () { startSession(r.setId, r.mode, false); };

    var rw = document.getElementById("btnRetryWrong");
    if (rw) {
      rw.onclick = async function () {
        var payload = await req("/api/student/sets/" + encodeURIComponent(r.setId) + "?mode=practice");
        state.exam = payload;
        state.questions = (payload.questions || []).filter(function (q) { return wrongIds.indexOf(q.id) >= 0; });
        state.currentIndex = 0;
        state.answers = {};
        state.bookmarks = {};
        state.practiceChecked = {};
        state.elapsedSeconds = 0;
        state.view = "quiz";
        startTimer();
        renderQuizWorkspace();
      };
    }
  }

  window.StudentUI = {
    renderCatalog: renderCatalog,
    openIntro: openIntro
  };
})(window);
