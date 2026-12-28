import { dom, state, DEFAULT_PREVIEW_TEXT } from "./state";
import {
  clearErrorMessage,
  clearModalError,
  showModalError,
  showModalNotice,
  showModalSuccess,
} from "./messages";
import { getServerMessage } from "./utils";
import {
  resetPreviewSurface,
  updateEditorActions,
  setFileContentHeader,
} from "./preview";
import { startSignalR } from "./signalr";
import { getFiles } from "./files";
import { closePasswordModal } from "./password";
import { closeHelp, closeUserMenu } from "./menu";

type RefreshResult =
  | { status: "ok"; token: string }
  | { status: "expired" }
  | { status: "unavailable" };

let refreshInFlight: Promise<RefreshResult> | null = null;
const textSwapTimers = new WeakMap<
  HTMLElement,
  { swap: number; cleanup: number }
>();

function ensureRollingLabel(element: HTMLElement): HTMLSpanElement {
  const firstChild = element.firstElementChild;
  if (
    firstChild instanceof HTMLSpanElement &&
    firstChild.classList.contains("roll-text")
  ) {
    return firstChild;
  }

  const label = document.createElement("span");
  label.className = "roll-text";
  label.textContent = (element.textContent ?? "").trim();
  element.textContent = "";
  element.appendChild(label);
  return label;
}

function setRollingText(element: HTMLElement, nextText: string) {
  if (!element) return;

  const label = ensureRollingLabel(element);
  const currentText = (label.textContent ?? "").trim();
  if (currentText === nextText) return;

  if (!currentText) {
    label.textContent = nextText;
    return;
  }

  const activeTimers = textSwapTimers.get(label);
  if (activeTimers) {
    window.clearTimeout(activeTimers.swap);
    window.clearTimeout(activeTimers.cleanup);
  }

  label.classList.remove("text-roll");
  void label.offsetWidth;
  label.classList.add("text-roll");

  const swap = window.setTimeout(() => {
    label.textContent = nextText;
  }, 140);

  const cleanup = window.setTimeout(() => {
    label.classList.remove("text-roll");
    textSwapTimers.delete(label);
  }, 300);

  textSwapTimers.set(label, { swap, cleanup });
}

function getTokenFromResponse(data: any): string | null {
  return data?.token ?? data?.Token ?? null;
}

export function storeTokens(accessToken: string) {
  localStorage.setItem("jwt", accessToken);
}

function clearTokens() {
  localStorage.removeItem("jwt");
}

function applyAuthModeUi() {
  const [title, submit] = {
    login: ["Sign In", "Log In"],
    register: ["Create Account", "Create Account"],
    forgot: ["Reset Password", "Send Link"],
  }[state.authMode] as [string, string];
  const isLoginMode = state.authMode === "login";

  setRollingText(dom.modalTitle, title);
  setRollingText(dom.modalSubmit, submit);
  setRollingText(
    dom.modalModeToggle,
    isLoginMode ? "Create Account" : "Back to Sign In",
  );
  const isRegisterMode = state.authMode === "register";
  const isClosed = isRegisterMode && state.registration.closed;
  const showWhen = (element: HTMLElement, isShown: boolean) => {
    element.style.display = isShown ? "" : "none";
  };
  showWhen(dom.modalUserName, !isClosed);
  showWhen(dom.modalPassword, !isClosed && state.authMode !== "forgot");
  showWhen(dom.modalCode, isRegisterMode && !isClosed && state.registration.codeRequired);
  showWhen(dom.modalSubmit, !isClosed);
  showWhen(dom.forgotPasswordBtn, isLoginMode);
  if (isClosed) showModalNotice("New accounts are closed right now.");
}

async function loadRegistration() {
  try {
    const response = await fetch("/api/login/registration");
    if (!response.ok) return;
    const wasClosed = state.registration.closed;
    state.registration = await response.json();
    if (state.authMode !== "register") return;
    if (wasClosed) clearModalError();
    applyAuthModeUi();
  } catch (error) {
    console.error("Registration status error:", error);
  }
}

export function toggleAuthMode() {
  state.authMode = state.authMode === "login" ? "register" : "login";
  clearModalError();
  applyAuthModeUi();
  if (state.authMode === "register") void loadRegistration();
}

export function setAuthMode(mode: typeof state.authMode) {
  state.authMode = mode;
  clearModalError();
  applyAuthModeUi();
}

export async function submitAuthForm() {
  if (state.authMode === "register") {
    await register();
    return;
  }

  if (state.authMode === "forgot") {
    await requestPasswordReset();
    return;
  }

  await login();
}

