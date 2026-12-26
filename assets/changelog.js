(function () {
  "use strict";
  var box = document.getElementById("changelog-list");
  if (!box) return;

  function esc(s) {
    return String(s).replace(/[&<>"']/g, function (c) {
      return { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c];
    });
  }
  function fmtSize(bytes) {
    var n = Number(bytes);
    if (!n || n <= 0) return "";
    return n.toLocaleString("en-US") + " 字节";
  }
  var NAMES = { windows: "Windows", macos: "macOS", linux: "Linux" };

  fetch("versions.json", { cache: "no-store" })
    .then(function (r) {
      if (!r.ok) throw new Error(String(r.status));
      return r.json();
    })
    .then(function (data) {
      if (!data || !Array.isArray(data.releases) || !data.releases.length) {
        box.textContent = "暂无版本记录";
        return;
      }
      var html = "";
      data.releases.forEach(function (rel) {
        var platLines = [];
        Object.keys(rel.platforms || {}).forEach(function (k) {
          var p = rel.platforms[k] || {};
          var name = NAMES[k] || k;
          if (p.status === "soon") {
            platLines.push(name + "（开发中）");
          } else if (p.url) {
            var full = /^https?:\/\//i.test(p.url) ? p.url : "/" + p.url;
        var line = name + "：<a href=\"" + esc(full) + "\">下载安装包</a>";
            if (p.size) line += " · " + esc(fmtSize(p.size));
            if (p.sha256) line += " · <code class=\"hash-line\">" + esc(p.sha256) + "</code>";
            platLines.push(line);
          } else {
            platLines.push(name + "（历史版本，已停止分发）");
          }
        });
        var notes = (rel.notes || []).map(function (n) {
          return "<li>" + esc(n) + "</li>";
        }).join("");
        html += "<article class=\"changelog-item\">" +
          "<div class=\"changelog-head\"><span class=\"ver\">v" + esc(rel.version) + "</span>" +
          (rel.date ? "<span class=\"date\">" + esc(rel.date) + "</span>" : "") +
          (rel.version === data.latest ? "<span class=\"badge badge-ok\">最新</span>" : "") +
          "</div>" +
          "<div class=\"changelog-plats\">" + platLines.join(" · ") + "</div>" +
          "<ul>" + notes + "</ul></article>";
      });
      box.innerHTML = html;
    })
    .catch(function () {
      box.innerHTML = "";
      var p = document.createElement("p");
      p.className = "muted";
      p.appendChild(document.createTextNode("版本记录加载失败，请稍后重试或直接查看 "));
      var a = document.createElement("a");
      a.href = "/download";
      a.textContent = "下载页";
      p.appendChild(a);
      p.appendChild(document.createTextNode("。"));
      box.appendChild(p);
    });
})();
