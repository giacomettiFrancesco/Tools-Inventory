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
  let files = [...input.files];
  const size = (bytes) =>
    bytes < 1024 * 1024
      ? `${Math.max(1, Math.floor(bytes / 1024))} KB`
      : `${(bytes / (1024 * 1024)).toLocaleString("it-IT", { minimumFractionDigits: 1, maximumFractionDigits: 1 })} MB`;
  const same = (a, b) => a.name === b.name && a.size === b.size && a.lastModified === b.lastModified;
  const problem = () =>
    files.length > Number(input.dataset.maximumFiles)
      ? `Al massimo ${input.dataset.maximumFiles} file: togline qualcuno.`
      : files.reduce((sum, file) => sum + file.size, 0) <= Number(input.dataset.maximum)
        ? ""
        : files.length === 1
          ? "Il file supera il limite: scegline uno più piccolo."
          : "I file insieme superano il limite: togline qualcuno.";
  const complain = () => {
    message.textContent = problem();
    input.classList.toggle("is-invalid", message.textContent !== "");
    if (message.textContent) {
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
  input.addEventListener("change", () => {
    files = [...files, ...[...input.files].filter((file) => !files.some((other) => same(other, file)))];
    show();
    complain();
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
  });
  update();
  if (files.length > 0) {
    show();
  }
})();
