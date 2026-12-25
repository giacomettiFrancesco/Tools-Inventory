// The change of condition asks for a borrower when it is a loan, for a reason when it is not. Without scripts the server says it.
(() => {
  const to = document.getElementById("to");
  if (!to) {
    return;
  }
  const since = document.getElementById("since");
  const proposed = since.value;
  const show = () => {
    const loan = to.value === "OnLoan";
    document.getElementById("loanTo").required = loan;
    document.getElementById("reason").required = !loan;
  };
  to.addEventListener("change", () => {
    show();
    // Who extends a loan does not change when it began. A day chosen by hand stays.
    if (to.dataset.since && [proposed, to.dataset.since].includes(since.value)) {
      since.value = to.value === to.dataset.present ? to.dataset.since : proposed;
    }
  });
  show();
})();
