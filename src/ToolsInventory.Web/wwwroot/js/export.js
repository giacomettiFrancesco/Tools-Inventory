// Makes the export page quicker: shows only the values that an operator needs, moves the columns without reloading, says when
// the preview is older than the choices, and remembers the rows chosen by hand while the pages change. Without scripts
// everything but the choice of the rows still works.
(() => {
  const form = document.querySelector("[data-export-form]");
  if (!form) {
    return;
  }

  for (const condition of form.querySelectorAll("[data-condition]")) {
    const operator = condition.querySelector("[data-operator]");
    const update = () => {
      for (const part of condition.querySelectorAll("[data-for]")) {
        part.hidden = !part.dataset.for.split(" ").includes(operator.value);
      }
    };
    operator.addEventListener("change", update);
    update();
  }

  // The file follows what the form says now; count and preview are those of when the page was drawn.
  const stale = form.querySelector("[data-stale]");
  const changed = () => {
    // Once: writing it again would make a screen reader say it at every click.
    if (stale.textContent === "") {
      stale.textContent = "Hai cambiato qualcosa: il file ne terrà conto. Per rivedere conteggio e anteprima, aggiornala.";
    }
  };
  form.addEventListener("change", (event) => {
    if (!["aggiungi", "modello", "condiviso"].includes(event.target.name)) {
      changed();
    }
  });

  // The history alone has columns of its own: the choice stays, for when it counts again, but is not shown.
  const content = form.querySelector("#contenuto-file");
  content.addEventListener("change", () => {
    for (const part of document.querySelectorAll("[data-content]")) {
      part.hidden = !part.dataset.content.split(" ").includes(content.value);
    }
  });

  form.querySelector("[data-columns]").addEventListener("click", (event) => {
    const button = event.target.closest("button");
    const item = button?.closest("li");
    if (!item) {
      return;
    }

    event.preventDefault();
    const up = button.value.startsWith("su-");
    const other = up ? item.previousElementSibling : item.nextElementSibling;
    if (other) {
      (up ? other : item).before(up ? item : other);
      button.focus();
      changed();
    }
  });

  // Enter in the name of a template saves it, instead of refreshing the preview.
  form.querySelector("#modello").addEventListener("keydown", (event) => {
    if (event.key === "Enter") {
      event.preventDefault();
      form.querySelector("button[value=salva]").click();
    }
  });

  // The choice belongs to these conditions: with others it would mix rows that are no longer shown.
  const table = document.querySelector("[data-selection]");
  const field = form.querySelector("[data-chosen-rows]");
  const text = form.querySelector("[data-chosen-text]");
  const clear = form.querySelector("[data-chosen-clear]");
  const store = "ti-export-rows";
  const key = table?.dataset.selection ?? "";
  let chosen = new Set();
  let lost = false;
  try {
    const saved = JSON.parse(sessionStorage.getItem(store));
    if (saved?.key === key) {
      chosen = new Set(saved.rows);
    } else {
      lost = saved?.rows.length > 0;
    }
  } catch {
    // Nothing usable: starts empty.
  }

  const show = () => {
    field.value = [...chosen].join(",");
    text.textContent = chosen.size === 0 ? "" : chosen.size === 1 ? "Solo la riga scelta" : `Solo le ${chosen.size} righe scelte`;
    clear.hidden = chosen.size === 0;
    sessionStorage.setItem(store, JSON.stringify({ key, rows: [...chosen] }));
  };
  if (table) {
    document.querySelectorAll("[data-select], [data-selection-help]").forEach((part) => (part.hidden = false));
    for (const box of table.querySelectorAll("tbody input[type=checkbox]")) {
      box.checked = chosen.has(box.value);
      box.addEventListener("change", () => {
        if (box.checked) {
          chosen.add(box.value);
        } else {
          chosen.delete(box.value);
        }
        show();
      });
    }
  }

  const forget = () => {
    chosen.clear();
    table?.querySelectorAll("tbody input[type=checkbox]").forEach((box) => (box.checked = false));
    show();
  };
  const sayLost = () => (text.textContent = "Le condizioni sono cambiate: le righe scelte a mano non valgono più.");
  clear.addEventListener("click", forget);
  form.addEventListener("change", (event) => {
    if (event.target.closest("[data-condition]") && chosen.size > 0) {
      forget();
      sayLost();
    }
  });
  show();
  if (lost) {
    sayLost();
  }
})();
