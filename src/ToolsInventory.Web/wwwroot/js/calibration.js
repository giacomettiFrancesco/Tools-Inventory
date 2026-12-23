// Shows the confirmation only when result and decision contradict each other, collects the files chosen in several times, and
// prevents a second click while sending. Without scripts the confirmation is always visible, the files are chosen all together,
// and the server checks everything anyway.
(() => {
  const form = document.querySelector("[data-calibration-form]");
  const box = form?.querySelector("[data-contradiction]");
  if (!form || !box) {
    return;
  }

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

  form.addEventListener("submit", (event) => {
    if (problem()) {
      event.preventDefault();
      complain();
      input.focus();
      return;
    }

    form.querySelector("button[type=submit]").disabled = true;
  });
  // Coming back with the browser button must not send again a form already used: the page starts afresh.
  window.addEventListener("pageshow", (event) => {
    if (event.persisted) {
      form.reset();
      window.location.reload();
      return;
    }

    form.querySelector("button[type=submit]").disabled = false;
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
