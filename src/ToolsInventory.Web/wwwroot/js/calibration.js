// Shows the confirmation only when result and decision contradict each other, and prevents a second click while sending.
// Without scripts the confirmation is always visible, and the server checks everything anyway.
(() => {
  const form = document.querySelector("[data-calibration-form]");
  const box = form?.querySelector("[data-contradiction]");
  if (!form || !box) {
    return;
  }

  const chosen = (name) => form.querySelector(`input[name="${name}"]:checked`)?.value;
  const update = () => {
    const [result, decision] = [chosen("InTolerance"), chosen("Suitable")];
    box.hidden = !result || !decision || result === decision;
  };
  form.addEventListener("change", update);
  form.addEventListener("submit", (event) => {
    const file = form.querySelector("input[type=file]");
    if (file.files[0]?.size > Number(file.dataset.maximum)) {
      event.preventDefault();
      const help = document.getElementById("Document-help");
      help.textContent = "Il file supera il limite: scegline uno più piccolo.";
      help.classList.add("text-danger");
      file.classList.add("is-invalid");
      file.focus();
      return;
    }

    form.querySelector("button[type=submit]").disabled = true;
  });
  // Coming back with the browser button must leave the form usable.
  window.addEventListener("pageshow", () => {
    form.querySelector("button[type=submit]").disabled = false;
    update();
  });
  update();
})();
