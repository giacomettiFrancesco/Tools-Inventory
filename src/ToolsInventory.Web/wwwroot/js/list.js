// Remembers the last list opened in this window, with its filters and page, so the card can lead back to it.
// Without scripts the link of the card leads to the whole list.
(() => {
  const key = "ti-list";
  const link = document.querySelector("[data-back-to-list]");
  if (!link) {
    sessionStorage.setItem(key, window.location.pathname + window.location.search);
    return;
  }

  const last = sessionStorage.getItem(key);
  // Only the pages of this site that show a list.
  if (last && /^\/(strumenti|scadenziario)?(\?|$)/.test(last)) {
    link.href = last;
  }
})();
