import { dom, state, DEFAULT_PREVIEW_TEXT } from "./state";
import {
  setFileContentHeader,
  resetPreviewSurface,
  updateEditorActions,
} from "./preview";
import {
  getFiles,
  showFileContent,
  showItemMetadata,
  downloadFile,
  downloadFolderAsZip,
  showDeleteConfirmation,
  warnAboutUnsavedEdit,
} from "./files";
import { getFilesHistory } from "./history";
import { showSpinner, hideSpinner } from "./index";

let openedWithKeyboard = false;

function makeRowKeyboardFriendly(row: HTMLElement) {
  row.tabIndex = 0;
  row.addEventListener("keydown", (event: KeyboardEvent) => {
    if (event.target !== row) return;

    if (event.key === "ArrowDown" || event.key === "ArrowUp") {
      event.preventDefault();
      const rows = [...dom.fileList.querySelectorAll("li[tabindex]")] as HTMLElement[];
      const index = rows.indexOf(row) + (event.key === "ArrowDown" ? 1 : -1);
      rows[Math.max(0, Math.min(rows.length - 1, index))]?.focus();
      return;
    }

    if (event.key !== "Enter" && event.key !== " ") return;
    event.preventDefault();
    openedWithKeyboard = true;
    row.click();
  });
}

function closeActions(except?: HTMLElement) {
  dom.fileList.querySelectorAll(".item-actions.open").forEach((actions: HTMLElement) => {
    if (actions !== except) actions.classList.remove("open");
  });
}

document.addEventListener("click", () => closeActions());

// Hovering or tabbing to the buttons shows them with CSS. A touch screen has neither, so there a tap does it.
function createActions(buttons: HTMLElement[]): HTMLElement {
  const actions = document.createElement("div");
  actions.className = "item-actions";

  const buttonGroup = document.createElement("div");
  buttonGroup.className = "item-buttons";
  buttonGroup.append(...buttons);

  const moreBtn = document.createElement("button");
  moreBtn.type = "button";
  moreBtn.className = "item-more";
  moreBtn.textContent = "⋮";
  moreBtn.tabIndex = -1;
  moreBtn.setAttribute("aria-label", "Show actions");
  moreBtn.addEventListener("click", (event) => {
    event.stopPropagation();
    closeActions(actions);
    actions.classList.toggle("open");
  });
  actions.addEventListener("pointerleave", (event) => {
    // A finger also leaves when it is lifted.
    if (event.pointerType === "mouse") closeActions();
  });

  actions.append(buttonGroup, moreBtn);
  return actions;
}

function focusFirstRowAfterKeyboardOpen() {
  if (!openedWithKeyboard) return;
  openedWithKeyboard = false;
  (dom.fileList.querySelector("li[tabindex]") as HTMLElement | null)?.focus();
}

export function displayFiles(files: Record<string, { file: boolean }>) {
  state.allFiles = files;
  renderFileList();
}

function getSearchQuery(): string {
  return state.searchQuery.toLowerCase().trim();
}

function matchesQuery(name: string, query: string): boolean {
  if (!query) return true;
  return name.toLowerCase().includes(query);
}

function clearFilePreview() {
  setFileContentHeader();
  resetPreviewSurface();
  dom.fileContentBody.textContent = DEFAULT_PREVIEW_TEXT;
  dom.fileContentBody.style.display = "block";
  dom.fileContentTextarea.value = "";
  dom.fileContentTextarea.style.display = "none";
  state.currentFilePath = "";
  state.currentFileIsEditable = false;
  updateEditorActions();
}

