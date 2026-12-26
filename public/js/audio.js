(function (window) {
  var STORAGE_KEY = "eduprep_sound_muted";
  var ctx = null;
  var muted = false;

  try {
    muted = localStorage.getItem(STORAGE_KEY) === "1";
  } catch (e) {}

  function ensureContext() {
    if (muted) return null;
    try {
      if (!ctx) {
        var AudioCtx = window.AudioContext || window.webkitAudioContext;
        if (!AudioCtx) return null;
        ctx = new AudioCtx();
      }
      if (ctx.state === "suspended") {
        ctx.resume();
      }
      return ctx;
    } catch (e) {
      return null;
    }
  }

  function playTone(freq, startOffset, duration, gainPeak, type) {
    var ac = ensureContext();
    if (!ac) return;
    try {
      var now = ac.currentTime + startOffset;
      var osc = ac.createOscillator();
      var gain = ac.createGain();
      osc.type = type || "sine";
      osc.frequency.setValueAtTime(freq, now);
      gain.gain.setValueAtTime(0.0001, now);
      gain.gain.exponentialRampToValueAtTime(gainPeak, now + 0.02);
      gain.gain.exponentialRampToValueAtTime(0.0001, now + duration);
      osc.connect(gain);
      gain.connect(ac.destination);
      osc.start(now);
      osc.stop(now + duration + 0.02);
    } catch (e) {}
  }

  window.AudioFeedback = {
    isMuted: function () {
      return muted;
    },
    toggleMute: function () {
      muted = !muted;
      try {
        localStorage.setItem(STORAGE_KEY, muted ? "1" : "0");
      } catch (e) {}
      if (!muted) {
        playTone(523.25, 0, 0.12, 0.08, "sine");
      }
      return muted;
    },
    playCorrect: function () {
      if (muted) return;
      playTone(523.25, 0.0, 0.16, 0.11, "sine");   // C5
      playTone(659.25, 0.1, 0.24, 0.12, "sine");   // E5
    },
    playIncorrect: function () {
      if (muted) return;
      playTone(329.63, 0.0, 0.16, 0.09, "triangle"); // E4
      playTone(261.63, 0.12, 0.24, 0.09, "triangle"); // C4
    }
  };
})(window);
