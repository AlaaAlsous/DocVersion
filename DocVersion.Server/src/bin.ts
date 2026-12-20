import { dom, state } from "./state";
import {
  clearErrorMessage,
  showErrorMessage,
  showSuccessMessage,
} from "./messages";
import { confirmAction } from "./confirm";
import { fetchWithAuth, handleUnauthorizedResponse } from "./auth";
import { getFiles } from "./files";
import { showSpinner, hideSpinner } from "./index";
import { formatBytes } from "./utils";

export interface BinItemData {
  id: number;
  username: string;
  originalPath: string;
  storagePath: string;
  isFile: boolean;
  sizeBytes: number;
  deletedAt: string;
  expiresAt: string;
}

const binItemCache = new Map<number, { name: string; isFile: boolean }>();

export function closeBinPanel() {
  dom.binPanel.style.display = "none";
}

export async function refreshBinPanel() {
  try {
    const response = await fetchWithAuth("/api/files/bin");
    if (handleUnauthorizedResponse(response)) return;
    if (!response.ok) return;
    const items: BinItemData[] = await response.json();
    displayBinItems(items);
  } catch {}
}

export async function openBinPanel() {
  showSpinner();
  try {
    const response = await fetchWithAuth("/api/files/bin");

    if (handleUnauthorizedResponse(response)) {
      hideSpinner();
      return;
    }

    if (!response.ok) {
      hideSpinner();
      showErrorMessage("Failed to fetch bin items");
      return;
    }

    const items: BinItemData[] = await response.json();
    displayBinItems(items);
    dom.binPanel.style.display = "block";
    clearErrorMessage();
    hideSpinner();
  } catch (error) {
    hideSpinner();
    showErrorMessage("Error fetching bin items");
  }
}

function displayBinItems(items: BinItemData[]) {
  dom.binItemsList.innerHTML = "";

  if (items.length === 0) {
    dom.binItemsList.innerHTML =
      '<li class="bin-empty">No items in the bin</li>';
    hideEmptyBinButton();
    return;
  }

  showEmptyBinButton();

  items.forEach((item) => {
    binItemCache.set(item.id, { name: item.originalPath, isFile: item.isFile });
    const li = document.createElement("li");
    li.className = "bin-item";
    li.setAttribute("data-id", item.id.toString());

    const infoDiv = document.createElement("div");
    infoDiv.className = "bin-item-info";

    const nameSpan = document.createElement("span");
    nameSpan.className = "bin-item-name";
    nameSpan.textContent = item.isFile
      ? `📄 ${item.originalPath}`
      : `📁 ${item.originalPath}`;

    const metaSpan = document.createElement("span");
    metaSpan.className = "bin-item-meta";
    const deletedDate = new Date(item.deletedAt);
    const expiresDate = new Date(item.expiresAt);
    const daysLeft = Math.max(
      0,
      Math.ceil((expiresDate.getTime() - Date.now()) / (1000 * 60 * 60 * 24)),
    );
    metaSpan.textContent = `${formatBytes(item.sizeBytes)} · ${deletedDate.toLocaleDateString()} · ${daysLeft}d`;

    infoDiv.append(nameSpan, metaSpan);

    const actions = document.createElement("div");
    actions.className = "bin-item-actions";

    const restoreBtn = document.createElement("button");
    restoreBtn.className = "bin-restore-btn icon-btn";
    restoreBtn.setAttribute("aria-label", "Restore");
    restoreBtn.title = "Restore to original location";
    restoreBtn.addEventListener("click", async (e) => {
      e.stopPropagation();
      await restoreBinItem(item.id);
    });

    const deleteBtn = document.createElement("button");
    deleteBtn.className = "bin-delete-btn icon-btn";
    deleteBtn.setAttribute("aria-label", "Delete permanently");
    deleteBtn.title = "Permanently delete";
    deleteBtn.addEventListener("click", async (e) => {
      e.stopPropagation();
      const confirmed = await confirmAction({
        title: "Delete forever?",
        message: `"${item.originalPath}" is deleted for good. This cannot be undone.`,
        confirmText: "Delete Forever",
        danger: true,
      });
      if (confirmed) await permanentlyDeleteBinItem(item.id);
    });

    actions.append(restoreBtn, deleteBtn);
    li.append(infoDiv, actions);
    dom.binItemsList.appendChild(li);
  });
}