export function renderFileList() {
  dom.fileList.innerHTML = "";

  const files = state.allFiles;
  const query = getSearchQuery();

  const fileNames = Object.keys(files);
  const pathPrefix = state.currentPath ? `${state.currentPath}/` : "";
  if (
    state.currentFilePath &&
    !state.isEditMode &&
    !fileNames.some((name) => pathPrefix + name === state.currentFilePath)
  ) {
    clearFilePreview();
  }
  if (
    state.activeHistoryFileName &&
    !fileNames.includes(state.activeHistoryFileName)
  ) {
    if (dom.historyBox) dom.historyBox.style.display = "none";
    state.activeHistoryFileName = "";
    state.activeHistoryEntries = [];
    state.historyCursor = -1;
  }
  if (dom.metadataBox && state.currentFileName === "") {
    dom.metadataBox.style.display = "none";
  }

  function setActiveItem(li: HTMLElement) {
    dom.fileList
      .querySelectorAll("li.active")
      .forEach((el: HTMLElement) => el.classList.remove("active"));
    li.classList.add("active");
  }

  if (state.currentPath) {
    const backItem = document.createElement("li");
    backItem.classList.add("folder");

    const backLabel = document.createElement("span");
    backLabel.classList.add("item-label");
    backLabel.textContent = "..";

    backItem.append(backLabel);
    backItem.style.cursor = "pointer";
    backItem.addEventListener("click", async () => {
      showSpinner();
      await getFiles(state.currentPath.split("/").slice(0, -1).join("/"));
      hideSpinner();
      focusFirstRowAfterKeyboardOpen();
    });
    makeRowKeyboardFriendly(backItem);

    dom.fileList.appendChild(backItem);
  }

  const filteredEntries = Object.entries(files).filter(([name]) =>
    matchesQuery(name, query),
  );

  if (filteredEntries.length === 0) {
    const emptyItem = document.createElement("li");
    emptyItem.textContent = query ? "No results found" : "No files found";
    dom.fileList.appendChild(emptyItem);
    return;
  }

  const sortedItems = filteredEntries.sort(
    (a: [string, { file: boolean }], b: [string, { file: boolean }]) => {
      const aIsFile = a[1].file;
      const bIsFile = b[1].file;
      if (aIsFile !== bIsFile) return aIsFile ? 1 : -1;
      return a[0].localeCompare(b[0], "sv");
    },
  );

  sortedItems.forEach(([name, metadata]: [string, { file: boolean }]) => {
    const listItem = document.createElement("li");
    const itemLabel = document.createElement("span");
    const downloadBtn = document.createElement("button");
    const delBtn = document.createElement("button");
    const historyBtn = document.createElement("button");
    const renameBtn = document.createElement("button");
    const metaBtn = document.createElement("button");
    const itemPath = pathPrefix + name;

    itemLabel.classList.add("item-label");

    const labelText = document.createElement("span");
    labelText.className = "item-label-text";
    itemLabel.appendChild(labelText);

    delBtn.textContent = "";
    delBtn.classList.add("icon-btn", "icon-btn-delete");
    delBtn.title = "Delete";
    delBtn.setAttribute("aria-label", "Delete");
    delBtn.addEventListener("click", (event) => {
      event.preventDefault();
      event.stopPropagation();
      void showDeleteConfirmation(name, itemPath, metadata.file);
    });

    downloadBtn.textContent = "";
    downloadBtn.classList.add("icon-btn", "icon-btn-download");
    downloadBtn.title = "Download";
    downloadBtn.setAttribute("aria-label", "Download");

    historyBtn.textContent = "";
    historyBtn.classList.add("icon-btn", "icon-btn-history");
    historyBtn.title = "View history";
    historyBtn.setAttribute("aria-label", "View file history");
    historyBtn.addEventListener("click", async (event) => {
      event.preventDefault();
      event.stopPropagation();
      if (metadata.file && warnAboutUnsavedEdit()) return;
      showSpinner();
      if (metadata.file) {
        await showItemMetadata(name);
        await showFileContent(name);
      }
      await getFilesHistory(name);
      hideSpinner();
    });

    if (metadata.file) {
      downloadBtn.addEventListener("click", async (event) => {
        event.preventDefault();
        event.stopPropagation();
        showSpinner();
        await downloadFile(name);
        hideSpinner();
      });
    } else {
      downloadBtn.addEventListener("click", async (event) => {
        event.preventDefault();
        event.stopPropagation();
        showSpinner();
        await downloadFolderAsZip(name);
        hideSpinner();
      });
    }

    renameBtn.textContent = "";
    renameBtn.classList.add("icon-btn", "icon-btn-rename");
    renameBtn.title = "Rename";
    renameBtn.setAttribute("aria-label", "Rename");
    renameBtn.addEventListener("click", (event) => {
      event.preventDefault();
      event.stopPropagation();

      if (listItem.querySelector("input.rename-input")) return;
      const currentName = name;
      const isFolder = !metadata.file;
      const input = document.createElement("input");
      input.type = "text";
      input.value = currentName;
      input.className = "rename-input";
      input.setAttribute("maxlength", "255");
      itemLabel.textContent = "";
      itemLabel.appendChild(input);
      input.focus();
      input.select();
      input.addEventListener("click", (e) => e.stopPropagation());
      input.addEventListener("keydown", (e) => {
        if (e.key === "Enter") {
          input.blur();
        } else if (e.key === "Escape") {
          input.value = "";
          input.blur();
        }
      });
      function restoreLabelText() {
        itemLabel.innerHTML = "";
        const restored = document.createElement("span");
        restored.className = "item-label-text";
        restored.textContent = currentName;
        itemLabel.appendChild(restored);
      }
      input.addEventListener("blur", () => {
        const newName = input.value.trim();
        if (newName && newName !== currentName) {
          const newPath = pathPrefix + newName;
          import("./files").then((m) =>
            m.renameItem(itemPath, newPath, isFolder, currentName, newName),
          );
        }
        restoreLabelText();
      });
    });

    metaBtn.textContent = "";
    metaBtn.classList.add("icon-btn", "icon-btn-metadata");
    metaBtn.title = "Show metadata";
    metaBtn.setAttribute("aria-label", "Show metadata");
    metaBtn.addEventListener("click", (event) => {
      event.preventDefault();
      event.stopPropagation();
      showItemMetadata(name);
    });

    if (metadata.file) {
      listItem.classList.add("file");
      labelText.textContent = name;
      listItem.style.cursor = "pointer";
      listItem.addEventListener("click", async () => {
        openedWithKeyboard = false;
        if (warnAboutUnsavedEdit()) return;
        showSpinner();
        setActiveItem(listItem);
        await showItemMetadata(name);
        await showFileContent(name);
        if (dom.historyBox.style.display !== "none") {
          await getFilesHistory(name);
        }
        hideSpinner();
      });
    } else {
      listItem.classList.add("folder");
      labelText.textContent = name;
      listItem.style.cursor = "pointer";
      listItem.style.background = "rgba(188, 153, 56, 0.10)";
      listItem.addEventListener("click", async () => {
        showSpinner();
        setActiveItem(listItem);
        await showItemMetadata(name);
        await getFiles(itemPath);
        hideSpinner();
        focusFirstRowAfterKeyboardOpen();
      });
    }

    const infoBtn = metadata.file ? historyBtn : metaBtn;
    listItem.append(itemLabel, createActions([downloadBtn, infoBtn, renameBtn, delBtn]));
    makeRowKeyboardFriendly(listItem);
    dom.fileList.appendChild(listItem);
  });
}
