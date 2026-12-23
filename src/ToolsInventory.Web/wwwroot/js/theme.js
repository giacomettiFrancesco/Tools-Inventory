// Loaded in the head, before anything is drawn: with "as the system" the page is born in the right theme, no flash.
(() => {
  const root = document.documentElement;
  if (root.dataset.theme !== "auto") {
    return;
  }

  const dark = window.matchMedia("(prefers-color-scheme: dark)");
  const apply = () => root.setAttribute("data-bs-theme", dark.matches ? "dark" : "light");
  apply();
  dark.addEventListener("change", apply);
})();
