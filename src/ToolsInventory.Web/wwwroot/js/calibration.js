// Shows the confirmation only when result and decision contradict each other, collects the files chosen in several times, sends
// the form without leaving the page, so that after an error nothing has to be typed or chosen again, and prevents a second click
// while sending. Without scripts the confirmation is always visible, the files are chosen all together, and the browser sends
// the form by itself. The server checks everything anyway.
(() => {
  const form = document.querySelector("[data-calibration-form]");
  const box = form?.querySelector("[data-contradiction]");
  if (!form || !box) {
    return;
  }

  const confirmation = box.querySelector("[data-when-shown]");
  confirmation.textContent = confirmation.dataset.whenShown;
  const answer = (name) => form.querySelector(`input[name="${name}"]:checked`)?.value;
  const update = () => {
    const [result, decision] = [answer("InTolerance"), answer("Suitable")];
    box.hidden = !result || !decision || result === decision;
    form.elements.Confirmed.required = form.elements.Notes.required = !box.hidden;
  };
  form.addEventListener("change", update);

  // A browser forgets the files already chosen when others are chosen: here they are kept, so none is lost without notice.
  const input = form.querySelector("input[type=file]");
  const list = form.querySelector("[data-chosen]");
  const message = document.getElementById("Document-error");
  let files = [];
  const size = (bytes) =>
    bytes < 1024 * 1024
      ? `${Math.max(1, Math.floor(bytes / 1024))} KB`
      : `${(bytes / (1024 * 1024)).toLocaleString("it-IT", { minimumFractionDigits: 1, maximumFractionDigits: 1 })} MB`;
  // Name, size and date are not enough: two offices may both have a "certificato.pdf". Only the content tells.
  const same = async (a, b) => {
    if (a.size !== b.size) {
      return false;
    }

    const [first, second] = (await Promise.all([a.arrayBuffer(), b.arrayBuffer()])).map((buffer) => new Uint8Array(buffer));
    return first.every((value, index) => value === second[index]);
  };
  const problem = () =>
    files.length > Number(input.dataset.maximumFiles)
      ? `Al massimo ${input.dataset.maximumFiles} file: togline qualcuno.`
      : files.reduce((sum, file) => sum + file.size, 0) <= Number(input.dataset.maximum)
        ? ""
        : files.length === 1
          ? "Il file supera il limite: scegline uno più piccolo."
          : "I file insieme superano il limite: togline qualcuno.";
  const complain = (notice = "") => {
    const wrong = problem();
    message.textContent = wrong || notice;
    input.classList.toggle("is-invalid", wrong !== "");
    if (wrong) {
      input.setAttribute("aria-invalid", "true");
    } else {
      input.removeAttribute("aria-invalid");
    }
  };
  const show = () => {
    const transfer = new DataTransfer();
    files.forEach((file) => transfer.items.add(file));
    input.files = transfer.files;
    list.replaceChildren(
      ...files.map((file) => {
        const item = document.createElement("li");
        item.className = "list-group-item d-flex align-items-center gap-2";
        const name = document.createElement("span");
        name.className = "me-auto text-break";
        name.textContent = `${file.name}, ${size(file.size)}`;
        const remove = document.createElement("button");
        remove.type = "button";
        remove.className = "btn btn-outline-secondary btn-sm";
        remove.textContent = "Togli";
        remove.setAttribute("aria-label", `Togli ${file.name}`);
        remove.addEventListener("click", () => {
          files = files.filter((other) => other !== file);
          show();
          complain();
          input.focus();
        });
        item.append(name, remove);
        return item;
      }),
    );
    list.hidden = files.length === 0;
  };
  // The same document twice would be refused by the server, and all of them would have to be chosen again.
  const removeCopies = async (added) => {
    const copies = [];
    for (const file of added) {
      for (const other of files.slice(0, files.indexOf(file))) {
        if (!copies.includes(other) && (await same(other, file))) {
          copies.push(file);
          break;
        }
      }
    }

    if (copies.length > 0) {
      files = files.filter((file) => !copies.includes(file));
      show();
      complain(`Già scelto, non aggiunto di nuovo: ${copies.map((file) => file.name).join(", ")}.`);
    }
  };
  input.addEventListener("change", () => {
    const added = [...input.files];
    files = [...files, ...added];
    show();
    complain();
    if (!problem()) {
      removeCopies(added).catch(() => {}); // A file that cannot be read any more: the browser or the server will say so.
    }
  });

  // The new due date is worked out by the server, where the rule is. Without scripts the one of the proposed date stays, and says so.
  const due = form.querySelector("[data-new-due]");
  const date = form.elements.Date;
  const foresee = async () => {
    const day = date.value;
    try {
      const response = await fetch(`${window.location.pathname}?handler=Scadenza&data=${encodeURIComponent(day)}`);
      const text = response.ok ? await response.text() : "";
      if (date.value === day) {
        due.textContent = text;
      }
    } catch {
      if (date.value === day) {
        due.textContent = ""; // Better nothing than the due date of another day.
      }
    }
  };
  if (due) {
    date.addEventListener("change", foresee);
  }

  // From a list, the instrument that follows this one: whoever has a pile of certificates does not go back every time.
  const next = form.elements.prossimo;
  const nextButton = form.querySelector("[data-next]");
  const buttons = form.querySelectorAll("button[type=submit]");
  try {
    const rows = JSON.parse(sessionStorage.getItem("ti-list-rows")) ?? [];
    const following = rows[rows.findIndex(([id]) => id === Number(form.dataset.calibrationForm)) + 1];
    if (following && rows.some(([id]) => id === Number(form.dataset.calibrationForm))) {
      nextButton.textContent = `Registra e passa a ${following[1]}`;
      nextButton.hidden = false;
      buttons.forEach((button) => button.addEventListener("click", () => (next.value = button === nextButton ? following[0] : "")));
    }
  } catch {
    // Nothing usable: only the ordinary button.
  }

  form.addEventListener("submit", (event) => {
    if (problem()) {
      event.preventDefault();
      complain();
      input.focus();
      return;
    }

    event.preventDefault();
    send();
  });

  const warn = (alert) => {
    document.querySelectorAll("main > .alert").forEach((old) => old.remove());
    alert.tabIndex = -1;
    form.before(alert);
    alert.focus();
  };
  const say = (text) => {
    const alert = document.createElement("p");
    alert.className = "alert alert-danger";
    alert.setAttribute("role", "alert");
    alert.textContent = text;
    warn(alert);
  };
  // The answer is the same page with its messages: they are taken from there, and what has been typed and chosen stays.
  const take = (answered) => {
    form.elements.RequestId.value = answered.elements.RequestId.value;
    form.elements.Number.value = answered.elements.Number.value;
    const [shown, given] = [form, answered].map((one) => one.querySelector("[data-number]"));
    if (shown && given) {
      shown.textContent = given.textContent;
    }

    answered.querySelectorAll("[id$='-error']").forEach((error) => {
      const here = document.getElementById(error.id);
      if (here) {
        here.textContent = error.textContent.trim();
      }
    });
    // Below date and notes the same place holds either the advice or the mistake.
    answered.querySelectorAll("[id$='-help']").forEach((help) => {
      document.getElementById(help.id)?.replaceChildren(...[...help.childNodes].map((node) => document.importNode(node, true)));
    });
    answered.querySelectorAll("input[id], textarea[id]").forEach((field) => {
      const here = document.getElementById(field.id);
      here?.classList.toggle("is-invalid", field.classList.contains("is-invalid"));
      if (field.getAttribute("aria-invalid")) {
        here?.setAttribute("aria-invalid", "true");
      } else {
        here?.removeAttribute("aria-invalid");
      }
    });
    if (!answered.dataset.keepFiles) {
      files = [];
      show();
    }
  };
  const progress = form.querySelector("[data-progress]");
  const send = async () => {
    const body = new FormData(form); // Before the buttons go off.
    buttons.forEach((button) => (button.disabled = true));
    progress.textContent = "Invio in corso...";
    try {
      const response = await fetch(form.action, { method: "POST", body });
      if (response.redirected) {
        // Only a calibration that has been saved sends elsewhere, also when the other page cannot be shown now.
        // Coming back, the browser would fill the page again with what has just been recorded.
        form.reset();
        files = [];
        show();
        window.location.assign(response.url);
        return; // The buttons stay off until the other page is here.
      }

      const page = new DOMParser().parseFromString(await response.text(), "text/html");
      const answered = page.querySelector("[data-calibration-form]");
      const alert = page.querySelector("main > .alert-danger");
      if (answered && alert) {
        take(answered);
        if (answered.dataset.keepFiles) {
          alert.querySelectorAll("[data-without-script]").forEach((part) => part.remove());
        }

        warn(document.importNode(alert, true));
      } else {
        // The advice of the page of errors is for who has left the form: here two answers need another one.
        const [title, text, reference] = ["h1", "h1 + p", "p code"].map((part) => page.querySelector(`main ${part}`)?.textContent.trim());
        say(
          response.status === 400
            ? "La pagina è rimasta aperta troppo a lungo e non può più essere inviata. Copia le note se ti servono, ricarica la pagina e scegli di nuovo i PDF."
            : response.status === 413
              ? "I PDF sono troppo grandi per il server: non è stato salvato nulla. Togline qualcuno e riprova."
              : title && text
                ? `${title}. ${text} I dati e i PDF scelti sono ancora qui.${reference ? ` Codice di riferimento: ${reference}` : ""}`
                : "Invio non riuscito. I dati e i PDF scelti sono ancora qui: riprova tra poco.",
        );
      }
    } catch {
      say("L'invio si è interrotto. I dati sono ancora qui: controlla la connessione e riprova, una taratura già arrivata non viene registrata due volte. Se hai modificato o spostato un PDF dopo averlo scelto, prima toglilo e sceglilo di nuovo.");
    }

    progress.textContent = "";
    buttons.forEach((button) => (button.disabled = false));
  };
  // Coming back with the browser button must not send again a form already used: the page starts afresh.
  window.addEventListener("pageshow", (event) => {
    if (event.persisted) {
      form.reset();
      window.location.reload();
      return;
    }

    buttons.forEach((button) => (button.disabled = false));
    update();
    // Coming back, some browsers put the chosen files back too, and only now: the list must show them.
    if (input.files.length > 0) {
      files = [...input.files];
      show();
      complain();
    }
  });
  update();
})();
