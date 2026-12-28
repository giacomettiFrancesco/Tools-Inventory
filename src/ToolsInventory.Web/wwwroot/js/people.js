// Offers the people of the company while a name is being typed. What is saved is the person chosen, not the text: without a choice, and
// without scripts, the server looks for the name and asks if there is more than one.
(() => {
  for (const field of document.querySelectorAll("input[data-people]")) {
    const box = field.closest("[data-person]");
    const list = document.createElement("ul");
    list.id = `${field.id}-list`;
    list.className = "ti-people list-group";
    list.setAttribute("role", "listbox");
    list.setAttribute("aria-label", "Persone trovate");
    list.hidden = true;
    const status = document.createElement("div");
    status.className = "visually-hidden";
    status.setAttribute("role", "status");
    field.after(list, status);
    field.setAttribute("role", "combobox");
    field.setAttribute("aria-autocomplete", "list");
    field.setAttribute("aria-controls", list.id);
    field.setAttribute("aria-expanded", "false");

    const known = new Map(); // Taking away a letter does not ask again.
    let waiting = 0;
    let current = -1;
    const options = () => [...list.querySelectorAll("[role=option]")];
    const chosen = () => {
      let sid = box.querySelector("input[type=hidden][data-sid]");
      if (!sid) {
        sid = document.createElement("input");
        sid.type = "hidden";
        sid.name = field.dataset.people;
        sid.dataset.sid = "";
        sid.value = field.dataset.chosen ?? "";
        field.after(sid);
      }

      return sid;
    };
    if (!box.querySelector("[data-candidates]")) {
      chosen(); // From the start: form.js compares the fields to know if something has changed.
    }

    const close = () => {
      list.hidden = true;
      current = -1;
      field.setAttribute("aria-expanded", "false");
      field.removeAttribute("aria-activedescendant");
    };
    const point = (index) => {
      current = index;
      options().forEach((option, i) => {
        option.classList.toggle("active", i === index);
        option.setAttribute("aria-selected", String(i === index));
      });
      const option = options()[index];
      if (option) {
        field.setAttribute("aria-activedescendant", option.id);
        option.scrollIntoView({ block: "nearest" });
      }
    };
    const choose = (person) => {
      field.value = person.name;
      chosen().value = person.sid;
      field.classList.remove("is-invalid");
      field.removeAttribute("aria-invalid");
      close();
    };
    const show = ({ people, problem }) => {
      list.replaceChildren(
        ...(people ?? []).map((person, index) => {
          const option = document.createElement("li");
          option.id = `${list.id}-${index}`;
          option.className = "list-group-item";
          option.setAttribute("role", "option");
          option.textContent = person.name;
          const detail = document.createElement("small");
          detail.className = "ti-serial";
          detail.textContent = person.detail;
          option.append(" ", detail);
          // Before the field loses the focus, which closes the list.
          option.addEventListener("mousedown", (event) => {
            event.preventDefault();
            choose(person);
          });
          return option;
        }),
      );
      if (!people?.length) {
        const nobody = document.createElement("li");
        nobody.className = "list-group-item text-body-secondary";
        nobody.textContent = problem ?? "Nessuna persona trovata.";
        list.append(nobody);
      }

      status.textContent = problem ?? (people.length === 1 ? "Una persona trovata." : `${people.length} persone trovate.`);
      list.hidden = false;
      current = -1;
      field.setAttribute("aria-expanded", "true");
    };
    const look = async () => {
      const text = field.value.trim();
      if (text.length < 3) {
        close();
        return;
      }

      if (!known.has(text)) {
        try {
          const response = await fetch(`/persone?persona=${encodeURIComponent(text)}`);
          if (response.ok) {
            known.set(text, await response.json());
          } else {
            show({ problem: response.status === 429 ? "Troppe ricerche di seguito: attendi qualche secondo." : "La ricerca non riesce: riprova tra poco." });
            return;
          }
        } catch {
          return; // Without a connection there is nothing to offer: saving will say it.
        }
      }

      if (field.value.trim() === text && document.activeElement === field) {
        show(known.get(text));
      }
    };

    field.addEventListener("input", () => {
      chosen().value = ""; // It is no longer the person chosen before.
      box.querySelector("[data-candidates]")?.remove();
      clearTimeout(waiting);
      waiting = setTimeout(look, 350);
    });
    field.addEventListener("blur", close);
    field.addEventListener("keydown", (event) => {
      if (list.hidden || options().length === 0) {
        return;
      }

      const last = options().length - 1;
      if (event.key === "ArrowDown") {
        point(current >= last ? 0 : current + 1);
      } else if (event.key === "ArrowUp") {
        point(current <= 0 ? last : current - 1);
      } else if (event.key === "Enter" && current >= 0) {
        choose(known.get(field.value.trim()).people[current]);
      } else if (event.key === "Escape") {
        close();
      } else {
        return;
      }

      event.preventDefault();
    });
  }
})();
