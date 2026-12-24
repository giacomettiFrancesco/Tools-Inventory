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
  const say = (form, text, kind) => {
    let place = form.querySelector("[data-download-status]");
    if (!place) {
      place = document.createElement("div");
      place.dataset.downloadStatus = "";
      form.append(place);
    }

    const message = document.createElement("p");
    message.className = kind ? `alert alert-${kind}` : "form-text";
    message.setAttribute("role", kind === "danger" ? "alert" : "status");
    message.textContent = text;
    place.replaceChildren(message);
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
          ? `${title}. ${text} Codice di riferimento: ${reference ?? "nessuno"}`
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
    document.querySelectorAll("[data-download-status]").forEach((old) => old.replaceChildren());
    hold(true);
    say(form, "Preparo il file: con molti dati serve circa mezzo minuto.");
    try {
      const response = await fetch(button.getAttribute("formaction") ?? form.getAttribute("action"), { method: "POST", body });
      const disposition = response.headers.get("Content-Disposition") ?? "";
      if (response.ok && disposition.startsWith("attachment")) {
        const name = nameOf(disposition);
        save(await response.blob(), name);
        say(form, `File pronto: ${name}`);
      } else {
        say(form, reasonOf(new DOMParser().parseFromString(await response.text(), "text/html"), response.status), "danger");
      }
    } catch {
      say(form, "Il file non è arrivato: controlla la connessione e riprova.", "danger");
    }

    hold(false);
  });
})();
