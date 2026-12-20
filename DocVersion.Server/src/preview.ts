import { dom, state } from "./state";
import { formatBytes, getResponseContentType, isTextContentType } from "./utils";
import { showSpinner, hideSpinner } from "./index";
import { loadFile } from "./files";
import { decodeText } from "./encoding";
import type { ExcelSheet } from "./excel-worker";

const EXCEL_TIMEOUT_MS = 15000;
const MAX_LINES_SHOWN_AT_ONCE = 5000;
const LINES_PER_BLOCK = 500;

declare global {
  interface Window {
    monacoEditorInstance?: any;
    monaco?: any;
    require?: any;
  }
}

function getLanguage(fileName: string): string {
  const ext = fileName.split(".").pop()?.toLowerCase();

  switch (ext) {
    case "js":
      return "javascript";
    case "ts":
      return "typescript";
    case "json":
      return "json";
    case "css":
      return "css";
    case "scss":
      return "scss";
    case "html":
      return "html";
    case "md":
      return "markdown";
    case "xml":
      return "xml";
    case "cs":
      return "csharp";
    case "py":
      return "python";
    case "java":
      return "java";
    case "cpp":
      return "cpp";
    case "c":
      return "c";
    case "sh":
      return "shell";
    case "yml":
    case "yaml":
      return "yaml";
    default:
      return "plaintext";
  }
}

function initMonaco(
  monacoDiv: HTMLElement,
  value: string,
  language: string,
): Promise<void> {
  return new Promise<void>((resolve, reject) => {
    if (window.monacoEditorInstance) {
      resolve();
      return;
    }

    if (!window.require) {
      reject("Monaco loader (require) saknas");
      return;
    }

    if (window.require.config) {
      window.require.config({
        paths: {
          vs: "/js/vendor/monaco/vs",
        },
      });
    }

    try {
      window.require(["vs/editor/editor.main"], () => {
        if (!window.monaco) {
          reject("Monaco API saknas");
          return;
        }

        window.monacoEditorInstance = window.monaco.editor.create(monacoDiv, {
          value,
          language,
          theme: "vs-dark",
          automaticLayout: true,
          minimap: { enabled: window.innerWidth > 640 },
          fontSize: window.innerWidth > 640 ? 14 : 16,
        });

        resolve();
      });
    } catch (err) {
      reject(err);
    }
  });
}

function sanitizePreviewHtml(html: string): string {
  const parser = new DOMParser();
  const doc = parser.parseFromString(html, "text/html");

  doc
    .querySelectorAll(
      "script, style, iframe, object, embed, link, meta, base, svg, math, form, input, button, textarea, select",
    )
    .forEach((node) => node.remove());

  doc.querySelectorAll("*").forEach((element) => {
    for (const attr of Array.from(element.attributes)) {
      const name = attr.name.toLowerCase();
      // Browsers ignore control characters and whitespace inside "javascript:".
      const value = attr.value.replace(/[\u0000-\u0020]/g, "").toLowerCase();
      if (name.startsWith("on")) {
        element.removeAttribute(attr.name);
        continue;
      }

      if (
        (name === "href" || name === "src") &&
        value.startsWith("javascript:")
      ) {
        element.removeAttribute(attr.name);
      }
    }
  });

  return doc.body.innerHTML;
}

export async function editFile() {
  showSpinner();
  try {
    if (!state.currentFileName || !state.currentFileIsEditable) return;

    state.isEditMode = true;
    state.changedWhileEditing = false;

    dom.fileContentBody.style.display = "none";
    dom.fileContentTextarea.style.display = "none";

    const monacoDiv = document.getElementById("monacoEditor");
    if (!monacoDiv) return;

    monacoDiv.style.display = "block";

    const language = getLanguage(state.currentFileName);
    const content = state.currentFileText;

    try {
      await initMonaco(monacoDiv, content, language);
    } catch (e) {
      console.error("Monaco failed:", e);
      return;
    }

    const editor = window.monacoEditorInstance;
    if (!editor) return;

    const model = editor.getModel();
    if (model) {
      if (editor.getValue() !== content) {
        editor.setValue(content);
      }

      window.monaco.editor.setModelLanguage(model, language);
    }
    state.editorStartText = editor.getValue();

    window.monaco.editor.setTheme("vs-dark");

    dom.shareBtn.style.display = "none";
    dom.stopSharingBtn.style.display = "none";
    dom.editBtn.style.display = "none";
    dom.saveBtn.style.display = "inline-flex";
    dom.cancelBtn.style.display = "inline-flex";
  } finally {
    hideSpinner();
  }
}

