import { dom, state } from "./state";
import { toApiPath, getServerMessage } from "./utils";
import {
  clearErrorMessage,
  showErrorMessage,
  showSuccessMessage,
} from "./messages";
import { renderFilePreview } from "./preview";
import { fetchWithAuth, handleUnauthorizedResponse } from "./auth";
import { showFileContent, getFiles, warnAboutUnsavedEdit } from "./files";

export function closeFileHistory() {
  state.activeHistoryFileName = "";
  state.activeHistoryEntries = [];
  state.historyCursor = -1;
  dom.historyBox.style.display = "none";
}

// The newest entry is the current version, so stepping back starts at the second one.
function getOlderCursor() {
  return state.historyCursor < 0 ? 1 : state.historyCursor + 1;
}

export function updateHistoryNavigationUi() {
  const statusEl = dom.historyBox.querySelector("#historyNavStatus");
  const backBtn = dom.historyBox.querySelector("#historyBackBtn");
  const forwardBtn = dom.historyBox.querySelector("#historyForwardBtn");

  if (!statusEl || !backBtn || !forwardBtn) return;

  const canGoOlder = getOlderCursor() < state.activeHistoryEntries.length;
  const canGoNewer = state.historyCursor >= 0;

  statusEl.textContent =
    state.historyCursor === -1
      ? "Current version"
      : `Version ${state.activeHistoryEntries[state.historyCursor].version}`;

  (backBtn as any).disabled = !canGoOlder;
  (forwardBtn as any).disabled = !canGoNewer;
}

export async function showHistoryVersionContent(
  fileName: string,
  version: number,
) {
  const filePath = state.currentPath
    ? `${state.currentPath}/${fileName}`
    : fileName;
  const encodedFilePath = toApiPath(filePath);
  const request = ++state.previewRequest;

  try {
    const response = await fetchWithAuth(
      `/api/files/history/${encodedFilePath}?version=${version}`,
    );

    if (handleUnauthorizedResponse(response)) {
      return;
    }

    if (!response.ok) {
      showErrorMessage("Failed to load history version");
      return;
    }

    await renderFilePreview(response, filePath, `History v${version}`, request);

    clearErrorMessage();
  } catch (error) {
    showErrorMessage("Error loading history version");
  }
}

export async function navigateHistory(direction: number) {
  if (!state.activeHistoryFileName) return;
  if (state.isEditMode) return;

  if (direction < 0) {
    const olderCursor = getOlderCursor();
    if (olderCursor >= state.activeHistoryEntries.length) return;
    state.historyCursor = olderCursor;
    await showHistoryVersionContent(
      state.activeHistoryFileName,
      state.activeHistoryEntries[state.historyCursor].version,
    );
  } else if (direction > 0) {
    if (state.historyCursor < 0) return;

    if (state.historyCursor <= 1) {
      state.historyCursor = -1;
      await showFileContent(state.activeHistoryFileName);
    } else {
      state.historyCursor -= 1;
      await showHistoryVersionContent(
        state.activeHistoryFileName,
        state.activeHistoryEntries[state.historyCursor].version,
      );
    }
  }

  updateHistoryNavigationUi();
}

export async function getFilesHistory(filename: string, isBackground = false) {
  const filePath = state.currentPath
    ? `${state.currentPath}/${filename}`
    : filename;
  const encodedFilePath = toApiPath(filePath);

  try {
    const response = await fetchWithAuth(
      `/api/files/history/${encodedFilePath}`,
    );

    if (handleUnauthorizedResponse(response)) {
      return;
    }

    if (!response.ok) {
      if (response.status === 404) {
        displayFileHistory(filename, []);
        if (!isBackground) clearErrorMessage();
        return;
      }
      showErrorMessage("Failed to fetch file history");
      return;
    }

    const history = await response.json();
    state.activeHistoryEntries = history;
    state.historyCursor = -1;
    displayFileHistory(filename, history);
    if (!isBackground) clearErrorMessage();
  } catch (error) {
    showErrorMessage("Error fetching file history");
  }
}

