"use strict";

const { pageLifetime, normalizeSavedText, createCredential, send, authenticate, signIn, continueAuthorization,
    authorizationTarget, readCurrentAccount, needsRecentVerification, explainForbidden, isUtcDateTime, isCanonicalBase64Url } = window.AuthPasskeys;
const el = id => document.getElementById(id);
const registrationLink = el("registration-link");
const accountManagement = el("account-management");
const loginButton = el("login");
const logoutButton = el("logout");
const retryButton = el("retry");
const passkeysSection = el("passkeys");
const passkeyList = el("passkey-list");
const passkeyCountLabel = el("passkey-count");
const maximumPasskeys = Number(passkeysSection.dataset.maximumPasskeys);
const addPasskeyButton = el("add-passkey");
const message = el("message");
const keyDialog = el("passkey-name-dialog");
const nameInput = el("passkey-name");
const keyMessage = el("passkey-name-message");
const nameError = el("passkey-name-error");
let passkeyCount = null;
let currentAccount = null, keyEdit = null, retry = null, busy = false, ready = false;

const target = authorizationTarget();
if (registrationLink && target)
    registrationLink.href = "/auth/register?returnUrl=" + encodeURIComponent(target);

function setAccount(account) {
    currentAccount = account;
    el("person").textContent = account ? `${account.displayName} としてログインしています。` : "";
    el("session-expiry").textContent = account ? `ログイン期限: ${new Date(account.expiresAtUtc).toLocaleString()}` : "";
}

function renderAccount() {
    const signedIn = currentAccount !== null;
    const home = el("signed-in-home");
    if (home) home.hidden = !signedIn;
    loginButton.hidden = signedIn || !ready;
    logoutButton.hidden = !signedIn;
    passkeysSection.hidden = !signedIn;
    if (registrationLink) registrationLink.hidden = busy || loginButton.hidden;
    if (accountManagement) accountManagement.hidden = busy || !currentAccount?.isGlobalAdmin;
    passkeyCountLabel.hidden = passkeyCount === null;
    passkeyCountLabel.textContent = passkeyCount === null ? "" : `登録済み：${passkeyCount} / ${maximumPasskeys}`;
    el("last-passkey-reason").hidden = passkeyCount !== 1;
    addPasskeyButton.disabled = busy || !!retry || passkeyCount === null || passkeyCount >= maximumPasskeys;
}

function resetList() {
    passkeyCount = null;
    passkeyList.replaceChildren();
}

function stopList(text, read = refresh) {
    resetList();
    retry = read;
    retryButton.hidden = false;
    message.textContent = text;
    renderAccount();
}

function stopAuthentication(text, read) {
    if (keyDialog.open) keyDialog.close();
    setAccount(null);
    ready = false;
    stopList(text, read);
}

function signedOut(text) {
    if (keyDialog.open) keyDialog.close();
    setAccount(null);
    ready = true;
    resetList();
    retry = null;
    retryButton.hidden = true;
    renderAccount();
    message.textContent = text;
}

async function checkIdentity(signal, expected, read) {
    let account;
    try { account = await readCurrentAccount(signal); }
    catch (error) {
        if (signal.aborted) return false;
        if (error.status === 401)
            signedOut("ログインしてください。");
        else
            stopAuthentication("現在の認証状態を取得できません。再試行してください。", read);
        return false;
    }
    if (signal.aborted) return false;
    if (currentAccount && account.authUserId !== currentAccount.authUserId) {
        if (keyDialog.open) keyDialog.close();
        resetList();
    }
    setAccount(account);
    ready = true;
    if (expected && account.authUserId !== expected) {
        stopList("ログイン中のアカウントが変わったため、操作を中止しました。");
        return false;
    }
    renderAccount();
    return true;
}

const refreshAndContinue = signal => refresh(signal, true);
async function refresh(signal, followReturnUrl = false, notice = "") {
    if (!await checkIdentity(signal, undefined, followReturnUrl ? refreshAndContinue : undefined) || signal.aborted) return;
    if (followReturnUrl && continueAuthorization()) return;
    const home = el("signed-in-home");
    if (home?.href) {
        if (followReturnUrl && !new URLSearchParams(location.search).has("settings")) {
            location.replace(home.href);
            return;
        }
        home.hidden = false;
    }
    message.textContent = notice;
    await refreshPasskeys(signal);
}

async function run(operation) {
    const signal = pageSignal();
    if (busy || signal.aborted) return;
    setBusy(true);
    try { await operation(signal); }
    finally { if (!signal.aborted) setBusy(false); }
}
function setBusy(value) {
    busy = value;
    for (const button of document.querySelectorAll("button"))
        button.disabled = value || button.dataset.lastPasskey === "true";
    nameInput.disabled = value;
    renderAccount();
}

