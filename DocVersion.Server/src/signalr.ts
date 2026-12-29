import { state, dom } from "./state";
import { showErrorMessage } from "./messages";
import { getFiles, loadFile } from "./files";
import { closeFileHistory, getFilesHistory } from "./history";
import { setFileContentHeader } from "./preview";
import { fetchWithAuth, getFreshToken } from "./auth";

const RETRY_DELAY_MS = 30000;
let latestStart = 0;

const getFileName = (path: string) => path.slice(path.lastIndexOf("/") + 1);

const getParentPath = (path: string) =>
  path.slice(0, Math.max(path.lastIndexOf("/"), 0));

const isSameOrInside = (path: string, folder: string) =>
  `${path}/`.startsWith(`${folder}/`);

function shouldRefreshCurrentPath(path: string) {
  if (!path) return false;
  if (!state.currentPath) return !path.includes("/");
  return isSameOrInside(path, state.currentPath);
}

async function showAfter(refreshes: Promise<void>[], message: string) {
  await Promise.all(refreshes);
  showErrorMessage(message);
}

function handleDeleted(path: string) {
  const isOpenFileDeleted =
    !!state.currentFilePath && isSameOrInside(state.currentFilePath, path);
  const isCurrentFolderDeleted =
    !!state.currentPath && isSameOrInside(state.currentPath, path);

  const refreshes: Promise<void>[] = [];
  if (isCurrentFolderDeleted) {
    refreshes.push(getFiles(getParentPath(path), true));
  } else if (shouldRefreshCurrentPath(path)) {
    refreshes.push(getFiles(state.currentPath, true));
  }

  if (isOpenFileDeleted && state.isEditMode && !state.isSaving) {
    state.changedWhileEditing = true;
    void showAfter(
      refreshes,
      "This file was deleted elsewhere. Save to create it again.",
    );
    return;
  }

  if (isOpenFileDeleted && !state.isEditMode) {
    void import("./auth").then((m) => m.resetDetailsPanels());
  }
  if (isCurrentFolderDeleted) {
    void showAfter(refreshes, `The folder ${path} was deleted elsewhere.`);
  }
}

function handleRenamed(payload: string) {
  const [oldPath = "", newPath = ""] = payload.split("|");
  const getMovedPath = (path: string) =>
    path && isSameOrInside(path, oldPath)
      ? newPath + path.slice(oldPath.length)
      : path;

  const historyPath = state.activeHistoryFileName
    ? [state.currentPath, state.activeHistoryFileName].filter(Boolean).join("/")
    : "";
  const newHistoryPath = getMovedPath(historyPath);
  const newFilePath = getMovedPath(state.currentFilePath);
  const newCurrentPath = getMovedPath(state.currentPath);
  const isCurrentFolderMoved = newCurrentPath !== state.currentPath;
  const isOpenFileMoved = newFilePath !== state.currentFilePath;

  state.currentPath = newCurrentPath;
  if (isOpenFileMoved) {
    state.currentFilePath = newFilePath;
    setFileContentHeader(newFilePath);
  }

  const refreshes: Promise<void>[] = [];
  if (
    isCurrentFolderMoved ||
    shouldRefreshCurrentPath(oldPath) ||
    shouldRefreshCurrentPath(newPath)
  ) {
    refreshes.push(getFiles(state.currentPath, true));
  }

  if (newHistoryPath !== historyPath) {
    if (getParentPath(newHistoryPath) === state.currentPath) {
      refreshes.push(getFilesHistory(getFileName(newHistoryPath), true));
    } else {
      closeFileHistory();
    }
  }

  if (isOpenFileMoved && state.isEditMode) {
    void showAfter(
      refreshes,
      `This file was renamed or moved. It will be saved as ${newFilePath}`,
    );
  }
}

function refreshBinPanel() {
  if (dom.binPanel && dom.binPanel.style.display !== "none") {
    void import("./bin").then((m) => m.refreshBinPanel());
  }
}

function refreshAfterReconnect() {
  void getFiles(state.currentPath, true);
  refreshBinPanel();

  if (state.isEditMode) {
    state.changedWhileEditing = true;
  } else if (state.currentFilePath && state.currentFileIsEditable) {
    void loadFile(state.currentFilePath, "", true);
  }
}

// A removed account loses its connection. Any request that is refused with 401 also logs out.
function logoutIfRemoved() {
  fetchWithAuth("/api/files").catch(() => {});
}

export async function startSignalR(isRetry = false) {
  const token = localStorage.getItem("jwt");
  if (!token) return false;

  const start = ++latestStart;

  if (state.connection) {
    try {
      await state.connection.stop();
    } catch (error) {
      console.error("SignalR reconnect cleanup error:", error);
    }
  }

  const nextConnection = new (window as any).signalR.HubConnectionBuilder()
    .withUrl("/api/events/signalr", {
      accessTokenFactory: getFreshToken,
    })
    .withAutomaticReconnect({
      nextRetryDelayInMilliseconds: (context: { previousRetryCount: number }) => {
        if (context.previousRetryCount > 0) logoutIfRemoved();
        return Math.min(context.previousRetryCount * 5000, RETRY_DELAY_MS);
      },
    })
    .build();

  nextConnection.onreconnected(refreshAfterReconnect);

  nextConnection.on("Event", (type: number, path: string) => {
    switch (type) {
      case 0:
      case 1:
        {
          const refreshes: Promise<void>[] = [];
          if (shouldRefreshCurrentPath(path)) {
            refreshes.push(getFiles(state.currentPath, true));
          }

          if (
            state.activeHistoryFileName &&
            getParentPath(path) === state.currentPath &&
            getFileName(path) === state.activeHistoryFileName
          ) {
            refreshes.push(getFilesHistory(state.activeHistoryFileName, true));
          }

          if (path !== state.currentFilePath) break;
          if (!state.isEditMode) {
            void loadFile(path, "", true);
          } else if (!state.isSaving) {
            state.changedWhileEditing = true;
            void showAfter(
              refreshes,
              "This file was changed elsewhere. Your unsaved text is kept.",
            );
          }
        }
        break;
      case 2:
      case 7:
        handleDeleted(path);
        refreshBinPanel();
        break;
      case 8:
      case 9:
        handleRenamed(path);
        break;
      case 5:
      case 10:
      case 11:
      case 12:
        if (shouldRefreshCurrentPath(path)) {
          void getFiles(state.currentPath, true);
        }
        refreshBinPanel();
        break;
      default:
        console.log("Unknown event type:", type);
    }
  });

  try {
    await nextConnection.start();
    if (start !== latestStart || !localStorage.getItem("jwt")) {
      await nextConnection.stop();
      return false;
    }
    state.connection = nextConnection;
    if (isRetry) refreshAfterReconnect();
    return true;
  } catch (error) {
    console.error("SignalR connection error:", error);
    if (start !== latestStart) return false;
    if (!isRetry) showErrorMessage("Real-time updates are unavailable");
    state.connection = null;
    setTimeout(() => {
      if (start === latestStart) void startSignalR(true);
    }, RETRY_DELAY_MS);
    return false;
  }
}