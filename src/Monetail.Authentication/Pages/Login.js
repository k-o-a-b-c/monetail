"use strict";

const { normalizeSavedText, decode, encode, send, authenticate, continueAuthorization, authorizationTarget, readCurrentAccount, explainForbidden } = window.AuthPasskeys;
const registrationLink = document.getElementById("registration-link");
if (registrationLink && authorizationTarget())
    registrationLink.href = "/auth/register?returnUrl=" + encodeURIComponent(authorizationTarget());

const loginButton = document.getElementById("login");
const reauthenticationButton = document.getElementById("reauthenticate");
const logoutButton = document.getElementById("logout");
const passkeysSection = document.getElementById("passkeys");
const passkeyList = document.getElementById("passkey-list");
const addPasskeyButton = document.getElementById("add-passkey");
const person = document.getElementById("person");
const message = document.getElementById("message");
const nameDialog = document.getElementById("passkey-name-dialog");
const nameInput = document.getElementById("passkey-name");
const nameMessage = document.getElementById("passkey-name-message");
const nameVerify = document.getElementById("passkey-name-verify");
let currentAccount = null, nameEdit = null, operationBusy = false;

// WebAuthnのJSON表現を、ブラウザーに渡すバイト列へ変換する。
// 認証済みアカウントの表示名と固定期限を表示し、セッション識別子をJavaScriptで保持しない。
async function refresh() {
    try { currentAccount = await readCurrentAccount(); }
    catch (error) {
        if (error.status !== 401) throw error;
        currentAccount = null;
    }
    const loggedIn = currentAccount !== null;
    loginButton.hidden = loggedIn;
    reauthenticationButton.hidden = !loggedIn;
    logoutButton.hidden = !loggedIn;
    passkeysSection.hidden = !loggedIn;
    passkeyList.replaceChildren();
    person.textContent = "";
    document.getElementById("account-management").hidden = true;
    if (loggedIn) {
        const current = currentAccount;
        document.getElementById("account-management").hidden = !current.isGlobalAdmin;
        person.textContent = `${current.displayName} としてログインしています。`;
        message.textContent = `ログイン期限: ${new Date(current.expiresAtUtc).toLocaleString()}\n本人確認日時: ${new Date(current.verifiedAtUtc).toLocaleString()}`;
        try { await refreshPasskeys(); }
        catch (error) {
            if (error.status !== 403) throw error;
            await showForbidden(current.authUserId, message);
        }
    }
}

async function showForbidden(accountId, notice, recent = false) {
    const recovery = await explainForbidden(accountId, { recent });
    if (recovery.reason === "differentAccount" || recovery.reason === "signedOut") {
        currentAccount = null;
        passkeyList.replaceChildren();
        passkeysSection.hidden = true;
        person.textContent = "";
        document.getElementById("account-management").hidden = true;
        loginButton.hidden = false;
        reauthenticationButton.hidden = true;
        logoutButton.hidden = true;
    }
    if (recovery.reason === "differentAccount") {
        if (nameDialog.open) nameDialog.close();
        notice = message;
    }
    notice.textContent = recovery.message;
    return recovery.reason === "verification";
}

// ログインと本人再確認の共通操作として、端末の署名応答を対応する受付へ送る。
// ログインまたは本人再確認の間は、重複操作を止めて終了後に現在の状態を表示する。
async function verifyIdentity(reauthentication) {
    const accountId = currentAccount?.authUserId;
    setBusy(true);
    message.textContent = "端末でパスキーを選んで本人確認を行ってください。";
    try {
        if (reauthentication) {
            await authenticate("/auth/reauthentication");
        } else {
            let timeZone = null;
            try { timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone; } catch { /* サーバーの地域へ補完する。 */ }
            await authenticate("/auth/login", { timeZone });
        }
        await refresh();
        if (!reauthentication) continueAuthorization();
    } catch (error) {
        if (reauthentication && error.status === 403) {
            await showForbidden(accountId, message);
            return;
        }
        await refresh().catch(() => {});
        message.textContent = error.name === "NotAllowedError" || error.name === "AbortError"
            ? "本人確認が中止されたか、時間切れになりました。やり直してください。" : error.message;
    } finally { setBusy(false); }
}

loginButton.addEventListener("click", () => verifyIdentity(false));
reauthenticationButton.addEventListener("click", () => verifyIdentity(true));

// 現在のブラウザーのセッションだけを失効させ、ログイン前の表示に戻す。
logoutButton.addEventListener("click", async () => {
    setBusy(true);
    try {
        await send("/auth/logout");
        await refresh();
        message.textContent = "ログアウトしました。";
    } catch (error) {
        await refresh().catch(() => {});
        message.textContent = error.message;
    }
    finally { setBusy(false); }
});

// 認証や鍵の変更中は、同じ画面の操作が重ならないようにする。
function setBusy(busy) {
    operationBusy = busy;
    for (const button of document.querySelectorAll("button"))
        button.disabled = busy || button.dataset.lastPasskey === "true";
}