export function hasUnsavedText(): boolean {
  return (
    state.isEditMode &&
    !!window.monacoEditorInstance &&
    window.monacoEditorInstance.getValue() !== state.editorStartText
  );
}

export function cancelEdit() {
  showSpinner();
  try {
    state.isEditMode = false;

    dom.fileContentBody.style.display = "block";
    dom.fileContentTextarea.style.display = "none";

    const monacoDiv = document.getElementById("monacoEditor");
    if (monacoDiv) {
      monacoDiv.style.display = "none";
    }

    updateEditorActions();
  } finally {
    hideSpinner();
  }

  if (state.changedWhileEditing) void loadFile(state.currentFilePath);
}

export function revokePreviewObjectUrl(): void {
  if (!state.activePreviewObjectUrl) return;
  URL.revokeObjectURL(state.activePreviewObjectUrl);
  state.activePreviewObjectUrl = null;
}

export function resetPreviewSurface(): void {
  revokePreviewObjectUrl();
  state.isEditMode = false;
  dom.fileContentBody.innerHTML = "";
  dom.fileContentBody.classList.remove(
    "media-preview",
    "binary-preview",
    "word-preview",
    "excel-preview",
  );

  const monacoDiv = document.getElementById("monacoEditor");
  if (monacoDiv) {
    monacoDiv.style.display = "none";
    if (window.monacoEditorInstance) {
      window.monacoEditorInstance.dispose();
      window.monacoEditorInstance = null;
    }
    monacoDiv.innerHTML = "";
  }
}

export function updateEditorActions() {
  dom.editBtn.style.display = "inline-flex";
  dom.editBtn.style.visibility = state.currentFileIsEditable
    ? "visible"
    : "hidden";
  dom.shareBtn.style.display = state.currentFilePath ? "inline-flex" : "none";
  dom.stopSharingBtn.style.display =
    state.currentFilePath && state.currentFileIsShared
      ? "inline-flex"
      : "none";
  dom.saveBtn.style.display = "none";
  dom.cancelBtn.style.display = "none";
}

export function setFileContentHeader(filePath = "", contextLabel = "") {
  dom.fileContentTitle.textContent = "File Content";

  if (!filePath) {
    dom.fileContentPath.textContent = "";
    dom.fileContentPath.style.display = "none";
    return;
  }

  dom.fileContentPath.textContent = contextLabel
    ? `${filePath} (${contextLabel})`
    : filePath;
  dom.fileContentPath.style.display = "inline-block";
}

function createLineRows(lines: string[], firstLine: number): HTMLElement[] {
  return lines.map((line, idx) => {
    const row = document.createElement("div");
    row.className = "file-preview-line";
    const num = document.createElement("span");
    num.className = "file-preview-linenum";
    num.textContent = (firstLine + idx + 1).toString();
    const code = document.createElement("span");
    code.className = "file-preview-code";
    code.textContent = line || "\u200B";
    row.append(num, code);
    return row;
  });
}