async function refreshPasskeys(signal, success = "") {
    if (!currentAccount) return;
    resetList();
    renderAccount();
    try {
        const response = await fetch("/auth/passkeys", { credentials: "same-origin", cache: "no-store", signal });
        if (signal.aborted) return;
        if (response.status === 401) {
            signedOut(success || "ログインしてください。");
            return;
        }
        if (response.status !== 200) throw new Error();
        const keys = await response.json();
        if (signal.aborted) return;
        if (!Number.isInteger(maximumPasskeys) || !Array.isArray(keys) || keys.length < 1 ||
            keys.length > maximumPasskeys || keys.some(key => !isCanonicalBase64Url(key?.id, 1, 1024) ||
                typeof key.name !== "string" || !/\P{White_Space}/u.test(key.name) || !isUtcDateTime(key.createdAtUtc)) ||
            new Set(keys.map(key => key.id)).size !== keys.length)
            throw new Error();

        for (const key of keys) {
            const item = document.createElement("li");
            const label = document.createElement("span");
            label.textContent = `${key.name}（登録日時: ${new Date(key.createdAtUtc).toLocaleString()}）`;
            const remove = document.createElement("button");
            remove.type = "button";
            remove.textContent = "削除して全端末からログアウト";
            remove.dataset.lastPasskey = String(keys.length === 1);
            remove.addEventListener("click", () => openKeyDialog(key, true));
            const rename = document.createElement("button");
            rename.type = "button";
            rename.textContent = "名前変更";
            rename.addEventListener("click", () => openKeyDialog(key, false));
            item.append(label, rename, remove);
            passkeyList.append(item);
        }
        passkeyCount = keys.length;
        retry = null;
        retryButton.hidden = true;
        if (success) message.textContent = success;
    } catch {
        if (signal.aborted) return;
        stopList((success ? success + "\n" : "") + "パスキー一覧を取得できません。再試行してください。");
    }
}

function applyAccountFailure(recovery, notice) {
    if (recovery.reason === "signedOut")
        signedOut(recovery.message);
    else if (recovery.reason === "differentAccount" || recovery.reason === "unavailable")
        stopAuthentication(recovery.message);
    else {
        notice.textContent = recovery.message;
        return false;
    }
    return true;
}

function setNameError(text) {
    nameError.textContent = text;
    nameError.hidden = !text;
    nameInput.ariaInvalid = text ? "true" : null;
}

function openKeyDialog(key, deleting) {
    if (busy || retry || !currentAccount || keyDialog.open || passkeyCount === null || deleting && passkeyCount === 1) return;
    keyEdit = { keyId: key.id, deleting };
    el("passkey-name-title").textContent = deleting ? "パスキーの削除" : "パスキーの名前変更";
    el("passkey-name-description").textContent = deleting ? `「${key.name}」を削除すると、すべての端末からログアウトします。`
        : "表示名だけを変更します。保存先の名前は変更しません。";
    el("passkey-name-field").hidden = deleting;
    el("passkey-name-save").textContent = deleting ? "削除" : "保存";
    nameInput.value = deleting ? "" : key.name;
    setNameError("");
    keyMessage.textContent = "";
    keyDialog.showModal();
    (deleting ? el("passkey-name-save") : nameInput).focus();
}

async function confirmIdentity(signal, accountId, notice) {
    try {
        await authenticate("/auth/reauthentication", undefined, signal);
        if (signal.aborted) return;
        if (await checkIdentity(signal, accountId) && !signal.aborted)
            notice.textContent = "本人確認が完了しました。内容を確認して操作してください。";
    } catch (error) {
        if (signal.aborted) return;
        if (error.status === 403) {
            const recovery = await explainForbidden(accountId, { signal });
            if (!signal.aborted) applyAccountFailure(recovery, notice);
        } else if (error.status === 401) signedOut("ログインが失効しました。");
        else notice.textContent = error.outcomeUnknown ? "本人確認の結果を確認できませんでした。改めて操作してください。"
            : cancellationMessage(error, "本人確認");
    }
}

function cancellationMessage(error, action) {
    return error.name === "NotAllowedError" || error.name === "AbortError"
        ? action + "を中止しました。もう一度お試しください。" : error.message;
}

const invalidNameMessage = "パスキー名は1〜100文字で入力してください。";