// 本人の鍵の表示名と登録日時を表示し、最後の鍵の削除操作を無効にする。
async function refreshPasskeys() {
    const response = await fetch("/auth/passkeys", { credentials: "same-origin", cache: "no-store" });
    if (!response.ok) {
        const error = new Error("パスキー一覧を取得できません。時間をおいてやり直してください。");
        error.status = response.status;
        throw error;
    }
    const keys = await response.json();
    for (const key of keys) {
        const item = document.createElement("li");
        const label = document.createElement("span");
        label.textContent = `${key.name}（登録日時: ${new Date(key.createdAtUtc).toLocaleString()}）`;
        const button = document.createElement("button");
        button.type = "button";
        button.textContent = "削除して全端末からログアウト";
        button.dataset.lastPasskey = String(keys.length <= 1);
        button.disabled = keys.length <= 1 || addPasskeyButton.disabled;
        button.addEventListener("click", () => removePasskey(key.id));
        const rename = document.createElement("button");
        rename.type = "button";
        rename.textContent = "名前変更";
        rename.disabled = addPasskeyButton.disabled;
        rename.addEventListener("click", () => {
            nameEdit = { keyId: key.id, accountId: currentAccount.authUserId };
            nameVerify.hidden = true;
            nameInput.value = key.name;
            nameMessage.textContent = "";
            nameDialog.showModal();
            nameInput.focus();
        });
        item.append(label, rename, button);
        passkeyList.append(item);
    }
}

// ログイン中のアカウントへパスキーを追加し、登録検証後の一覧を取り直す。
addPasskeyButton.addEventListener("click", async () => {
    const accountId = currentAccount.authUserId;
    setBusy(true);
    message.textContent = "端末で新しいパスキーを作成してください。";
    try {
        const options = await send("/auth/passkeys/options");
        options.challenge = decode(options.challenge);
        options.user.id = decode(options.user.id);
        for (const credential of options.excludeCredentials || []) credential.id = decode(credential.id);
        const credential = await navigator.credentials.create({ publicKey: options });
        if (!credential) throw new Error("追加を中止しました。やり直してください。");
        const response = credential.response;
        await send("/auth/passkeys/verify", { credential: {
            id: credential.id, rawId: encode(credential.rawId), type: credential.type,
            response: { clientDataJSON: encode(response.clientDataJSON), attestationObject: encode(response.attestationObject),
                transports: response.getTransports ? response.getTransports() : [] },
            clientExtensionResults: credential.getClientExtensionResults()
        } });
        await refresh();
        message.textContent += "\nパスキーを追加しました。";
    } catch (error) {
        if (error.status === 403) await showForbidden(accountId, message, true);
        else {
            await refresh().catch(() => {});
            message.textContent = error.name === "NotAllowedError" || error.name === "AbortError"
                ? "追加が中止されたか、時間切れになりました。やり直してください。" : error.message;
        }
    } finally { setBusy(false); }
});

// 本人が選んだ鍵の削除を確認し、成功後は全セッション失効を画面に反映する。
async function removePasskey(id) {
    if (!window.confirm("このパスキーを削除し、すべての端末からログアウトします。よろしいですか？")) return;
    const accountId = currentAccount.authUserId;
    setBusy(true);
    try {
        await send(`/auth/passkeys/${encodeURIComponent(id)}`, undefined, "DELETE");
        await refresh();
        message.textContent = "パスキーを削除しました。残っているパスキーでログインしてください。";
    } catch (error) {
        if (error.status === 403) await showForbidden(accountId, message, true);
        else {
            await refresh().catch(() => {});
            message.textContent = error.message;
        }
    } finally { setBusy(false); }
}

refresh().catch(error => { message.textContent = error.message; });


// 名前はMonetail内の表示用。保存先の認証器や資格情報そのものは変更しない。
document.getElementById("passkey-name-form").addEventListener("submit", async event => {
    event.preventDefault();
    if (operationBusy || !nameEdit) return;
    const name = normalizeSavedText(nameInput.value);
    if (!name || name.length > 100) {
        nameMessage.textContent = "パスキー名は1〜100文字で入力してください。";
        nameInput.focus();
        return;
    }
    setBusy(true);
    try {
        nameVerify.hidden = true;
        if (!await ensureRenameAccount()) return;
        await send(`/auth/passkeys/${encodeURIComponent(nameEdit.keyId)}`, { name }, "PATCH");
        nameDialog.close();
        await refresh();
        message.textContent += "\nパスキー名を変更しました。";
    } catch (error) {
        if (error.status === 403) nameVerify.hidden = !await showForbidden(nameEdit.accountId, nameMessage, true);
        else (nameDialog.open ? nameMessage : message).textContent = error.status === 401
            ? "ログインが失効しました。別タブで同じアカウントにログインし直してから再試行してください。入力は保持しています。"
            : error.message;
    }
    finally { setBusy(false); }
});
async function ensureRenameAccount() {
    const account = await readCurrentAccount();
    if (account.authUserId === nameEdit.accountId) return true;
    nameDialog.close();
    await refresh();
    message.textContent = "ログイン中のアカウントが変わったため、操作を中止しました。";
    return false;
}
nameVerify.addEventListener("click", async () => {
    if (operationBusy || !nameEdit) return;
    setBusy(true);
    nameMessage.textContent = "端末でパスキーを選んで本人確認を行ってください。";
    try {
        if (!await ensureRenameAccount()) return;
        await authenticate("/auth/reauthentication");
        if (!await ensureRenameAccount()) return;
        await refresh();
        nameVerify.hidden = true;
        nameMessage.textContent = "本人確認が完了しました。名前を確認して保存してください。";
    } catch (error) {
        if (error.status === 403) await showForbidden(nameEdit.accountId, nameMessage);
        else nameMessage.textContent = error.name === "NotAllowedError" || error.name === "AbortError"
            ? "本人確認を中止しました。入力は保持しています。" : error.message;
    } finally { setBusy(false); }
});
document.getElementById("passkey-name-cancel").addEventListener("click", () => { if (!operationBusy) nameDialog.close(); });
nameDialog.addEventListener("cancel", event => { if (operationBusy) event.preventDefault(); });
nameDialog.addEventListener("close", () => { nameEdit = null; nameInput.value = ""; nameMessage.textContent = ""; });
