/* AI Translator — landing page behaviour. No dependencies. */
(function () {
  "use strict";

  var doc = document.documentElement;
  doc.classList.add("js");

  var cfg = window.SITE_CONFIG || {};
  var dict = window.I18N || {};
  var LANGS = ["ru", "uk", "en"];
  var STORAGE_KEY = "ait-lang";
  var reduceMotion = window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches;

  /* ---------- Links from config.js (single source of truth) ---------- */
  var linkMap = { download: cfg.downloadUrl, repo: cfg.repoUrl, releases: cfg.releasesUrl };
  document.querySelectorAll("[data-link]").forEach(function (a) {
    var url = linkMap[a.getAttribute("data-link")];
    if (url) a.setAttribute("href", url);
  });

  /* ---------- Storage helpers (may throw in private mode / file://) ---------- */
  function readLang() {
    try { return localStorage.getItem(STORAGE_KEY); } catch (e) { return null; }
  }
  function saveLang(l) {
    try { localStorage.setItem(STORAGE_KEY, l); } catch (e) { /* ignore */ }
  }

  /* ---------- i18n ---------- */
  var current = "ru";

  function t(key) {
    var table = dict[current] || {};
    return table[key] !== undefined ? table[key] : (dict.ru || {})[key];
  }

  function applyLang(lang) {
    if (LANGS.indexOf(lang) < 0) lang = "ru";
    current = lang;
    doc.setAttribute("lang", lang);

    document.querySelectorAll("[data-i18n]").forEach(function (el) {
      var v = t(el.getAttribute("data-i18n"));
      if (typeof v === "string") el.textContent = v;
    });
    document.querySelectorAll("[data-i18n-html]").forEach(function (el) {
      var v = t(el.getAttribute("data-i18n-html"));
      if (typeof v === "string") el.innerHTML = v; // trusted, static strings from i18n.js
    });
    document.querySelectorAll("[data-i18n-attr]").forEach(function (el) {
      el.getAttribute("data-i18n-attr").split(";").forEach(function (pair) {
        var p = pair.split(":");
        var v = t(p[1]);
        if (p[0] && typeof v === "string") el.setAttribute(p[0], v);
      });
    });

    document.title = t("meta.title");
    var desc = document.querySelector('meta[name="description"]');
    if (desc) desc.setAttribute("content", t("meta.description"));

    document.querySelectorAll(".lang__btn").forEach(function (b) {
      b.setAttribute("aria-pressed", String(b.getAttribute("data-lang") === lang));
    });

    var target = document.querySelector("[data-demo-target]");
    if (target) target.textContent = t("demo.target");
    var src = document.querySelector("[data-demo-src]");
    if (src) src.textContent = t("demo.heroSrc") || "EN";

    restartDemos();
  }

  document.querySelectorAll(".lang__btn").forEach(function (b) {
    b.addEventListener("click", function () {
      var l = b.getAttribute("data-lang");
      saveLang(l);
      applyLang(l);
    });
  });

  /* ---------- Demos: progressive subtitles ---------- */
  var timers = [];
  var gen = 0;
  function later(fn, ms) { timers.push(setTimeout(fn, ms)); }
  function clearTimers() { timers.forEach(clearTimeout); timers = []; gen++; }

  var heroOrig = document.querySelector('[data-demo="hero-orig"]');
  var heroTr = document.querySelector('[data-demo="hero-tr"]');
  var gameLine = document.querySelector('[data-demo="game-tr"]');

  function wordSpan(text, partial) {
    var s = document.createElement("span");
    s.className = "w" + (partial ? " w--partial" : "");
    s.textContent = text;
    return s;
  }
  function caret() { var c = document.createElement("span"); c.className = "caret"; return c; }

  function typeWords(el, sentence, stepMs, partial, done) {
    var myGen = gen;
    var words = sentence.split(" ");
    el.textContent = "";
    var c = caret();
    el.appendChild(c);
    words.forEach(function (w, i) {
      later(function () {
        if (myGen !== gen) return;
        el.insertBefore(wordSpan((i ? " " : "") + w, partial), c);
        if (i === words.length - 1) {
          c.remove();
          if (partial) {
            el.querySelectorAll(".w--partial").forEach(function (n) { n.classList.remove("w--partial"); });
          }
          if (done) done();
        }
      }, (i + 1) * stepMs);
    });
  }

  function runHero(i) {
    var lines = t("demo.hero") || [];
    if (!heroOrig || !heroTr || !lines.length) return;
    var pair = lines[i % lines.length];
    var myGen = gen;
    if (reduceMotion) {
      heroOrig.textContent = pair[0];
      heroTr.textContent = pair[1];
      later(function () { if (myGen === gen) runHero(i + 1); }, 6000);
      return;
    }
    heroTr.textContent = "";
    typeWords(heroOrig, pair[0], 230, true, null);
    // translation starts while the speaker is still talking (progressive display)
    later(function () {
      if (myGen !== gen) return;
      typeWords(heroTr, pair[1], 200, false, function () {
        later(function () { if (myGen === gen) runHero(i + 1); }, 2600);
      });
    }, 230 * Math.ceil(pair[0].split(" ").length * 0.55));
  }

  function runGame(i) {
    var lines = t("demo.game") || [];
    if (!gameLine || !lines.length) return;
    var myGen = gen;
    var line = lines[i % lines.length];
    gameLine.classList.remove("is-faded");
    if (reduceMotion) {
      gameLine.textContent = line;
      later(function () { if (myGen === gen) runGame(i + 1); }, 6000);
      return;
    }
    typeWords(gameLine, line, 170, false, function () {
      later(function () {
        if (myGen !== gen) return;
        gameLine.classList.add("is-faded"); // auto-fade
        later(function () { if (myGen === gen) runGame(i + 1); }, 1100);
      }, 2600);
    });
  }

  function restartDemos() {
    clearTimers();
    runHero(0);
    later(function () { runGame(0); }, 600);
  }

  /* ---------- Scroll reveal ---------- */
  var reveals = document.querySelectorAll(".reveal");
  if (!reduceMotion && "IntersectionObserver" in window) {
    // stagger siblings inside grids
    document.querySelectorAll(".steps, .features, .providers, .faq, .split").forEach(function (g) {
      Array.prototype.forEach.call(g.querySelectorAll(":scope > .reveal"), function (el, i) {
        el.style.setProperty("--d", Math.min(i * 70, 420) + "ms");
      });
    });
    var io = new IntersectionObserver(function (entries) {
      entries.forEach(function (e) {
        if (e.isIntersecting) { e.target.classList.add("is-in"); io.unobserve(e.target); }
      });
    }, { rootMargin: "0px 0px -8% 0px", threshold: 0.08 });
    reveals.forEach(function (el) { io.observe(el); });
  } else {
    reveals.forEach(function (el) { el.classList.add("is-in"); });
  }

  /* ---------- Sticky nav state ---------- */
  var nav = document.querySelector(".nav");
  function onScroll() { if (nav) nav.classList.toggle("is-scrolled", window.scrollY > 8); }
  window.addEventListener("scroll", onScroll, { passive: true });
  onScroll();

  /* ---------- FAQ accordion ---------- */
  document.querySelectorAll(".faq__q").forEach(function (btn) {
    var panel = document.getElementById(btn.getAttribute("aria-controls"));
    if (!panel) return;
    btn.addEventListener("click", function () {
      var open = btn.getAttribute("aria-expanded") === "true";
      btn.setAttribute("aria-expanded", String(!open));
      if (open) {
        panel.classList.remove("is-open");
        setTimeout(function () {
          if (btn.getAttribute("aria-expanded") === "false") panel.hidden = true;
        }, reduceMotion ? 0 : 400);
      } else {
        panel.hidden = false;
        void panel.offsetHeight; // force reflow so the grid-rows transition runs
        panel.classList.add("is-open");
      }
    });
  });

  /* ---------- Init ---------- */
  var initial = readLang();
  if (!initial) initial = "ru";
  applyLang(initial);
})();
