// Remembers the last list opened in this window, with its filters and page, so the card can lead back to it, and its rows, so
// calibrations can be recorded one after the other. Without scripts the link of the card leads to the whole list.
(() => {
  const key = "ti-list";
  const link = document.querySelector("[data-back-to-list]");
  const remember = () => {
    const rows = [...document.querySelectorAll("tr[data-instrument]")].map((row) => [Number(row.dataset.instrument), row.dataset.code]);
    sessionStorage.setItem(key, window.location.pathname + window.location.search);
    sessionStorage.setItem("ti-list-rows", JSON.stringify(rows));
  };
  if (!link) {
    remember();
    document.addEventListener("ti-live", remember); // Other rows, and another address.
    return;
  }

  const last = sessionStorage.getItem(key);
  // Only the pages of this site that show a list.
  if (last && /^\/(strumenti|scadenziario)?(\?|$)/.test(last)) {
    link.href = last;
  }
})();

// The names of the columns stay in sight above the rows, and at times the browser leaves half under them what the keyboard has just
// reached. Only with the keyboard: under the mouse a row that moves away would lose the click.
document.addEventListener("focusin", ({ target }) => {
  if (target.closest("table.ti-instruments tbody") && target.matches(":focus-visible")) {
    target.scrollIntoView({ block: "nearest", inline: "nearest", behavior: "instant" });
  }
});
