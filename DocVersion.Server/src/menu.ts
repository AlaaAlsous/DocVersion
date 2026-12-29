import { dom } from "./state";
import { openPasswordModal } from "./password";
import { fetchWithAuth } from "./auth";
import { formatBytes } from "./utils";

const NEARLY_FULL_PERCENT = 90;

function isMenuOpen() {
  return !dom.userMenu.hidden;
}

export function closeUserMenu() {
  dom.userMenu.hidden = true;
  dom.currentUser.setAttribute("aria-expanded", "false");
}

function showStorage(text: string, percent = 0) {
  dom.userStorageText.textContent = text;
  dom.userStorageFill.style.width = `${percent}%`;
  dom.userStorage.classList.toggle("nearly-full", percent >= NEARLY_FULL_PERCENT);
}

const formatStorage = (bytes: number) => formatBytes(bytes).replace(".00", "");

async function loadStorage() {
  showStorage("Loading storage…");
  try {
    const response = await fetchWithAuth("/api/storage");
    if (!response.ok) throw new Error(`Status ${response.status}`);

    const { usedBytes, limitBytes } = await response.json();
    showStorage(
      `${formatStorage(usedBytes)} of ${formatStorage(limitBytes)} used`,
      Math.min((usedBytes / limitBytes) * 100, 100),
    );
  } catch (error) {
    console.error("Storage error:", error);
    showStorage("Could not load storage");
  }
}

function openUserMenu() {
  dom.userMenuEmail.textContent = dom.userName.textContent;
  dom.userMenuAvatar.textContent = dom.userAvatar.textContent;
  dom.userMenu.hidden = false;
  dom.currentUser.setAttribute("aria-expanded", "true");
  dom.changePasswordBtn.focus();
  void loadStorage();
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