async function requestPasswordReset() {
  const email = dom.modalUserName.value.trim();
  if (!email) {
    showModalError("Email is required");
    return;
  }

  dom.modalSubmit.disabled = true;
  try {
    const response = await fetch("/api/login/forgot", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ email }),
    });

    if (response.ok) {
      showModalSuccess(await getServerMessage(response));
    } else {
      showModalError(
        response.status === 429
          ? "Too many attempts. Try again in a minute."
          : (await getServerMessage(response)) || "Could not send the link",
      );
    }
  } catch {
    showModalError("Could not reach server");
  } finally {
    dom.modalSubmit.disabled = false;
  }
}

async function requestTokenRefresh(): Promise<RefreshResult> {
  try {
    const response = await fetch("/api/login/refresh", {
      method: "POST",
      credentials: "same-origin",
    });

    if (!response.ok) {
      return { status: response.status === 401 ? "expired" : "unavailable" };
    }

    const data = await response.json();
    const token = getTokenFromResponse(data);
    if (!token) {
      return { status: "expired" };
    }

    storeTokens(token);
    return { status: "ok", token };
  } catch (error) {
    console.error("Refresh token error:", error);
    return { status: "unavailable" };
  }
}

async function refreshAccessToken(): Promise<RefreshResult> {
  if (refreshInFlight) {
    return refreshInFlight;
  }

  refreshInFlight = requestTokenRefresh().finally(() => {
    refreshInFlight = null;
  });

  return refreshInFlight;
}

function withBearerHeader(init: RequestInit, token: string): RequestInit {
  const headers = new Headers(init.headers ?? {});
  headers.set("Authorization", `Bearer ${token}`);
  return { ...init, headers, credentials: "same-origin" };
}

export async function fetchWithAuth(
  input: RequestInfo | URL,
  init: RequestInit = {},
): Promise<Response> {
  const token = localStorage.getItem("jwt");
  if (!token) {
    logout();
    return new Response(null, { status: 401 });
  }

  const firstResponse = await fetch(input, withBearerHeader(init, token));
  if (firstResponse.status !== 401) {
    return firstResponse;
  }

  const refresh = await refreshAccessToken();
  if (refresh.status === "expired") {
    logout();
    return firstResponse;
  }

  if (refresh.status === "unavailable") {
    return new Response(null, { status: 503 });
  }

  return fetch(input, withBearerHeader(init, refresh.token));
}

function sendWithProgress(
  url: string,
  method: string,
  headers: Record<string, string>,
  body: XMLHttpRequestBodyInit,
  token: string,
  onProgress: (fraction: number) => void,
): Promise<Response> {
  return new Promise((resolve, reject) => {
    const request = new XMLHttpRequest();
    request.open(method, url);
    request.setRequestHeader("Authorization", `Bearer ${token}`);
    for (const [name, value] of Object.entries(headers)) {
      request.setRequestHeader(name, value);
    }
    request.upload.onprogress = (event) => {
      if (event.lengthComputable) onProgress(event.loaded / event.total);
    };
    request.onload = () => {
      const hasBody = ![204, 205, 304].includes(request.status);
      resolve(
        new Response(hasBody ? request.responseText : null, {
          status: request.status,
          headers: { "Content-Type": request.getResponseHeader("Content-Type") ?? "" },
        }),
      );
    };
    request.onerror = () => reject(new TypeError("Upload failed"));
    request.send(body);
  });
}

export async function uploadWithAuth(
  url: string,
  method: string,
  headers: Record<string, string>,
  body: XMLHttpRequestBodyInit,
  onProgress: (fraction: number) => void,
): Promise<Response> {
  const token = await getFreshToken();
  if (!token) {
    logout();
    return new Response(null, { status: 401 });
  }

  const firstResponse = await sendWithProgress(url, method, headers, body, token, onProgress);
  if (firstResponse.status !== 401) return firstResponse;

  const refresh = await refreshAccessToken();
  if (refresh.status === "expired") {
    logout();
    return firstResponse;
  }
  if (refresh.status === "unavailable") {
    return new Response(null, { status: 503 });
  }

  return sendWithProgress(url, method, headers, body, refresh.token, onProgress);
}

function expiresSoon(token: string): boolean {
  try {
    const payload = (token.split(".")[1] ?? "")
      .replace(/-/g, "+")
      .replace(/_/g, "/");
    return JSON.parse(atob(payload)).exp * 1000 < Date.now() + 30000;
  } catch {
    return true;
  }
}

export async function getFreshToken(): Promise<string> {
  const token = localStorage.getItem("jwt");
  if (!token) return "";
  if (!expiresSoon(token)) return token;

  const refresh = await refreshAccessToken();
  return refresh.status === "ok" ? refresh.token : token;
}

export function handleUnauthorizedResponse(response: Response): boolean {
  if (response.status !== 401) return false;
  logout();
  return true;
}

