import { state, dom } from "./state";
import { showErrorMessage } from "./messages";
import { getFiles, showFileContent } from "./files";
import { getFilesHistory } from "./history";
import { getFreshToken } from "./auth";

const RETRY_DELAY_MS = 30000;
let latestStart = 0;

function refreshAfterReconnect() {
  void getFiles(state.currentPath);
  if (dom.binPanel && dom.binPanel.style.display !== "none") {
    import("./bin").then((m) => m.refreshBinPanel());
  }

  if (state.isEditMode) {
    state.changedWhileEditing = true;
  } else if (state.currentFilePath && state.currentFileIsEditable) {
    void showFileContent(state.currentFileName);
  }
}

export async function startSignalR(isRetry = false) {
  const token = localStorage.getItem("jwt");
  if (!token) return false;

  const start = ++latestStart;

  const shouldRefreshCurrentPath = (path: string) => {
    if (!path) return false;
    if (!state.currentPath) return !path.includes("/");
    return (
      path === state.currentPath || path.startsWith(`${state.currentPath}/`)
    );
  };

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
      nextRetryDelayInMilliseconds: (context: { previousRetryCount: number }) =>
        Math.min(context.previousRetryCount * 5000, RETRY_DELAY_MS),
    })
    .build();

  nextConnection.onreconnected(refreshAfterReconnect);

  nextConnection.on("Event", (type: number, path: string) => {
    const getFileNameFromPath = (p: string) => {
      const parts = p.split("/");
      return parts[parts.length - 1];
    };
    const getParentPath = (p: string) => {
      const parts = p.split("/");
      parts.pop();
      return parts.join("/");
    };

    const warnWhileEditing = async (
      refreshes: Promise<void>[],
      message: string,
    ) => {
      await Promise.all(refreshes);
      if (state.isEditMode && !state.isSaving) showErrorMessage(message);
    };

    const fileName = getFileNameFromPath(path);
    const isInCurrentFolder = getParentPath(path) === state.currentPath;
    const isOpenFile = path === state.currentFilePath;

    if (isOpenFile && state.isEditMode && !state.isSaving) {
      state.changedWhileEditing = true;
    }

    switch (type) {
      case 0:
      case 1:
        {
          const refreshes: Promise<void>[] = [];
          if (shouldRefreshCurrentPath(path)) {
            refreshes.push(getFiles(state.currentPath));
          }

          if (
            isInCurrentFolder &&
            state.activeHistoryFileName &&
            fileName === state.activeHistoryFileName
          ) {
            refreshes.push(getFilesHistory(state.activeHistoryFileName));
          }

          if (isOpenFile && isInCurrentFolder && !state.isEditMode) {
            void showFileContent(state.currentFileName);
          } else if (isOpenFile && state.isEditMode && !state.isSaving) {
            void warnWhileEditing(
              refreshes,
              "This file was changed elsewhere. Your unsaved text is kept.",
            );
          }
        }
        break;
      case 2:
      case 5:
      case 7:
        {
          const refreshes = shouldRefreshCurrentPath(path)
            ? [getFiles(state.currentPath)]
            : [];

          if (isOpenFile && !state.isEditMode) {
            import("./auth").then((m) => m.resetDetailsPanels());
          } else if (isOpenFile) {
            void warnWhileEditing(
              refreshes,
              "This file was deleted elsewhere. Save to create it again.",
            );
          }

          if (dom.binPanel && dom.binPanel.style.display !== "none") {
            import("./bin").then((m) => m.refreshBinPanel());
          }
        }
        break;
      case 8:
      case 9:
      case 10:
      case 11:
      case 12:
        if (shouldRefreshCurrentPath(path)) {
          void getFiles(state.currentPath);
        }
        if (dom.binPanel && dom.binPanel.style.display !== "none") {
          import("./bin").then((m) => m.refreshBinPanel());
        }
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