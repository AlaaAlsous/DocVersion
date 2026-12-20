import { dom, state } from "./state";
import {
  fetchWithAuth,
  handleUnauthorizedResponse,
  logout,
  storeTokens,
} from "./auth";
import { showModalSuccess, showSuccessMessage } from "./messages";
import { getServerMessage } from "./utils";

function showPasswordError(message: string) {
  dom.passwordError.textContent = message;
  dom.passwordError.classList.toggle("hidden", !message);
}

export function openPasswordModal() {
  const isReset = !!state.resetToken;
  dom.passwordForm.reset();
  showPasswordError("");
  dom.passwordTitle.textContent = isReset
    ? "Choose New Password"
    : "Change Password";
  dom.currentPassword.style.display = isReset ? "none" : "";
  dom.passwordModal.style.display = "flex";
  (isReset ? dom.newPassword : dom.currentPassword).focus();
}

export function openPasswordResetLink() {
  const prefix = "#reset=";
  if (!location.hash.startsWith(prefix)) return;

  state.resetToken = location.hash.slice(prefix.length);
  history.replaceState(null, "", location.pathname);
  openPasswordModal();
}

export function closePasswordModal() {
  state.resetToken = "";
  dom.passwordForm.reset();
  dom.passwordModal.style.display = "none";
}

export async function changePassword() {
  const currentPassword = dom.currentPassword.value.trim();
  const newPassword = dom.newPassword.value.trim();

  if ((!currentPassword && !state.resetToken) || !newPassword) {
    showPasswordError("Fill in all fields");
    return;
  }

  if (newPassword !== dom.repeatPassword.value.trim()) {
    showPasswordError("The new passwords do not match");
    return;
  }

  dom.passwordSubmit.disabled = true;
  try {
    const response = state.resetToken
      ? await fetch("/api/login/reset", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ token: state.resetToken, newPassword }),
        })
      : await fetchWithAuth("/api/login/password", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ currentPassword, newPassword }),
        });
    if (handleUnauthorizedResponse(response)) return;

    if (!response.ok) {
      showPasswordError(
        response.status === 429
          ? "Too many attempts. Try again in a minute."
          : (await getServerMessage(response)) || "Could not change password",
      );
      return;
    }

    if (state.resetToken) {
      closePasswordModal();
      await logout();
      showModalSuccess("Password changed. Log in with your new password");
      return;
    }

    storeTokens((await response.json()).token);
    closePasswordModal();
    showSuccessMessage("Password changed. Other devices must log in again");
  } catch {
    showPasswordError("Could not reach server");
  } finally {
    dom.passwordSubmit.disabled = false;
  }
}