export function setCurrentUser(username: string) {
  const avatar = document.getElementById("userAvatar");
  const userName = document.getElementById("userName");

  if (!username) {
    dom.currentUser.style.display = "none";
    if (avatar) avatar.textContent = "";
    if (userName) userName.textContent = "";
    return;
  }

  const initial = username.charAt(0).toUpperCase();
  if (avatar) avatar.textContent = initial;
  if (userName) userName.textContent = username;
  dom.currentUser.style.display = "inline-flex";
}

export function setExplorerPath(path = "") {
  if (!dom.explorerPath) return;
  dom.explorerPath.textContent = path ? `/${path}` : "/";
}

export function resetDetailsPanels() {
  dom.historyBox.style.display = "none";
  dom.metadataBox.style.display = "none";

  setFileContentHeader();
  resetPreviewSurface();
  dom.fileContentBody.textContent = DEFAULT_PREVIEW_TEXT;
  dom.fileContentBody.style.display = "block";

  dom.fileContentTextarea.value = "";
  dom.fileContentTextarea.style.display = "none";
  dom.shareBtn.style.display = "none";

  state.currentFileIsEditable = false;
  state.currentFilePath = "";
  updateEditorActions();

  state.activeHistoryFileName = "";
  state.activeHistoryEntries = [];
  state.historyCursor = -1;
  state.isEditMode = false;
  state.previewRequest += 1;
}

export async function login() {
  const email = dom.modalUserName.value.trim();
  const password = dom.modalPassword.value.trim();

  if (!email || !password) {
    showModalError("Email and password are required");
    return;
  }

  let response;
  try {
    response = await fetch("/api/login", {
      method: "POST",
      credentials: "same-origin",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        email,
        password: password,
      }),
    });

    if (!response.ok) {
      showModalError(
        response.status === 429
          ? "Too many attempts. Try again in a minute."
          : "Wrong email or password",
      );
      return;
    }
  } catch (error) {
    console.error("Login error:", error);
    showModalError("Could not reach server");
    return;
  }

  const data = await response.json();
  const token = getTokenFromResponse(data);
  if (!token) {
    showModalError("Invalid login response");
    return;
  }

  storeTokens(token);
  localStorage.setItem("username", email);
  setCurrentUser(email);

  dom.loginModal.style.display = "none";
  clearModalError();
  await startSignalR();
  await getFiles();
}

export async function register() {
  const email = dom.modalUserName.value.trim();
  const password = dom.modalPassword.value.trim();
  const code = state.registration.codeRequired ? dom.modalCode.value.trim() : "";

  if (!email || !password) {
    showModalError("Email and password are required");
    return;
  }
  if (state.registration.codeRequired && !code) {
    showModalError("Invite code is required");
    return;
  }

  let response: Response;
  try {
    response = await fetch("/api/login/register", {
      method: "POST",
      credentials: "same-origin",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ email, password, code }),
    });
  } catch (error) {
    console.error("Register error:", error);
    showModalError("Could not reach server");
    return;
  }

  if (!response.ok) {
    const data = await response.json().catch(() => ({}));
    showModalError(
      response.status === 429
        ? "Too many attempts. Try again in a minute."
        : (data.message ?? "Could not create account"),
    );
    // The setting may have changed while the form was open.
    if (response.status === 400) void loadRegistration();
    return;
  }

  const data = await response.json();
  const token = getTokenFromResponse(data);
  if (!token) {
    showModalError("Invalid register response");
    return;
  }
  dom.modalCode.value = "";

  storeTokens(token);
  localStorage.setItem("username", email);
  setCurrentUser(email);

  dom.loginModal.style.display = "none";
  clearModalError();
  await startSignalR();
  await getFiles();
}

export async function logout() {
  const token = localStorage.getItem("jwt");
  if (token) {
    try {
      await fetch("/api/login/logout", {
        method: "POST",
        headers: {
          Authorization: `Bearer ${token}`,
        },
        credentials: "same-origin",
      });
    } catch (error) {
      console.error("Logout request failed:", error);
    }
  }

  clearErrorMessage();
  clearModalError();
  resetDetailsPanels();

  clearTokens();
  localStorage.removeItem("username");

  state.currentPath = "";
  state.currentFilePath = "";
  state.activeHistoryFileName = "";

  if (state.connection) {
    state.connection.stop().catch((error: any) => {
      console.error("SignalR disconnect error:", error);
    });
    state.connection = null;
  }

  setExplorerPath();
  dom.folderNameInput.value = "";
  dom.fileInput.value = "";
  dom.fileList.innerHTML = "";

  dom.logoutBtn.style.display = "none";
  closeUserMenu();
  closeHelp();
  if (!state.resetToken) closePasswordModal();
  setCurrentUser("");

  setAuthMode("login");
  dom.loginModal.style.display = "flex";
  dom.modalPassword.value = "";
  dom.modalUserName.focus();
}
