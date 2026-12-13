// Recovery codes (S-04): Copy to the clipboard and Download as a text file. No inline script (CSP script-src 'self').
document.addEventListener("click", function (e) {
  var copy = e.target.closest("[data-copy-target]");
  if (copy) {
    var source = document.getElementById(copy.getAttribute("data-copy-target"));
    if (source && navigator.clipboard) {
      navigator.clipboard.writeText(source.textContent.trim()).then(function () {
        var label = copy.textContent;
        copy.textContent = "Copied";
        setTimeout(function () { copy.textContent = label; }, 1500);
      });
    }
    return;
  }
  var download = e.target.closest("[data-download-target]");
  if (download) {
    var el = document.getElementById(download.getAttribute("data-download-target"));
    if (!el) return;
    var blob = new Blob([el.textContent.trim() + "\r\n"], { type: "text/plain" });
    var a = document.createElement("a");
    a.href = URL.createObjectURL(blob);
    a.download = download.getAttribute("data-download-name") || "recovery-codes.txt";
    document.body.appendChild(a);
    a.click();
    setTimeout(function () { URL.revokeObjectURL(a.href); a.remove(); }, 0);
  }
});