export async function restoreFileVersion(filename: string, version: number) {
  if (warnAboutUnsavedEdit()) return;

  const filePath = state.currentPath
    ? `${state.currentPath}/${filename}`
    : filename;
  const encodedFilePath = toApiPath(filePath);

  try {
    const response = await fetchWithAuth(
      `/api/files/restore/${encodedFilePath}?version=${version}`,
      {
        method: "POST",
      },
    );

    if (handleUnauthorizedResponse(response)) {
      return;
    }

    if (!response.ok) {
      showErrorMessage(
        (await getServerMessage(response)) ||
          "Failed to restore file version",
      );
      return;
    }

    await showFileContent(filename, `Restored v${version}`);
    await getFiles(state.currentPath);
    await getFilesHistory(filename);
    showSuccessMessage(`File restored successfully (v${version})`);
  } catch (error) {
    showErrorMessage("Error restoring file version");
  }
}

export function displayFileHistory(
  filename: string,
  history: { version: number; createdAt: string }[],
) {
  state.activeHistoryFileName = filename;
  state.activeHistoryEntries = history;
  state.historyCursor = -1;
  dom.historyBox.innerHTML = "";

  const header = document.createElement("div");
  header.className = "history-header";

  const title = document.createElement("h3");
  title.textContent = `History: ${filename}`;

  const closeBtn = document.createElement("button");
  closeBtn.id = "closeHistoryBtn";
  closeBtn.className = "metadata-close-btn";
  closeBtn.type = "button";
  closeBtn.setAttribute("aria-label", "Close history");
  closeBtn.textContent = "X";

  header.append(title, closeBtn);

  const nav = document.createElement("div");
  nav.className = "history-nav";
  nav.setAttribute("role", "group");
  nav.setAttribute("aria-label", "History navigation");

  const backBtn = document.createElement("button");
  backBtn.id = "historyBackBtn";
  backBtn.className = "history-nav-btn";
  backBtn.type = "button";
  backBtn.textContent = "← Older";

  const navStatus = document.createElement("span");
  navStatus.id = "historyNavStatus";
  navStatus.className = "history-nav-status";
  navStatus.textContent = "Current version";

  const forwardBtn = document.createElement("button");
  forwardBtn.id = "historyForwardBtn";
  forwardBtn.className = "history-nav-btn";
  forwardBtn.type = "button";
  forwardBtn.textContent = "Newer →";

  nav.append(backBtn, navStatus, forwardBtn);

  const list = document.createElement("ul");
  list.className = "history-list";

  dom.historyBox.append(header, nav, list);

  closeBtn.addEventListener("click", closeFileHistory);
  backBtn.addEventListener("click", () => navigateHistory(-1));
  forwardBtn.addEventListener("click", () => navigateHistory(1));

  if (history.length === 0) {
    const li = document.createElement("li");
    li.className = "history-item";
    li.textContent = "No previous versions";
    list.appendChild(li);
  }
  history.forEach((h) => {
    const li = document.createElement("li");
    li.className = "history-item";

    const versionSpan = document.createElement("span");
    versionSpan.className = "history-version";
    versionSpan.textContent = `V.${h.version}`;

    const dateSpan = document.createElement("span");
    dateSpan.className = "history-date";
    dateSpan.textContent = new Date(h.createdAt).toLocaleString();

    const restoreBtn = document.createElement("button");
    restoreBtn.className = "history-restore-btn";
    restoreBtn.textContent = "Restore";
    restoreBtn.addEventListener("click", () =>
      restoreFileVersion(filename, h.version),
    );

    li.append(versionSpan, dateSpan, restoreBtn);
    list.appendChild(li);
  });

  dom.historyBox.style.display = "flex";
  updateHistoryNavigationUi();
}
