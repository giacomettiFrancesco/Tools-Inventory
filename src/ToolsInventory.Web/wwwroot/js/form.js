// Asks before leaving a form with changes that have not been saved. Not for "Salva", nor for "Annulla", which says what it does.
// The words of the question are those of the browser. Without scripts nothing is asked.
(() => {
  const form = document.querySelector("form[data-unsaved]");
  if (!form) {
    return;
  }

  const content = () => JSON.stringify([...new FormData(form)]);
  // Now, before the browser puts back what had been typed here: coming back to a form left halfway, it is still unsaved.
  const first = content();
  let leaving = false;
  form.addEventListener("submit", () => (leaving = true));
  form.querySelector("[data-leave]").addEventListener("click", (event) => (leaving = !event.ctrlKey && !event.shiftKey && !event.metaKey));
  window.addEventListener("pageshow", () => (leaving = false));
  // A save stopped by hand, or typing again while it goes: what is here has not been saved.
  form.addEventListener("input", () => (leaving = false));
  window.addEventListener("keydown", (event) => {
    if (event.key === "Escape") {
      leaving = false;
    }
  });
  window.addEventListener("beforeunload", (event) => {
    if (!leaving && (form.dataset.unsaved === "yes" || content() !== first)) {
      event.preventDefault();
    }
  });
})();
