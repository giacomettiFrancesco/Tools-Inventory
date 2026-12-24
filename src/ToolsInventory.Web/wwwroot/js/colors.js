// The square beside each colour shows it and lets people choose by eye. What is sent is always the code in the text field.
(() => {
  for (const picker of document.querySelectorAll("[data-picker]")) {
    const code = document.getElementById(picker.dataset.picker);
    const show = () => {
      if (/^#[0-9a-f]{6}$/i.test(code.value.trim())) {
        picker.value = code.value.trim().toLowerCase();
      }
    };
    code.addEventListener("input", show);
    picker.addEventListener("input", () => (code.value = picker.value.toUpperCase()));
    show();
    picker.hidden = false;
  }
})();
