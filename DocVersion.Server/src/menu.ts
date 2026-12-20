import { dom } from "./state";
import { openPasswordModal } from "./password";

function isMenuOpen() {
  return !dom.userMenu.hidden;
}

export function closeUserMenu() {
  dom.userMenu.hidden = true;
  dom.currentUser.setAttribute("aria-expanded", "false");
}

function openUserMenu() {
  dom.userMenuEmail.textContent = dom.userName.textContent;
  dom.userMenuAvatar.textContent = dom.userAvatar.textContent;
  dom.userMenu.hidden = false;
  dom.currentUser.setAttribute("aria-expanded", "true");
  dom.changePasswordBtn.focus();
}

export function openHelp() {
  closeUserMenu();
  dom.helpModal.style.display = "flex";
  dom.helpClose.focus();
}

export function closeHelp() {
  dom.helpModal.style.display = "none";
}

export function setupUserMenu() {
  dom.currentUser.addEventListener("click", (event: MouseEvent) => {
    event.stopPropagation();
    if (isMenuOpen()) {
      closeUserMenu();
    } else {
      openUserMenu();
    }
  });

  dom.changePasswordBtn.addEventListener("click", () => {
    closeUserMenu();
    openPasswordModal();
  });
  dom.helpBtn.addEventListener("click", openHelp);
  dom.helpClose.addEventListener("click", closeHelp);
  dom.helpModal.addEventListener("click", (event: MouseEvent) => {
    if (event.target === dom.helpModal) closeHelp();
  });

  document.addEventListener("click", (event) => {
    if (isMenuOpen() && !dom.userMenu.contains(event.target as Node)) {
      closeUserMenu();
    }
  });

  document.addEventListener("keydown", (event) => {
    if (event.key !== "Escape") return;
    if (isMenuOpen()) {
      closeUserMenu();
      dom.currentUser.focus();
    } else if (dom.helpModal.style.display === "flex") {
      closeHelp();
    }
  });

  dom.userMenu.addEventListener("keydown", (event: KeyboardEvent) => {
    if (event.key !== "ArrowDown" && event.key !== "ArrowUp") return;
    event.preventDefault();
    const items = [dom.changePasswordBtn, dom.helpBtn];
    const index = items.indexOf(document.activeElement);
    const step = event.key === "ArrowDown" ? 1 : -1;
    items[(index + step + items.length) % items.length].focus();
  });
}