async function changeKey(signal, mode, name) {
    if (!currentAccount || retry || passkeyCount === null || mode === "add" && passkeyCount >= maximumPasskeys) return;
    const accountId = currentAccount.authUserId;
    const notice = mode === "add" ? message : keyMessage;
    const path = "/auth/passkeys";

    if (!await checkIdentity(signal, accountId) || signal.aborted) return;
    if (needsRecentVerification(currentAccount)) {
        await confirmIdentity(signal, accountId, notice);
        return;
    }

    let writing = false;
    try {
        if (mode === "add") {
            const options = await send(path + "/options", undefined, "POST", { successStatus: 200, signal });
            const credential = await createCredential(options, signal);
            if (!credential) throw new Error("追加を中止しました。やり直してください。");
            const body = { credential: credential.toJSON() };
            writing = true;
            await send(path + "/verify", body, "POST", { successStatus: 204, signal });
        } else {
            writing = true;
            await send(path + "/" + encodeURIComponent(keyEdit.keyId), mode === "rename" ? { name } : undefined,
                mode === "rename" ? "PATCH" : "DELETE", { successStatus: 204, signal,
                    inputField: mode === "rename" ? "name" : undefined
                });
        }
    } catch (error) {
        if (signal.aborted) return;
        if (error.status === 403) {
            const recovery = await explainForbidden(accountId, { recent: true, signal });
            if (signal.aborted) return;
            if (recovery.reason === "verification")
                await confirmIdentity(signal, accountId, notice);
            else
                applyAccountFailure(recovery, notice);
        } else if (error.status === 401) {
            signedOut("ログインが失効しました。");
        } else if (mode === "rename" && error.fieldRejected) {
            setNameError(invalidNameMessage);
        } else if ((writing && error.outcomeUnknown) || error.status === 404 || error.status === 409) {
            if (keyDialog.open) keyDialog.close();
            const unknown = writing && error.outcomeUnknown;
            const text = unknown ? "パスキーの変更結果を確認できませんでした。再試行して一覧を確認してください。"
                : error.message + " 再試行して一覧を確認してください。";
            if (unknown && mode === "delete")
                stopAuthentication(text);
            else
                stopList(text);
        } else {
            notice.textContent = cancellationMessage(error, mode === "add" ? "追加" : "操作");
        }
        return;
    }

    if (signal.aborted) return;
    if (keyDialog.open) keyDialog.close();
    if (mode === "delete")
        signedOut("パスキーを削除しました。残っているパスキーでログインしてください。");
    else
        await refreshPasskeys(signal, mode === "add" ? "パスキーを追加しました。" : "パスキー名を変更しました。");
}

loginButton.addEventListener("click", () => run(async signal => {
    if (!ready || currentAccount) return;
    message.textContent = "ログイン中…";
    let notice = "";
    try {
        await signIn(signal);
        notice = "ログインしました。";
    } catch (error) {
        if (signal.aborted) return;
        if (!error.outcomeUnknown && error.status !== 409) {
            message.textContent = cancellationMessage(error, "ログイン");
            return;
        }
    }
    if (!signal.aborted) await refresh(signal, true, notice);
}));

logoutButton.addEventListener("click", () => run(async signal => {
    if (!currentAccount || !await checkIdentity(signal, currentAccount.authUserId) || signal.aborted) return;
    const accountId = currentAccount.authUserId;
    try {
        await send("/auth/logout", undefined, "POST", { successStatus: 204, signal });
        if (!signal.aborted) signedOut("ログアウトしました。");
    } catch (error) {
        if (!signal.aborted && await checkIdentity(signal, accountId) && !signal.aborted) message.textContent = error.message;
    }
}));

retryButton.addEventListener("click", () => { if (retry) return run(retry); });
addPasskeyButton.addEventListener("click", () => run(signal => changeKey(signal, "add")));
el("passkey-name-form").addEventListener("submit", async event => {
    event.preventDefault();
    const signal = pageSignal();
    if (signal.aborted || busy || !keyEdit) return;
    if (keyEdit.deleting) return run(scope => changeKey(scope, "delete"));
    const name = normalizeSavedText(nameInput.value);
    keyMessage.textContent = "";
    if (!name || name.length > 100) {
        setNameError(invalidNameMessage);
        nameInput.focus();
        return;
    }
    setNameError("");
    await run(scope => changeKey(scope, "rename", name));
    if (!signal.aborted && keyDialog.open && !nameError.hidden) nameInput.focus();
});
nameInput.addEventListener("input", () => setNameError(""));
el("passkey-name-cancel").addEventListener("click", () => { if (!busy) keyDialog.close(); });
keyDialog.addEventListener("cancel", event => { if (busy) event.preventDefault(); });
keyDialog.addEventListener("close", () => {
    if (keyDialog.open) return;
    keyEdit = null;
    nameInput.value = "";
    setNameError("");
    keyMessage.textContent = "";
});
const pageSignal = pageLifetime(() => {
    stopAuthentication("現在の認証状態を確認しています。");
    retryButton.hidden = true;
    keyEdit = null;
    nameInput.value = "";
    setNameError("");
    keyMessage.textContent = "";
    el("passkey-name-description").textContent = "";
    setBusy(true);
}, () => {
    busy = false;
    return run(refreshAndContinue);
});
run(refreshAndContinue);
