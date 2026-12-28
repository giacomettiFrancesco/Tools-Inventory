// The list follows what is typed and chosen above it, without a click and without losing the place in the field. The page asked for is
// the same as with "Filtra", and its address too: it can be shared, and going back finds it. Without scripts there is the button.
(() => {
  const form = document.querySelector("form[data-live-form]");
  if (!form) {
    return;
  }

  const text = form.querySelector("input[name=testo]");
  const parts = () => [...document.querySelectorAll("[data-live]")];
  // Short enough to feel immediate, long enough not to ask for every letter.
  const pause = 250;
  let waiting = 0;
  let asked = null;
  const addressNow = () => {
    const query = new URLSearchParams([...new FormData(form)].filter(([, value]) => value !== ""));
    return `${window.location.pathname}${query.size > 0 ? `?${query}` : ""}`;
  };
  let shown = addressNow();
  const refresh = async () => {
    clearTimeout(waiting);
    const address = addressNow();
    if (address === shown) {
      return;
    }

    asked?.abort();
    const request = (asked = new AbortController());
    parts().forEach((part) => part.setAttribute("aria-busy", "true"));
    try {
      const response = await fetch(address, { signal: request.signal });
      const page = new DOMParser().parseFromString(await response.text(), "text/html");
      const answered = [...page.querySelectorAll("[data-live]")];
      if (!response.ok || answered.length !== parts().length) {
        window.location.assign(address); // Something else to say, such as the maintenance: its own page says it.
        return;
      }

      parts().forEach((part, index) => part.replaceChildren(...[...answered[index].childNodes].map((node) => document.importNode(node, true))));
      shown = address;
      window.history.replaceState(null, "", address);
      document.dispatchEvent(new Event("ti-live"));
    } catch (error) {
      if (error.name === "AbortError") {
        return; // What has been typed meanwhile is on its way.
      }
    }

    parts().forEach((part) => part.removeAttribute("aria-busy"));
  };

  text.addEventListener("input", () => {
    clearTimeout(waiting);
    waiting = setTimeout(refresh, pause);
  });
  form.addEventListener("change", (event) => event.target !== text && refresh());
  form.addEventListener("submit", (event) => {
    event.preventDefault();
    refresh();
  });
})();