// A large file would freeze the page, so its lines are created when they are scrolled into view.
function showLinesOnScroll(container: HTMLElement, lines: string[]) {
  const firstLines = new Map<Element, number>();
  const observer = new IntersectionObserver(
    (entries) => {
      for (const { target, isIntersecting } of entries) {
        if (!isIntersecting) continue;
        observer.unobserve(target);
        const firstLine = firstLines.get(target) ?? 0;
        target.append(
          ...createLineRows(
            lines.slice(firstLine, firstLine + LINES_PER_BLOCK),
            firstLine,
          ),
        );
        (target as HTMLElement).style.height = "";
      }
    },
    { root: dom.fileContentBody, rootMargin: "1000px 0px" },
  );

  container.append(...createLineRows([""], 0));
  const lineHeight = container.getBoundingClientRect().height;
  container.replaceChildren();

  for (let line = 0; line < lines.length; line += LINES_PER_BLOCK) {
    const block = document.createElement("div");
    const lineCount = Math.min(LINES_PER_BLOCK, lines.length - line);
    block.style.height = `${lineCount * lineHeight}px`;
    firstLines.set(block, line);
    container.append(block);
    observer.observe(block);
  }
}

export function showTextPreview(
  text: string,
  { editable = true }: { editable?: boolean } = {},
) {
  resetPreviewSurface();

  dom.fileContentBody.textContent = text || "This file is empty.";
  dom.fileContentTextarea.value = text || "";
  state.currentFileText = text;
  state.currentFileIsEditable = editable;
  state.isEditMode = false;

  dom.fileContentBody.style.display = "block";
  dom.fileContentTextarea.style.display = "none";
  updateEditorActions();

  const monacoDiv = document.getElementById("monacoEditor");
  if (monacoDiv) {
    monacoDiv.style.display = "none";
    if (window.monacoEditorInstance) {
      window.monacoEditorInstance.dispose();
      window.monacoEditorInstance = null;
    }
    monacoDiv.innerHTML = "";
  }

  if (text && text.length > 0) {
    const lines = text.split("\n");
    const container = document.createElement("div");
    container.className = "file-preview-lines";
    dom.fileContentBody.innerHTML = "";
    dom.fileContentBody.appendChild(container);
    if (lines.length > MAX_LINES_SHOWN_AT_ONCE) {
      showLinesOnScroll(container, lines);
    } else {
      container.append(...createLineRows(lines, 0));
    }
  } else {
    dom.fileContentBody.textContent = text || "This file is empty.";
  }
}

export function showBinaryPreviewMessage(message: string) {
  resetPreviewSurface();

  dom.fileContentBody.classList.add("binary-preview");
  dom.fileContentBody.textContent = message;
  dom.fileContentTextarea.value = "";
  state.currentFileIsEditable = false;
  state.isEditMode = false;

  dom.fileContentBody.style.display = "block";
  dom.fileContentTextarea.style.display = "none";
  updateEditorActions();
}

export function showMediaPreview(blob: Blob, tagName: string) {
  resetPreviewSurface();

  state.activePreviewObjectUrl = URL.createObjectURL(blob);
  let mediaElement: HTMLImageElement | HTMLVideoElement | HTMLAudioElement;
  if (tagName === "img") {
    mediaElement = document.createElement("img");
    mediaElement.src = state.activePreviewObjectUrl!;
    mediaElement.className = "file-preview-media";
    mediaElement.alt = state.currentFileName || "Image preview";
  } else if (tagName === "video") {
    mediaElement = document.createElement("video");
    mediaElement.src = state.activePreviewObjectUrl!;
    mediaElement.className = "file-preview-media";
    mediaElement.controls = true;
    mediaElement.preload = "metadata";
  } else if (tagName === "audio") {
    mediaElement = document.createElement("audio");
    mediaElement.src = state.activePreviewObjectUrl!;
    mediaElement.className = "file-preview-media";
    mediaElement.controls = true;
    mediaElement.preload = "metadata";
  } else {
    mediaElement = document.createElement(tagName) as any;
    (mediaElement as any).src = state.activePreviewObjectUrl!;
    mediaElement.className = "file-preview-media";
  }

  dom.fileContentBody.classList.add("media-preview");
  dom.fileContentBody.appendChild(mediaElement);
  dom.fileContentTextarea.value = "";
  state.currentFileIsEditable = false;
  state.isEditMode = false;

  dom.fileContentBody.style.display = "block";
  dom.fileContentTextarea.style.display = "none";
  updateEditorActions();
}