export async function restoreBinItem(binItemId: number) {
  showSpinner();
  try {
    const response = await fetchWithAuth(
      `/api/files/bin/restore/${binItemId}`,
      {
        method: "POST",
      },
    );

    if (handleUnauthorizedResponse(response)) {
      hideSpinner();
      return;
    }

    if (!response.ok) {
      hideSpinner();
      const data = await response.json().catch(() => ({}));
      showErrorMessage(data?.message || "Could not restore item");
      return;
    }

    await openBinPanel();
    await getFiles(state.currentPath);
    const cached = binItemCache.get(binItemId);
    const typeLabel = cached?.isFile ? "file" : "folder";
    const name = cached?.name ?? `#${binItemId}`;
    hideSpinner();
    showSuccessMessage(`Restored ${typeLabel}: ${name}`);
  } catch (error) {
    hideSpinner();
    showErrorMessage("Error restoring item");
  }
}

export async function emptyBin() {
  showSpinner();
  try {
    const response = await fetchWithAuth("/api/files/bin/empty", {
      method: "DELETE",
    });

    if (handleUnauthorizedResponse(response)) {
      hideSpinner();
      return;
    }

    if (!response.ok) {
      hideSpinner();
      showErrorMessage("Failed to empty bin");
      return;
    }

    dom.binItemsList.innerHTML =
      '<li class="bin-empty">No items in the bin</li>';
    hideEmptyBinButton();
    await getFiles(state.currentPath);
    hideSpinner();
    showSuccessMessage("Bin emptied");
  } catch (error) {
    hideSpinner();
    showErrorMessage("Error emptying bin");
  }
}

function showEmptyBinButton() {
  const existing = document.getElementById("emptyBinBtn");
  if (existing) return;

  const footer = document.createElement("div");
  footer.className = "bin-footer";
  footer.id = "binFooter";

  const btn = document.createElement("button");
  btn.id = "emptyBinBtn";
  btn.className = "bin-empty-btn";
  btn.textContent = "Empty Bin";
  btn.addEventListener("click", async () => {
    const confirmed = await confirmAction({
      title: "Empty the bin?",
      message: "Everything in the recycle bin is deleted for good. This cannot be undone.",
      confirmText: "Empty Bin",
      danger: true,
    });
    if (confirmed) await emptyBin();
  });

  footer.appendChild(btn);
  dom.binPanel.appendChild(footer);
}

function hideEmptyBinButton() {
  const btn = document.getElementById("emptyBinBtn");
  if (btn) btn.remove();
  const footer = document.getElementById("binFooter");
  if (footer) footer.remove();
}

export async function permanentlyDeleteBinItem(binItemId: number) {
  showSpinner();
  try {
    const response = await fetchWithAuth(
      `/api/files/bin/permanent/${binItemId}`,
      {
        method: "DELETE",
      },
    );

    if (handleUnauthorizedResponse(response)) {
      hideSpinner();
      return;
    }

    if (!response.ok) {
      hideSpinner();
      showErrorMessage("Failed to permanently delete item");
      return;
    }

    const binItemLi = dom.binItemsList.querySelector(
      `li.bin-item[data-id="${binItemId}"]`,
    );
    if (binItemLi) {
      binItemLi.remove();
    }

    if (dom.binItemsList.children.length === 0) {
      dom.binItemsList.innerHTML =
        '<li class="bin-empty">No items in the bin</li>';
      hideEmptyBinButton();
    }

    await getFiles(state.currentPath);
    const cached = binItemCache.get(binItemId);
    const typeLabel = cached?.isFile ? "file" : "folder";
    const name = cached?.name ?? `#${binItemId}`;
    hideSpinner();
    showSuccessMessage(`Permanently deleted ${typeLabel}: ${name}`);
  } catch (error) {
    hideSpinner();
    showErrorMessage("Error deleting item");
  }
}
