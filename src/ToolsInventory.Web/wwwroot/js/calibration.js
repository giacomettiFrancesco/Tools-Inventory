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
    form.elements.Confirmed.required = form.elements.Notes.required = !box.hidden;
  };
  form.addEventListener("change", update);
  form.addEventListener("submit", (event) => {
    const file = form.querySelector("input[type=file]");
    if (file.files[0]?.size > Number(file.dataset.maximum)) {
      event.preventDefault();
      const help = document.getElementById("Document-help");
      help.textContent = "Il file supera il limite: scegline uno più piccolo.";
      help.classList.add("text-danger");
      help.dataset.size = "wrong";
      file.classList.add("is-invalid");
      file.setAttribute("aria-invalid", "true");
      file.focus();
      return;
    }

    form.querySelector("button[type=submit]").disabled = true;
  });
  // A message about the size belongs to the file it was about.
  form.querySelector("input[type=file]").addEventListener("change", (event) => {
    const help = document.getElementById("Document-help");
    if (help.dataset.size) {
      delete help.dataset.size;
      help.textContent = "";
      help.classList.remove("text-danger");
      event.target.classList.remove("is-invalid");
      event.target.removeAttribute("aria-invalid");
    }
  });
  // Coming back with the browser button must not send again a form already used: the page starts afresh.
  window.addEventListener("pageshow", (event) => {
    if (event.persisted) {
      form.reset();
      window.location.reload();
      return;
    }

    form.querySelector("button[type=submit]").disabled = false;
    update();
  });
  update();
})();
