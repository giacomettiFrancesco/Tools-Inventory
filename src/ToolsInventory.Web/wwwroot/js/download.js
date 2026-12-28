// A file may need half a minute, and the browser alone shows nothing meanwhile: this says that it is being prepared, ignores a
// second click, and keeps the page with its message when the file is refused. It serves every button that asks for a format.
// Without scripts the browser sends the form by itself.
(() => {
  let busy = false;
  const buttons = () => document.querySelectorAll("button[name=formato]");
  // Not "disabled": the button would lose the focus of who uses the keyboard.
  const hold = (on) => {
    busy = on;
    buttons().forEach((button) => {
      button.classList.toggle("disabled", on);
      if (on) {
        button.setAttribute("aria-disabled", "true");
      } else {
        button.removeAttribute("aria-disabled");
      }
    });
  };
  // Where each form speaks. Made at once and then only filled: a screen reader says what changes in a place that it knows
  // already, and may not notice one that arrives with its text. Below the line of the buttons, that so stays where it is.
  const places = new Map();
  const prepare = () => {
    places.clear();
    for (const form of new Set([...buttons()].map((button) => button.form))) {
      const place = form.querySelector("[data-download-status]") ?? document.createElement("div");
      place.dataset.downloadStatus = "";
      place.classList.add("ti-download");
      const [status, alert] = ["status", "alert"].map((role) => {
        const part = document.createElement("div");
        part.setAttribute("role", role);
        return part;
      });
      place.replaceChildren(status, alert);
      if (!place.isConnected) {
        (form.closest(".ti-bar") ?? form).after(place);
      }

      places.set(form, { status, alert });
    }
  };
  prepare();
  document.addEventListener("ti-live", prepare); // The buttons of the new list.

  const say = (form, text, isProblem) => {
    for (const { status, alert } of places.values()) {
      status.textContent = "";
      alert.textContent = "";
      alert.className = "";
    }

    const place = places.get(form);
    if (!place) {
      return; // The list has changed meanwhile, with its buttons. The file arrives all the same.
    }

    const { status, alert } = place;
    if (isProblem) {
      alert.className = "alert alert-danger";
    }

    (isProblem ? alert : status).textContent = text;
  };
  // The name decided by the server, in the form with every character when there is one.
  const nameOf = (disposition) => {
    const full = /filename\*=UTF-8''([^;]+)/i.exec(disposition);
    return full ? decodeURIComponent(full[1]) : (/filename="?([^";]+)"?/i.exec(disposition)?.[1] ?? "export");
  };
  const save = (file, name) => {
    const link = document.createElement("a");
    link.href = URL.createObjectURL(file);
    link.download = name;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 60_000);
  };
  const reasonOf = (page, status) => {
    const [alert, title, text, reference] = [".alert", "h1", "h1 + p", "p code"].map((part) => page.querySelector(`main ${part}`)?.textContent.trim());
    return status === 200 && alert
      ? `${alert} Il file non è stato creato.`
      : status === 400
        ? "La pagina è rimasta aperta troppo a lungo. Ricaricala e riprova."
        : title && text
          ? `${title}. ${text}${reference ? ` Codice di riferimento: ${reference}` : ""}`
          : "Il file non è stato creato: riprova tra poco.";
  };

  document.addEventListener("submit", async (event) => {
    const button = event.submitter;
    if (button?.name !== "formato" || event.defaultPrevented) {
      return;
    }

    event.preventDefault();
    if (busy) {
      return;
    }

    const form = event.target;
    const body = new FormData(form, button);

    hold(true);
    say(form, "Preparo il file: con molti dati serve circa mezzo minuto.");
    try {
      const response = await fetch(button.getAttribute("formaction") ?? form.getAttribute("action"), { method: "POST", body });
      const disposition = response.headers.get("Content-Disposition") ?? "";
      if (response.ok && disposition.startsWith("attachment")) {
        const name = nameOf(disposition);
        save(await response.blob(), name);
        say(form, `File scaricato: ${name}`);
      } else {
        say(form, reasonOf(new DOMParser().parseFromString(await response.text(), "text/html"), response.status), true);
      }
    } catch {
      say(form, "Il file non è arrivato: controlla la connessione e riprova.", true);
    }

    hold(false);
  });
})();
