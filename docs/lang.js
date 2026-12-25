// The language of the page: ?lang=he, ru, ar, fr or es (English without it), chosen with the flags at the top.
// lang/<code>.json maps each English piece of text to its translation (as HTML). A piece that isn't there, for
// example because the English changed, stays in English. Version numbers are {v} in both, so they can change freely.
(function () {
  var LANGS = [
    ["", "English", '<path fill="#012169" d="M0 0h30v20H0z"/><path stroke="#fff" stroke-width="4" d="m0 0 30 20M30 0 0 20"/><path stroke="#c8102e" stroke-width="1.6" d="m0 0 30 20M30 0 0 20"/><path stroke="#fff" stroke-width="6.6" d="M15 0v20M0 10h30"/><path stroke="#c8102e" stroke-width="4" d="M15 0v20M0 10h30"/>'],
    ["he", "עברית", '<path fill="#fff" d="M0 0h30v20H0z"/><path fill="#0038b8" d="M0 2h30v3H0zM0 15h30v3H0z"/><path fill="none" stroke="#0038b8" stroke-width=".9" d="m15 6.2 3.3 5.7h-6.6zM15 13.8l3.3-5.7h-6.6z"/>'],
    ["fr", "Français", '<path fill="#fff" d="M0 0h30v20H0z"/><path fill="#002654" d="M0 0h10v20H0z"/><path fill="#ce1126" d="M20 0h10v20H20z"/>'],
    ["es", "Español", '<path fill="#c60b1e" d="M0 0h30v20H0z"/><path fill="#ffc400" d="M0 5h30v10H0z"/>'],
    ["ru", "Русский", '<path fill="#fff" d="M0 0h30v7H0z"/><path fill="#0039a6" d="M0 6.7h30v6.7H0z"/><path fill="#d52b1e" d="M0 13.3h30V20H0z"/>'],
    ["ar", "العربية", '<path fill="#c1272d" d="M0 0h30v20H0z"/><path fill="none" stroke="#006233" stroke-width="1.1" d="m15 4.6 3.17 9.77-8.31-6.04h10.28l-8.31 6.04z"/>']
  ];
  var lang = new URLSearchParams(location.search).get("lang") || "";
  if (!LANGS.some(function (l) { return l[0] === lang; })) lang = "";
  var root = document.documentElement, texts = {};
  if (lang) {
    root.lang = lang;
    root.dir = lang === "he" || lang === "ar" ? "rtl" : "ltr";
    root.style.visibility = "hidden";   // no flash of English
  }

  // The translation of an English text, or the text itself.
  window.T = function (text) {
    var version = /\d+\.\d+\.\d+/.exec(text);
    var found = texts[text.replace(/\d+\.\d+\.\d+/g, "{v}").replace(/\s+/g, " ").trim()];
    return found ? found.replace(/\{v\}/g, version ? version[0] : "") : text;
  };

  var BLOCKS = "h1, h2, p, li, td, .note, .warn, footer a, .os strong, .os small, .copy, [data-t]";
  function translate() {
    document.title = T(document.title);
    document.querySelectorAll(BLOCKS).forEach(function (el) {
      // Only the innermost pieces, and not the ones the page's own script fills in.
      if (el.closest("#releases") || !/^H\d$/.test(el.tagName) && (el.id || el.querySelector(BLOCKS + ", svg, [id]"))) return;
      var only = el.children.length === 1 && el.firstElementChild;
      if (only && only.tagName === "A" && only.textContent.trim() === el.textContent.trim()) el = only;   // keep the link
      if (!el.textContent.trim()) return;
      var to = T(el.textContent);
      if (to !== el.textContent) el.innerHTML = to;
      else if (/[a-z]{3}/.test(to)) { el.lang = "en"; el.dir = "ltr"; }
    });
    document.querySelectorAll('a[href^="help"], a[href="./"]').forEach(function (a) {
      a.href = a.getAttribute("href") + "?lang=" + lang;
    });
  }

  function show() { root.style.visibility = ""; }
  var ready = new Promise(function (done) { document.addEventListener("DOMContentLoaded", done); });
  var loaded = (lang ? fetch("lang/" + lang + ".json").then(function (r) { return r.json(); }) : Promise.resolve({}))
    .then(function (t) { texts = t; }).catch(function () { root.lang = "en"; root.dir = "ltr"; lang = ""; });
  // A slow translation: after 2 seconds the page is shown in English, and translated when it arrives.
  var late = new Promise(function (done) { setTimeout(done, 2000); });
  // Resolves when T() can be used (it gives English while the translation is late).
  window.langReady = Promise.race([loaded, late]);
  var dir = root.dir;
  langReady.then(function () {
    if (!lang || Object.keys(texts).length) return;
    root.dir = "ltr";
    show();
  });
  ready.then(function () {
    var nav = document.createElement("nav");
    nav.className = "langs";
    nav.setAttribute("aria-label", "Language");
    nav.dir = "ltr";
    LANGS.forEach(function (l) {
      var a = document.createElement("a");
      a.href = l[0] ? "?lang=" + l[0] : "?";
      a.lang = l[0] || "en";
      if (l[0] === lang) a.setAttribute("aria-current", "true");
      a.innerHTML = '<svg viewBox="0 0 30 20" aria-hidden="true">' + l[2] + "</svg>" + l[1];
      nav.appendChild(a);
    });
    document.body.insertBefore(nav, document.body.firstChild);
    var css = document.createElement("style");
    css.textContent = ".langs { display: flex; flex-wrap: wrap; justify-content: center; gap: 6px; padding: 14px 8px 0; font-size: 0.9rem; }" +
      ".langs a { display: inline-flex; align-items: center; gap: 7px; padding: 4px 11px; border-radius: 999px; border: 1px solid transparent; color: inherit; text-decoration: none; }" +
      ".langs a:hover, .langs a[aria-current] { border-color: #8a94a6; }" +
      ".langs svg { width: 24px; height: 16px; border-radius: 2px; box-shadow: 0 0 0 1px rgba(128, 128, 128, 0.45); }" +
      ".ai-note { text-align: center; font-size: 0.85rem; opacity: 0.8; max-width: 620px; margin: 10px auto 0; padding: 0 12px; }" +
      "code, kbd, .cmd { direction: ltr; unicode-bidi: isolate; } [dir=rtl] b, [dir=rtl] strong, [data-t] { unicode-bidi: plaintext; } #stars { unicode-bidi: isolate; }";
    document.head.appendChild(css);
    return loaded.then(function () {
      if (!lang) return;
      root.dir = dir;
      translate();
      var note = document.createElement("p");
      note.className = "ai-note";
      note.innerHTML = T("Sorry in advance: this translation was written by AI and may contain mistakes. Found one? Please tell us.");
      nav.after(note);
    });
  }).then(show, show);
})();
