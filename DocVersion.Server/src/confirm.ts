import { dom } from "./state";

type ConfirmOptions = {
  title: string;
  message: string;
  confirmText: string;
  danger?: boolean;
};

let finish: ((confirmed: boolean) => void) | null = null;
let returnFocus: HTMLElement | null = null;

function close(confirmed: boolean) {
  if (!finish) return;
  const done = finish;
  finish = null;
  dom.confirmModal.style.display = "none";
  returnFocus?.focus();
  done(confirmed);
}

export function confirmAction({
  title,
  message,
  confirmText,
  danger = false,
}: ConfirmOptions): Promise<boolean> {
  close(false);
  returnFocus = document.activeElement as HTMLElement | null;

  dom.confirmTitle.textContent = title;
  dom.confirmMessage.textContent = message;
  dom.confirmOk.textContent = confirmText;
  dom.confirmOk.classList.toggle("danger", danger);
  dom.confirmModal.style.display = "flex";
  (danger ? dom.confirmCancel : dom.confirmOk).focus();

  return new Promise((resolve) => {
    finish = resolve;
  });
}

export function setupConfirmModal() {
  dom.confirmOk.addEventListener("click", () => close(true));
  dom.confirmCancel.addEventListener("click", () => close(false));
  dom.confirmModal.addEventListener("click", (event: MouseEvent) => {
    if (event.target === dom.confirmModal) close(false);
  });

  dom.confirmModal.addEventListener("keydown", (event: KeyboardEvent) => {
    if (event.key === "Escape") {
      event.stopPropagation();
      close(false);
      return;
    }
    if (event.key !== "Tab") return;
    event.preventDefault();
    const next =
      document.activeElement === dom.confirmOk ? dom.confirmCancel : dom.confirmOk;
    next.focus();
  });
}
