(function () {
  "use strict";

  /* =========================================================
   *  平台检测（下载页）：识别访问者操作系统，
   *  把对应平台卡片移到最前并加醒目高亮
   * =======================================================*/
  function detectPlatform() {
    var ua = (navigator.userAgent || "");
    // 移动平台优先判定：Android / iOS 一律不置顶、不高亮"开发中"卡片
    if (/Android/i.test(ua)) return "android";
    if (/iPhone|iPad|iPod/i.test(ua)) return "ios";
    // 优先使用 UA-CH（已废弃 navigator.platform），取不到时再回退
    var uaPlatform = (navigator.userAgentData && navigator.userAgentData.platform) || "";
    var pf = (uaPlatform || navigator.platform || "").toLowerCase();
    // 带触屏的 Mac 只有在同时是 iPad UA 时才算 iOS；此处按桌面 mac 处理
    if (/mac/.test(pf) || /Mac OS X/i.test(ua)) return "mac";
    if (/linux|x11/.test(pf) || /Linux/i.test(ua)) return "linux";
    if (/win/.test(pf) || /Windows/i.test(ua)) return "windows";
    return "unknown";
  }

  function applyPlatformCards() {
    var wrap = document.getElementById("platformCards");
    if (!wrap) return;
    var cur = detectPlatform();
    var note = document.getElementById("platformNote");
    var NAMES = { windows: "Windows", mac: "macOS", linux: "Linux", android: "Android", ios: "iOS（iPhone / iPad）", unknown: "未知平台" };
    // 只有 Windows 才置顶并高亮；其它平台只给正向提示，不动卡片
    if (cur !== "windows") {
      if (note) {
        note.textContent = cur === "unknown"
          ? "当前仅发布 Windows（64 位）版本；macOS / Linux 版本开发中。"
          : "检测到你可能在使用 " + NAMES[cur] + "，当前仅发布 Windows（64 位）版本；macOS / Linux 版本开发中。";
      }
      return;
    }
    var card = wrap.querySelector('.platform-card[data-platform="windows"]');
    if (card) {
      wrap.insertBefore(card, wrap.firstChild);
      card.classList.add("current");
      var badge = card.querySelector(".plat-current");
      if (badge) badge.hidden = false;
    }
    if (note) note.textContent = "已识别到你正在使用 Windows，已为你置顶官方安装包。";
  }
  applyPlatformCards();

  /* =========================================================
   *  跳转作者主页：客户端优先，失败仅显示回退按钮，
   *  不自动 window.open（避免同时弹出客户端 + 网页两个窗口）
   * =======================================================*/
  var NICKNAME = "曙光鸽鸽";
  var platforms = {
    douyin:   { label: "抖音",     schemes: ["douyin", "snssdk1128"], host: "https://www.douyin.com/search/" },
    kuaishou: { label: "快手",     schemes: ["kuaishou", "kwai", "gifshow"], host: "https://www.kuaishou.com/search/video?searchKey=" },
    bilibili: { label: "哔哩哔哩", schemes: ["bilibili"], host: "https://search.bilibili.com/all?keyword=" }
  };

  var jump = document.getElementById("jump");
  var jumpBtn = document.getElementById("jumpBtn");
  var jumpMenu = document.getElementById("jumpMenu");
  var statusEl = document.getElementById("socialStatus");
  var webFallback = document.getElementById("webFallback");
  var fallbackPlatform = "douyin";

  if (!jump || !jumpBtn || !jumpMenu) return;

  function setStatus(text) { if (statusEl) statusEl.textContent = text; }

  function closeMenu() {
    jump.classList.remove("open");
    jumpBtn.setAttribute("aria-expanded", "false");
  }
  function openMenu() {
    jump.classList.add("open");
    jumpBtn.setAttribute("aria-expanded", "true");
    var first = jumpMenu.querySelector("[role=menuitem]");
    if (first) first.focus();
  }

  jumpBtn.addEventListener("click", function () {
    if (jump.classList.contains("open")) closeMenu(); else openMenu();
  });
  document.addEventListener("click", function (e) {
    if (!jump.contains(e.target)) closeMenu();
  });
  document.addEventListener("keydown", function (e) {
    if (e.key === "Escape" && jump.classList.contains("open")) { closeMenu(); jumpBtn.focus(); }
  });
  jumpMenu.addEventListener("keydown", function (e) {
    var items = Array.prototype.slice.call(jumpMenu.querySelectorAll("[role=menuitem]"));
    var idx = items.indexOf(document.activeElement);
    if (e.key === "ArrowDown") { e.preventDefault(); items[(idx + 1) % items.length].focus(); }
    else if (e.key === "ArrowUp") { e.preventDefault(); items[(idx - 1 + items.length) % items.length].focus(); }
  });

  function openWebSearch(platformKey) {
    var p = platforms[platformKey];
    if (!p) return;
    var win = window.open(p.host + encodeURIComponent(NICKNAME), "_blank", "noopener,noreferrer");
    if (!win) { setStatus("浏览器拦截了新窗口，请允许弹出窗口后重试"); return; }
    setStatus("已在浏览器中打开" + p.label + "搜索结果：" + NICKNAME);
  }

  function jumpTo(platformKey) {
    var p = platforms[platformKey];
    if (!p) return;
    fallbackPlatform = platformKey;
    closeMenu();
    // 始终显示回退按钮，由用户决定是否打开网页，不自动开窗
    if (webFallback) webFallback.hidden = false;
    setStatus("正在尝试唤起" + p.label + "客户端；若没有跳转，请点击下方按钮在网页中搜索");

    var lostFocus = false;
    function onBlur() { lostFocus = true; }
    window.addEventListener("blur", onBlur, { once: true });
    // 同帧导航到自定义协议：现代浏览器对未注册协议是异步静默失败，不会同步抛异常，
    // 因此 try/catch 无法可靠判定成功与否；这里仅通过后续 blur 启发式给出提示。
    location.href = p.schemes[0] + "://search?keyword=" + encodeURIComponent(NICKNAME);

    setTimeout(function () {
      window.removeEventListener("blur", onBlur);
      if (lostFocus) setStatus("已尝试打开" + p.label + "客户端；若未跳转，可点击下方按钮在网页中搜索");
      else setStatus("已尝试唤起" + p.label + "客户端，若未跳转可点击下方按钮在网页中搜索");
    }, 1600);
  }

  Array.prototype.forEach.call(document.querySelectorAll("[data-social]"), function (btn) {
    btn.addEventListener("click", function () { jumpTo(btn.dataset.social); });
  });
  if (webFallback) {
    webFallback.addEventListener("click", function () { openWebSearch(fallbackPlatform); });
  }
  if (location.hash === "#credits") {
    setTimeout(function () { openMenu(); setStatus("选择平台后开始检测客户端"); }, 420);
  }

  /* =========================================================
   *  动效：顶部栏滚动阴影
   * =======================================================*/
  var topbar = document.querySelector(".topbar");
  if (topbar) {
    var onScroll = function () {
      topbar.classList.toggle("is-scrolled", window.scrollY > 8);
    };
    window.addEventListener("scroll", onScroll, { passive: true });
    onScroll();
  }
})();
