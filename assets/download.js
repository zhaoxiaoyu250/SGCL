(function () {
  "use strict";
  var el = document.getElementById("fileHash");
  var btn = document.getElementById("mainDownloadBtn");

  function esc(s) {
    return String(s).replace(/[&<>"']/g, function (c) {
      return { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c];
    });
  }

  function formatMB(bytes) {
    if (!bytes) return "";
    return (bytes / (1024 * 1024)).toFixed(1) + " MB";
  }

  fetch("versions.json", { cache: "no-store" })
    .then(function (r) {
      if (!r.ok) throw new Error(String(r.status));
      return r.json();
    })
    .then(function (data) {
      var releases = data.releases || [];
      var rel = releases.filter(function (x) { return x.version === data.latest; })[0] || releases[0];
      if (!rel) throw new Error("no release");
      var p = (rel.platforms || {}).windows;
      if (!p || !p.url) throw new Error("no windows url");
      var fname = String(p.url).split("/").pop();

      // 同步改写主按钮 href（单一真源：versions.json）
      if (btn) {
        btn.href = p.url;
        btn.setAttribute("download", fname);
        btn.textContent = "下载 SGCL v" + rel.version;
      }

      // 哈希 + 体积双口径（size/sha256 为空时跳过对应部分）
      if (el) {
        var html = esc(fname);
        if (p.size && Number(p.size) > 0) {
          html += " · " + esc(Number(p.size).toLocaleString("en-US")) + " 字节（约 " + formatMB(p.size) + "）";
        }
        if (p.sha256) {
          html += " · SHA-256 <code>" + esc(p.sha256) + "</code>";
        }
        el.innerHTML = html;
      }
    })
    .catch(function () {
      // 保留 HTML 硬编码的兜底文案，不覆盖
    });
})();