export async function showWordPreview(blob: Blob) {
  const request = state.previewRequest;
  resetPreviewSurface();

  dom.fileContentBody.classList.add("word-preview");
  dom.fileContentTextarea.value = "";
  state.currentFileIsEditable = false;
  state.isEditMode = false;
  dom.fileContentBody.style.display = "block";
  dom.fileContentTextarea.style.display = "none";
  updateEditorActions();

  try {
    const arrayBuffer = await blob.arrayBuffer();
    const result = await (window as any).mammoth.convertToHtml({ arrayBuffer });
    if (request !== state.previewRequest) return;
    const container = document.createElement("div");
    container.className = "word-preview-content";
    container.innerHTML = sanitizePreviewHtml(result.value);
    dom.fileContentBody.appendChild(container);
  } catch {
    if (request !== state.previewRequest) return;
    dom.fileContentBody.classList.remove("word-preview");
    dom.fileContentBody.classList.add("binary-preview");
    dom.fileContentBody.textContent =
      "Could not render this Word document. Use Download instead.";
  }
}

// The file is read in a worker, so a harmful file cannot change or freeze the page.
async function readExcelFile(blob: Blob): Promise<ExcelSheet[]> {
  const data = await blob.arrayBuffer();
  const worker = new Worker("/js/excel-worker.js", { type: "module" });

  try {
    return await new Promise<ExcelSheet[]>((resolve, reject) => {
      setTimeout(
        () => reject(new Error("Reading the Excel file took too long")),
        EXCEL_TIMEOUT_MS,
      );
      worker.onmessage = (event) => resolve(event.data);
      worker.onerror = (event) => reject(new Error(event.message));
      worker.postMessage(data, [data]);
    });
  } finally {
    worker.terminate();
  }
}

function createExcelTable(sheet: ExcelSheet): HTMLTableElement {
  const table = document.createElement("table");
  for (const row of sheet.rows) {
    const tableRow = table.insertRow();
    for (const cell of row) {
      const tableCell = tableRow.insertCell();
      tableCell.textContent = cell.text;
      tableCell.colSpan = cell.colSpan;
      tableCell.rowSpan = cell.rowSpan;
    }
  }
  return table;
}

export async function showExcelPreview(blob: Blob) {
  const request = state.previewRequest;
  resetPreviewSurface();

  dom.fileContentBody.classList.add("excel-preview");
  dom.fileContentTextarea.value = "";
  state.currentFileIsEditable = false;
  state.isEditMode = false;
  dom.fileContentBody.style.display = "block";
  dom.fileContentTextarea.style.display = "none";
  updateEditorActions();

  try {
    const sheets = await readExcelFile(blob);
    if (request !== state.previewRequest) return;

    const container = document.createElement("div");
    container.className = "excel-preview-content";

    for (const sheet of sheets) {
      const sheetContainer = document.createElement("div");
      sheetContainer.className = "excel-sheet";

      const heading = document.createElement("h3");
      heading.textContent = sheet.name;
      sheetContainer.append(heading, createExcelTable(sheet));

      if (sheet.isCut) {
        const notice = document.createElement("p");
        notice.className = "excel-cut-notice";
        notice.textContent =
          "Only a part of this sheet is shown. Use Download to see all of it.";
        sheetContainer.append(notice);
      }

      container.appendChild(sheetContainer);
    }

    dom.fileContentBody.appendChild(container);
  } catch (err) {
    if (request !== state.previewRequest) return;
    console.error("Excel preview error:", err);
    dom.fileContentBody.classList.remove("excel-preview");
    dom.fileContentBody.classList.add("binary-preview");
    dom.fileContentBody.textContent =
      "Could not render this Excel document. Use Download instead.";
  }
}

