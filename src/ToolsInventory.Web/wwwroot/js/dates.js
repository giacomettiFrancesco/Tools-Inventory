// A browser writes the dates in its own language, whatever the page asks: with one in English, 12/29/2026. Here every date is written
// and read as gg/mm/aaaa. The field of the browser stays below, with the same name: it opens the calendar, and it is the one that is
// sent and that the other scripts read. Without scripts there is only that one.
(() => {
  const example = "Scrivi la data come gg/mm/aaaa, per esempio 31/12/2026.";
  const shown = (iso) => iso.split("-").reverse().join("/");

  // Also 1/2/2026, 1.2.26, 01022026 and a date copied from elsewhere as 2026-02-01. Empty when it is not a day of the calendar.
  const read = (text) => {
    const [, year, month, day] =
      /^(\d{4})-(\d{1,2})-(\d{1,2})$/.exec(text) ??
      ((parts) => parts && [text, parts[3], parts[2], parts[1]])(/^(\d{1,2})[/.\- ](\d{1,2})[/.\- ](\d{4}|\d{2})$/.exec(text) ?? /^(\d{2})(\d{2})(\d{4})$/.exec(text)) ??
      [];
    if (!year) {
      return "";
    }

    const iso = `${year.length === 2 ? `20${year}` : year}-${month.padStart(2, "0")}-${day.padStart(2, "0")}`;
    const date = new Date(`${iso}T00:00:00Z`);
    return !Number.isNaN(date.getTime()) && date.toISOString().startsWith(iso) ? iso : "";
  };

  const fields = [];
  for (const date of document.querySelectorAll("input[type=date]")) {
    const text = document.createElement("input");
    text.type = "text";
    text.id = `${date.id}-testo`;
    text.placeholder = "gg/mm/aaaa";
    text.inputMode = "numeric";
    text.maxLength = 10;
    text.autocomplete = "off";
    text.required = date.required;
    date.required = false;
    const open = document.createElement("button");
    open.type = "button";
    open.className = "btn btn-outline-secondary ti-i-calendar";
    const name = document.createElement("span");
    name.className = "visually-hidden";
    const label = document.querySelector(`label[for="${date.id}"]`);
    name.textContent = `Calendario: ${label.textContent.trim()}`;
    open.append(name);
    label.htmlFor = text.id;

    const box = document.createElement("div");
    box.className = "input-group ti-date";
    const focused = document.activeElement === date;
    date.before(box);
    box.append(text, date, open);
    date.tabIndex = -1;
    date.setAttribute("aria-hidden", "true");

    const check = () => {
      const written = text.value.trim();
      text.setCustomValidity(
        written !== "" && !date.value
          ? example
          : date.max && date.value > date.max
            ? `Al massimo il ${shown(date.max)}.`
            : date.min && date.value && date.value < date.min
              ? `Non prima del ${shown(date.min)}.`
              : "",
      );
    };
    const follow = () => {
      text.value = shown(date.value);
      check();
    };
    const own = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value");
    // Another script may propose a date: no event says it.
    Object.defineProperty(date, "value", {
      configurable: true,
      get() {
        return own.get.call(this);
      },
      set(value) {
        own.set.call(this, value);
        follow();
      },
    });
    // The message of the server is beside the field of the browser: what marks it as wrong must be seen here.
    const mark = () => {
      text.className = `form-control${date.classList.contains("is-invalid") ? " is-invalid" : ""}`;
      for (const attribute of ["aria-invalid", "aria-describedby"]) {
        if (date.hasAttribute(attribute)) {
          text.setAttribute(attribute, date.getAttribute(attribute));
        } else {
          text.removeAttribute(attribute);
        }
      }
    };
    new MutationObserver(mark).observe(date, { attributeFilter: ["class", "aria-invalid", "aria-describedby"] });
    mark();

    text.addEventListener("input", (event) => {
      if (event.inputType === "insertText" && /^\d{2}(\/\d{2})?$/.test(text.value)) {
        text.value += "/";
      }

      own.set.call(date, read(text.value.trim()));
      check();
    });
    text.addEventListener("change", () => {
      if (date.value) {
        text.value = shown(date.value);
      }

      date.dispatchEvent(new Event("change", { bubbles: true }));
    });
    date.addEventListener("input", follow);
    date.addEventListener("change", () => date.value && follow());
    open.addEventListener("click", () => {
      try {
        date.showPicker();
      } catch {
        text.focus(); // A browser without it: the date can be typed.
      }
    });
    follow();
    if (focused) {
      text.focus();
    }

    fields.push({ text, date, follow });
  }

  // Coming back, or starting again, the browser changes its own fields.
  window.addEventListener("pageshow", () => fields.forEach(({ follow }) => follow()));
  document.addEventListener("reset", () => setTimeout(() => fields.forEach(({ follow }) => follow())));
  // What cannot be read as a date would be sent as if nothing had been written: before any other script, the form stops here.
  document.addEventListener(
    "submit",
    (event) => {
      for (const { text, date } of fields.filter((field) => field.text.form === event.target)) {
        if (text.value.trim() === "" || date.value) {
          continue;
        }

        if (text.offsetParent === null) {
          text.value = ""; // It is not asked any more.
          text.setCustomValidity("");
          continue;
        }

        event.preventDefault();
        event.stopImmediatePropagation();
        text.reportValidity();
        return;
      }
    },
    true,
  );
})();
