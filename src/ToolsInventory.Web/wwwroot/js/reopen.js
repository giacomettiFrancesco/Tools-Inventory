// While the site is closed for maintenance, asks quietly whether it is open again, and then shows the page that was wanted.
// Without scripts the browser loads the page again by itself, every half minute.
(() => {
  const { reopen } = document.querySelector("[data-reopen]").dataset;
  const every = 10_000;
  const look = async () => {
    try {
      // A light page that everybody may open. Only an answer without errors means that the site is open.
      if ((await fetch("/preferenze", { method: "HEAD" })).ok) {
        window.location.assign(reopen);
        return;
      }
    } catch {
      // The server is being restarted: the next time.
    }

    setTimeout(look, every);
  };
  setTimeout(look, every);
})();
