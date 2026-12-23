// Remembers the last list opened in this window, with its filters and page, so the card can lead back to it, and its rows, so
// calibrations can be recorded one after the other. Without scripts the link of the card leads to the whole list.
(() => {
  const key = "ti-list";
  const link = document.querySelector("[data-back-to-list]");
  if (!link) {
    const rows = [...document.querySelectorAll("tr[data-instrument]")].map((row) => [Number(row.dataset.instrument), row.dataset.code]);
    sessionStorage.setItem(key, window.location.pathname + window.location.search);
    sessionStorage.setItem("ti-list-rows", JSON.stringify(rows));
    return;
  }

  const last = sessionStorage.getItem(key);
  // Only the pages of this site that show a list.
  if (last && /^\/(strumenti|scadenziario)?(\?|$)/.test(last)) {
    link.href = last;
  }
})();