export function showPdfPreview(blob: Blob) {
  resetPreviewSurface();

  state.activePreviewObjectUrl = URL.createObjectURL(blob);
  const embed = document.createElement("embed");
  embed.src = state.activePreviewObjectUrl;
  embed.type = "application/pdf";
  embed.className = "file-preview-pdf";

  dom.fileContentBody.classList.add("media-preview");
  dom.fileContentBody.appendChild(embed);
  dom.fileContentTextarea.value = "";
  state.currentFileIsEditable = false;
  state.isEditMode = false;

  dom.fileContentBody.style.display = "block";
  dom.fileContentTextarea.style.display = "none";
  updateEditorActions();
}

const MAX_TEXT_PREVIEW_BYTES = 20 * 1024 * 1024;
const MAX_PREVIEW_BYTES = 100 * 1024 * 1024;

const WORD_TYPES = [
  "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
  "application/msword",
];

const EXCEL_TYPES = [
  "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
  "application/vnd.ms-excel",
];

function canPreview(contentType: string) {
  return (
    contentType.startsWith("image/") ||
    contentType.startsWith("video/") ||
    contentType.startsWith("audio/") ||
    contentType === "application/pdf" ||
    WORD_TYPES.includes(contentType) ||
    EXCEL_TYPES.includes(contentType) ||
    isTextContentType(contentType)
  );
}

function getResponseSize(response: Response) {
  const size = response.headers.get("Content-Length") ?? response.headers.get("X-Bytes");
  return size === null ? NaN : Number(size);
}

function showPreviewHeader(response: Response, filePath: string, contextLabel: string) {
  state.currentFilePath = filePath;
  if (response.headers.has("X-Shared")) {
    state.currentFileIsShared = response.headers.get("X-Shared") === "true";
  }
  setFileContentHeader(filePath, contextLabel);
}

export async function renderFilePreview(
  response: Response,
  filePath: string,
  contextLabel: string,
  request: number,
) {
  const contentType = getResponseContentType(response);
  const size = getResponseSize(response);
  const maxBytes = isTextContentType(contentType) ? MAX_TEXT_PREVIEW_BYTES : MAX_PREVIEW_BYTES;

  if (!canPreview(contentType) || size > maxBytes) {
    void response.body?.cancel().catch(() => {});
    if (request !== state.previewRequest || state.isEditMode) return;

    showPreviewHeader(response, filePath, contextLabel);
    showBinaryPreviewMessage(
      size > maxBytes
        ? `This file is too large to preview (${formatBytes(size)}). Use Download instead.`
        : contentType
          ? `Preview is not available for this file type (${contentType}). Use Download instead.`
          : "Preview is not available for this file type. Use Download instead.",
    );
    return;
  }

  const blob = await response.blob();
  const decoded = isTextContentType(contentType)
    ? decodeText(new Uint8Array(await blob.arrayBuffer()))
    : null;

  if (request !== state.previewRequest || state.isEditMode) return;

  showPreviewHeader(response, filePath, contextLabel);

  if (contentType.startsWith("image/")) {
    showMediaPreview(blob, "img");
    return;
  }

  if (contentType.startsWith("video/")) {
    showMediaPreview(blob, "video");
    return;
  }

  if (contentType.startsWith("audio/")) {
    showMediaPreview(blob, "audio");
    return;
  }

  if (contentType === "application/pdf") {
    showPdfPreview(blob);
    return;
  }

  if (WORD_TYPES.includes(contentType)) {
    await showWordPreview(blob);
    return;
  }

  if (EXCEL_TYPES.includes(contentType)) {
    await showExcelPreview(blob);
    return;
  }

  if (decoded) {
    state.currentFileEncoding = decoded.encoding;
    showTextPreview(decoded.text);
    return;
  }

  showBinaryPreviewMessage(
    contentType
      ? `Preview is not available for this file type (${contentType}). Use Download instead.`
      : "Preview is not available for this file type. Use Download instead.",
  );
}
