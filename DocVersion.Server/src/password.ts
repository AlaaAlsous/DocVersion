import { dom } from "./state";
import { fetchWithAuth, handleUnauthorizedResponse, storeTokens } from "./auth";
import { showSuccessMessage } from "./messages";
import { getServerMessage } from "./utils";

function showPasswordError(message: string) {
  dom.passwordError.textContent = message;
  dom.passwordError.classList.toggle("hidden", !message);
}

export function openPasswordModal() {
  dom.passwordForm.reset();
  showPasswordError("");
  dom.passwordModal.style.display = "flex";
  dom.currentPassword.focus();
}

export function closePasswordModal() {
  dom.passwordForm.reset();
  dom.passwordModal.style.display = "none";
}

export async function changePassword() {
  const currentPassword = dom.currentPassword.value.trim();
  const newPassword = dom.newPassword.value.trim();

  if (!currentPassword || !newPassword) {
    showPasswordError("Fill in all fields");
    return;
  }

  if (newPassword !== dom.repeatPassword.value.trim()) {
    showPasswordError("The new passwords do not match");
    return;
  }

  dom.passwordSubmit.disabled = true;
  try {
    const response = await fetchWithAuth("/api/login/password", {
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

    storeTokens((await response.json()).token);
    closePasswordModal();
    showSuccessMessage("Password changed. Other devices must log in again");
  } catch {
    showPasswordError("Could not reach server");
  } finally {
    dom.passwordSubmit.disabled = false;
  }
}
