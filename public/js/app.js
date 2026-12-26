(function (window) {
  function setActiveNav(tab) {
    var sBtn = document.getElementById("navStudentBtn");
    var tBtn = document.getElementById("navTeacherBtn");
    if (tab === "teacher") {
      tBtn.classList.add("active");
      sBtn.classList.remove("active");
    } else {
      sBtn.classList.add("active");
      tBtn.classList.remove("active");
    }
  }

  function updateSoundBtn() {
    var muted = window.AudioFeedback.isMuted();
    var btn = document.getElementById("soundToggleBtn");
    var lbl = document.getElementById("soundLabel");
    var icon = document.getElementById("soundIcon");
    if (muted) {
      btn.classList.add("muted");
      lbl.textContent = "Âm thanh: Tắt";
      icon.innerHTML = '<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M11 5L6 9H2v6h4l5 4V5z"></path><line x1="23" y1="9" x2="17" y2="15"></line><line x1="17" y1="9" x2="23" y2="15"></line></svg>';
    } else {
      btn.classList.remove("muted");
      lbl.textContent = "Âm thanh: Bật";
      icon.innerHTML = '<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M11 5L6 9H2v6h4l5 4V5z"></path><path d="M15.54 8.46a5 5 0 0 1 0 7.07"></path></svg>';
    }
  }

  function openModal(title, bodyHtml, footerHtml) {
    document.getElementById("modalTitle").innerHTML = title;
    document.getElementById("modalBody").innerHTML = bodyHtml;
    document.getElementById("modalFooter").innerHTML = footerHtml || "";
    document.getElementById("modalRoot").classList.remove("hidden");
  }

  function closeModal() {
    document.getElementById("modalRoot").classList.add("hidden");
  }

  function toast(message, kind) {
    var root = document.getElementById("toastRoot");
    var el = document.createElement("div");
    el.className = "toast " + (kind || "ok");
    el.textContent = message;
    root.appendChild(el);
    setTimeout(function () {
      if (el.parentNode) el.parentNode.removeChild(el);
    }, 4000);
  }

  function switchToStudent() {
    setActiveNav("student");
    window.location.hash = "#/student";
    window.StudentUI.renderCatalog();
  }

  function switchToTeacher() {
    setActiveNav("teacher");
    window.location.hash = "#/teacher";
    window.TeacherUI.render();
  }

  function openStudentIntro(setId) {
    setActiveNav("student");
    window.location.hash = "#/exam/" + encodeURIComponent(setId);
    window.StudentUI.openIntro(setId);
  }

  function routeFromHash() {
    var h = window.location.hash || "";
    if (h.indexOf("#/teacher") === 0) {
      setActiveNav("teacher");
      window.TeacherUI.render();
    } else if (h.indexOf("#/exam/") === 0) {
      var id = decodeURIComponent(h.slice("#/exam/".length));
      setActiveNav("student");
      window.StudentUI.openIntro(id);
    } else {
      setActiveNav("student");
      window.StudentUI.renderCatalog();
    }
  }

  window.AppUI = {
    openModal: openModal,
    closeModal: closeModal,
    toast: toast,
    switchToStudent: switchToStudent,
    switchToTeacher: switchToTeacher,
    openStudentIntro: openStudentIntro
  };

  document.addEventListener("DOMContentLoaded", function () {
    updateSoundBtn();
    document.getElementById("soundToggleBtn").onclick = function () {
      window.AudioFeedback.toggleMute();
      updateSoundBtn();
    };
    document.getElementById("navStudentBtn").onclick = switchToStudent;
    document.getElementById("brandHome").onclick = switchToStudent;
    document.getElementById("navTeacherBtn").onclick = switchToTeacher;
    document.getElementById("modalCloseBtn").onclick = closeModal;
    document.getElementById("modalRoot").onclick = function (e) {
      if (e.target === this) closeModal();
    };
    window.addEventListener("hashchange", routeFromHash);
    routeFromHash();
  });
})(window);
