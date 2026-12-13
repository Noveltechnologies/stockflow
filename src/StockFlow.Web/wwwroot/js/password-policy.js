// Live password checklist (S-03, S-05): 10+ characters, upper case, lower case, digit; confirm must match.
// The server re-checks every rule and the common-password list (SEC-01). No inline script: CSP script-src 'self'.
(function () {
  var rules = {
    length: function (v) { return v.length >= 10; },
    upper: function (v) { return /[A-Z]/.test(v); },
    lower: function (v) { return /[a-z]/.test(v); },
    digit: function (v) { return /[0-9]/.test(v); }
  };
  function update(form) {
    var input = form.querySelector("[data-policy-input]");
    var confirm = form.querySelector("[data-policy-confirm]");
    if (!input) return;
    var value = input.value || "";
    form.querySelectorAll("[data-rule]").forEach(function (li) {
      var check = rules[li.getAttribute("data-rule")];
      li.classList.toggle("sf-ok", !!check && check(value));
    });
    var mismatch = form.querySelector("[data-policy-mismatch]");
    if (confirm && mismatch) mismatch.hidden = !confirm.value || confirm.value === value;
  }
  document.addEventListener("input", function (e) {
    var form = e.target.closest("[data-password-policy]");
    if (form) update(form);
  });
})();
