"use strict";
(() => {
const { pageLifetime, normalizeSavedText, send, authenticate, signIn, readCurrentAccount,
    needsRecentVerification, explainForbidden, isAuthUserId, isUtcDateTime, isCanonicalBase64Url } = window.AuthPasskeys;
const el = id => document.getElementById(id);
const labels = { invited: "招待中", unregistered: "未登録・招待なし", active: "利用中", suspended: "停止中" };
const states = Object.keys(labels);
const collator = new Intl.Collator("ja");
const operationDialog = el("operation");
const discardDialog = el("discard-creation");
const noteInput = el("note");
const noteError = el("note-error");
const invalidNoteMessage = "招待先メモは100文字以内で入力してください。";
const listUnavailableMessage = "一覧を取得できませんでした。再試行してください。";
let current, lastAccountId, draft, busy = false, recoveryStep = null;
let creationOutcomeUnknown = false, listAvailable = false, retryListOnly = false;

// 状態はAPIの判定を使い、メモ優先の五十音順とIDで表示順を安定させる。
function compare(a, b) {
    const state = states.indexOf(a.registrationStatus) - states.indexOf(b.registrationStatus);
    if (state) return state;
    const left = a.adminNote || a.displayName, right = b.adminNote || b.displayName;
    if (!left && right) return 1;
    if (left && !right) return -1;
    return (left && right ? collator.compare(left, right) : 0) || (a.authUserId < b.authUserId ? -1 : a.authUserId > b.authUserId ? 1 : 0);
}
async function read(path, signal) {
    signal.throwIfAborted();
    const response = await fetch(path, { credentials: "same-origin", cache: "no-store", signal });
    if (response.status !== 200) throw Object.assign(new Error(), { status: response.status });
    return response.json();
}
async function identity(notice, signal) {
    let account;
    try { account = await readCurrentAccount(signal); }
    catch (error) {
        if (signal.aborted) return false;
        if (error.status === 401) requireLogin(notice);
        else if (recoveryStep) throw error;
        else stopOperation("現在の認証状態を取得できません。再試行してください。");
        return false;
    }
    if (signal.aborted) return false;
    const expected = draft?.accountId ?? lastAccountId;
    if (expected && account.authUserId !== expected) {
        returnToAccountSettings("ログイン中のアカウントが変わったため、操作を中止しました。");
        return false;
    }
    if (!account.isGlobalAdmin) {
        returnToAccountSettings("全体管理者の権限がありません。");
        return false;
    }
    current = account;
    lastAccountId = account.authUserId;
    return true;
}
function availableModes(account) {
    return account.registrationStatus === "invited" ? ["reissue", "cancel", "note"]
        : account.registrationStatus === "unregistered" ? ["reissue", "note"] : ["note"];
}
function accountSummary(account) {
    return `本人表示名：${account.displayName ?? "—"}\n招待先メモ：${account.adminNote ?? "—"}\nアカウントID：${account.authUserId}`;
}

function validAccountRow(row) {
    if (!isAuthUserId(row?.authUserId) || typeof row.isGlobalAdmin !== "boolean" ||
        (row.adminNote !== null && typeof row.adminNote !== "string") ||
        typeof row.registrationStatus !== "string" || !Object.hasOwn(labels, row.registrationStatus))
        return false;

    const state = row.registrationStatus;
    const registered = state === "active" || state === "suspended";
    return row.isEnabled === (state === "active") &&
        (registered ? typeof row.displayName === "string" && (state !== "active" || /\P{White_Space}/u.test(row.displayName))
            : row.displayName === null) &&
        (state === "invited" ? isUtcDateTime(row.invitationExpiresAtUtc) : row.invitationExpiresAtUtc === null);
}

function localDateTime(value) {
    return new Date(value).toLocaleString();
}

async function load(signal, { createdId, operation } = {}) {
    let rows;
    try {
        rows = await read("/admin/accounts", signal);
        if (signal.aborted) return {};
        if (!Array.isArray(rows) || rows.some(row => !validAccountRow(row)) ||
            new Set(rows.map(row => row.authUserId)).size !== rows.length)
            throw new Error();
    }
    catch (error) {
        if (signal.aborted) return {};
        if (error.status === 401) {
            requireLogin(el("message"));
            return { status: 401 };
        }
        if (error.status === 403) {
            current = null;
            if (!el("issued").hidden) {
                clearIssuedInvitation();
                el("dialog-message").textContent = "招待は発行済みです。管理権限を確認できないためURLを非表示にしました。";
            }
        }
        // 通常の一覧取得だけの失敗では、確認済みの本人を読み直さない。
        stopList(listUnavailableMessage, !!current && !recoveryStep);
        return { status: error.status };
    }
    let focusButton;
    el("accounts").replaceChildren();
    for (const account of rows.sort(compare)) {
        const row = document.createElement("tr");
        const status = labels[account.registrationStatus] + (account.authUserId === createdId ? "（作成済み）" : "");
        for (const value of [account.displayName ?? "—", account.adminNote ?? "—",
            account.isGlobalAdmin ? "全体管理者" : "一般ユーザー", status,
            account.invitationExpiresAtUtc === null ? "—" : localDateTime(account.invitationExpiresAtUtc)]) {
            const cell = document.createElement("td");
            cell.textContent = value;
            row.append(cell);
        }
        const actions = document.createElement("td");
        for (const mode of availableModes(account)) {
            const button = document.createElement("button");
            button.type = "button";
            button.textContent = { reissue: "再発行", cancel: "取消", note: "メモ編集" }[mode];
            button.disabled = busy;
            button.addEventListener("click", () => open(mode, account));
            if (account.authUserId === operation?.id && (!focusButton || mode === operation.mode)) focusButton = button;
            actions.append(button);
        }
        row.append(actions);
        el("accounts").append(row);
    }
    listAvailable = true;
    retryListOnly = false;
    el("reload").textContent = "再読み込み";
    el("message").textContent = `${rows.length}件のアカウント`;
    return { rows, focusButton };
}
function setBusy(value) {
    busy = value;
    const recovering = recoveryStep !== null;
    for (const button of document.querySelectorAll("button")) button.disabled = value;
    noteInput.disabled = value || recovering;
    noteInput.readOnly = creationOutcomeUnknown || draft?.submission !== undefined;
    el("invite").disabled = value || recovering || !current?.isGlobalAdmin || !listAvailable;
    el("reload").disabled = value || recovering;
    if (!value && recovering) el("login-again").focus();
}

function setNoteError(text) {
    noteError.textContent = text;
    noteError.hidden = !text;
    noteInput.ariaInvalid = text ? "true" : null;
}

function open(mode, account) {
    if (busy || recoveryStep || operationDialog.open || !current?.isGlobalAdmin || !listAvailable) return;
    el("operation-details").hidden = false;
    draft = { mode, id: account?.authUserId, accountId: current.authUserId, requestId: mode === "create" ? crypto.randomUUID() : null };
    el("dialog-title").textContent = { create: "新規招待", reissue: "招待を再発行", cancel: "招待を取り消す", note: "招待先メモを編集" }[mode];
    el("target").textContent = account ? accountSummary(account) : "一般ユーザーを招待します。招待の有効期間は7日間です。";
    el("note-field").hidden = mode !== "create" && mode !== "note";
    noteInput.readOnly = false;
    noteInput.value = account?.adminNote ?? "";
    setNoteError("");
    el("dialog-message").textContent = mode === "reissue" ? "以前の招待リンクは使えなくなります。再発行しますか？"
        : mode === "cancel" ? "招待リンクを取り消しますか？ アカウントは削除されません。" : "";
    el("confirm").textContent = { create: "招待を発行", reissue: "再発行", cancel: "取り消す", note: "保存" }[mode];
    el("confirm").hidden = false;
    clearIssuedInvitation();
    el("close").textContent = "キャンセル";
    operationDialog.showModal();
    (el("note-field").hidden ? el("confirm") : el("note")).focus();
}
function errorMessage(error) {
    if (error.status === 429)
        return error.retryAfterSeconds === undefined ? "操作が続いています。時間をおいてやり直してください。"
            : `操作が続いています。${error.retryAfterSeconds}秒以上おいてやり直してください。`;
    if (error.status === 400) return "入力内容や操作の状態を確認し、もう一度お試しください。";
    if (error.name === "NotAllowedError" || error.name === "AbortError") return "本人確認を中止しました。入力は保持しています。もう一度お試しください。";
    return "操作を完了できませんでした。入力は保持しています。もう一度お試しください。";
}
function stopList(text, listOnly = false) {
    retryListOnly = listOnly;
    listAvailable = false;
    el("accounts").replaceChildren();
    el("reload").textContent = "再試行";
    el("message").textContent = text;
}
function clearAccountList() {
    // 確認済み状態は破棄し、最後の本人IDは次回の照合だけに使う。
    current = null;
    stopList("");
}

function stopOperation(text) {
    clearOperation();
    if (operationDialog.open) operationDialog.close();
    clearAccountList();
    el("message").textContent = text;
}
function clearIssuedInvitation() {
    el("invitation-url").value = "";
    el("invitation-expiration").textContent = "";
    el("issued").hidden = true;
}
function returnToAccountSettings(text) {
    stopOperation(text);
    location.assign("/auth/login");
}
function setRecoveryStep(step) {
    recoveryStep = step;
    const button = el("login-again");
    button.hidden = step === null;
    if (step) button.textContent = step === "login" ? "パスキーでログインし直す" : "再試行";
}
function requireLogin(notice) {
    clearAccountList();
    if (!el("issued").hidden) {
        el("dialog-message").textContent = "招待は発行済みです。ログインの失効によりURLを非表示にしました。";
    }
    clearIssuedInvitation();
    el("operation-details").hidden = true;
    const message = "ログインが失効しました。";
    if (!draft) {
        notice.textContent = message + "ログインし直してください。";
        return;
    }
    setRecoveryStep("login");
    el("confirm").hidden = true;
    el("dialog-message").textContent = message + "同じアカウントでログインし直すと、入力を確認して続けられます。";
}
function showForbidden(recovery, notice) {
    if (recovery.reason === "unavailable" && recoveryStep) {
        clearAccountList();
        notice.textContent = recovery.message;
    } else if (recovery.reason === "differentAccount" || recovery.reason === "permission")
        returnToAccountSettings(recovery.message);
    else if (recovery.reason === "unavailable")
        stopOperation(recovery.message);
    else if (recovery.reason === "signedOut")
        requireLogin(notice);
    else
        notice.textContent = recovery.message;
}

async function recoverOperation() {
    const signal = pageSignal();
    if (signal.aborted || busy || !recoveryStep || !draft) return;
    setBusy(true);
    const notice = el("dialog-message");
    try {
        if (recoveryStep === "login") {
            notice.textContent = "端末でパスキーを選んでログインしてください。";
            try {
                await signIn(signal);
            } catch (error) {
                // 完了応答を失った場合や他のタブでログイン済みの場合も、本人を確認する。
                if (!error.outcomeUnknown && error.status !== 409) throw error;
            }
            if (signal.aborted) return;
            setRecoveryStep("read");
        }
        notice.textContent = "現在の認証状態と一覧を確認しています。";
        if (!await identity(notice, signal) || signal.aborted) return;
        const { rows, status } = await load(signal);
        if (signal.aborted) return;
        if (!rows) {
            if (status !== 401) notice.textContent = listUnavailableMessage;
            return;
        }
        if (draft.id) {
            const target = rows.find(account => account.authUserId === draft.id);
            if (!target || !availableModes(target).includes(draft.mode)) {
                operationDialog.close();
                el("message").textContent = "対象の状態が変わったため操作を中止しました。一覧を確認してください。";
                return;
            }
            el("target").textContent = accountSummary(target);
        }
        setRecoveryStep(null);
        el("operation-details").hidden = false;
        el("confirm").hidden = false;
        notice.textContent = "ログインし直しました。内容を確認して操作してください。";
    } catch (error) {
        if (signal.aborted) return;
        clearAccountList();
        notice.textContent = recoveryStep === "read" ? "現在の認証状態を取得できません。再試行してください。"
            : error.status === 429 ? errorMessage(error)
                : error.name === "NotAllowedError" || error.name === "AbortError"
                    ? "ログインを中止しました。もう一度お試しください。"
                    : "ログインできませんでした。もう一度お試しください。";
    } finally { if (!signal.aborted) setBusy(false); }
    if (!recoveryStep) el("confirm").focus();
}

async function readCreationResult(response) {
    const result = await response.json();
    if (!isAuthUserId(result?.authUserId)) throw new Error();
    if (response.status === 200 && result.enrollmentUrl === null && result.expiresAtUtc === null) return result;
    if (response.status !== 201) throw new Error();
    return validateInvitation(result);
}

function validateInvitation(result) {
    const link = result?.enrollmentUrl;
    if (typeof link !== "string" || !isUtcDateTime(result.expiresAtUtc)) throw new Error();
    // URLの正規化で補われる入力ではなく、発行契約どおりの文字列を受け付ける。
    const match = /^https:\/\/[^/\\?#@\s]+\/auth\/enroll#token=(.{43})$/.exec(link);
    if (match?.[0] !== link || !isCanonicalBase64Url(match[1], 32)) throw new Error();
    const url = new URL(link);
    if (url.origin !== location.origin || url.username || url.password) throw new Error();
    return result;
}

async function confirmIdentity(notice, signal) {
    notice.textContent = "端末でパスキーを選んで本人確認してください。";
    try {
        await authenticate("/auth/reauthentication", undefined, signal);
        if (!signal.aborted && await identity(notice, signal) && !signal.aborted)
            notice.textContent = "本人確認が完了しました。入力内容を確認して操作してください。";
    } catch (error) {
        if (signal.aborted) return;
        if (error.status === 403) {
            const recovery = await explainForbidden(draft.accountId, { admin: true, signal });
            if (!signal.aborted) showForbidden(recovery, notice);
        } else if (error.status === 401)
            requireLogin(notice);
        else
            notice.textContent = error.outcomeUnknown
                ? "本人確認の結果を確認できませんでした。入力を確認して操作してください。" : errorMessage(error);
    }
}

function sendOperation(operation, note, signal) {
    const base = "/admin/accounts";
    if (operation.mode === "create") {
        operation.submission ??= { adminNote: note };
        return send(base, operation.submission, "POST", {
            idempotencyKey: operation.requestId, readSuccess: readCreationResult, signal, inputField: "adminNote"
        });
    }

    const target = base + "/" + encodeURIComponent(operation.id);
    if (operation.mode === "note")
        return send(target + "/admin-note", { adminNote: note }, "PATCH", { successStatus: 204, signal, inputField: "adminNote" });
    if (operation.mode === "cancel")
        return send(target + "/enrollment-invitation", undefined, "DELETE", { successStatus: 204, signal });

    return send(target + "/enrollment-invitation", undefined, "POST", {
        successStatus: 200, signal, readSuccess: async response => {
            const invitation = await response.json();
            if (invitation?.authUserId !== operation.id) throw new Error();
            return validateInvitation(invitation);
        }
    });
}

async function completeOperation(operation, result, notice, signal) {
    const { mode } = operation;
    draft = null;
    setCreationOutcomeUnknown(false);
    const replay = mode === "create" && result.enrollmentUrl === null;
    const returnedId = replay ? result.authUserId : undefined;
    const success = mode === "cancel" ? "招待を取り消しました。" : mode === "note" ? "メモを保存しました。" : "";

    if (success) {
        operationDialog.close();
    } else {
        el("confirm").hidden = true;
        el("note-field").hidden = true;
        el("close").textContent = "閉じる";
        if (replay) {
            notice.textContent = "作成済みのアカウントです。URLは復元できません。";
        } else {
            el("invitation-url").value = result.enrollmentUrl;
            el("invitation-expiration").textContent = `有効期限：${localDateTime(result.expiresAtUtc)}`;
            el("issued").hidden = false;
            notice.textContent = "発行しました。招待URLはこの場でのみ表示できます。送付先を限定してください。";
        }
    }

    const { rows, focusButton, status } = await load(signal, { createdId: returnedId, operation: success ? operation : undefined });
    if (signal.aborted) return;
    if (success || !rows) el("message").textContent = (success || "操作は成功しました。") + " " + el("message").textContent;
    if (success) return status === 401 || status === 403 ? el("account-settings") : focusButton ?? el("reload");
    const account = replay && rows?.find(row => row.authUserId === returnedId);
    if (account && availableModes(account).includes("reissue"))
        notice.textContent += " 一覧でこのアカウントの［再発行］を選べます。";
}

async function perform() {
    const signal = pageSignal();
    if (signal.aborted || busy || discardDialog.open || recoveryStep || !draft || el("confirm").hidden) return;
    const note = noteInput.value;
    const notice = el("dialog-message");
    setNoteError("");
    if (!draft.submission && normalizeSavedText(note).length > 100) {
        notice.textContent = "";
        setNoteError(invalidNoteMessage);
        noteInput.focus();
        return;
    }
    setBusy(true);
    let focusAfter;
    try {
        if (!await identity(notice, signal) || signal.aborted) return;
        if (needsRecentVerification(current)) {
            await confirmIdentity(notice, signal);
            return;
        }

        const operation = draft;
        let result;
        try {
            result = await sendOperation(operation, note, signal);
        } catch (error) {
            if (!signal.aborted) await handleWriteFailure(error, notice, signal);
            return;
        }

        if (!signal.aborted) focusAfter = await completeOperation(operation, result, notice, signal);
    } finally {
        if (!signal.aborted) {
            setBusy(false);
            // 一覧の置換でフォーカス先が消えたときだけ、次に操作できる場所へ移す。
            if (focusAfter && !operationDialog.open && !discardDialog.open && document.hasFocus() && document.activeElement === document.body)
                focusAfter.focus();
            if (operationDialog.open && !noteError.hidden && !recoveryStep) noteInput.focus();
        }
    }
}

async function handleWriteFailure(error, notice, signal) {
    const creation = draft.mode === "create";
    if (creation && !creationOutcomeUnknown && !error.outcomeUnknown)
        delete draft.submission;
    if (error.status === 403) {
        const recovery = await explainForbidden(draft.accountId, { admin: true, recent: true, signal });
        if (signal.aborted) return;
        if (recovery.reason === "verification")
            await confirmIdentity(notice, signal);
        else
            showForbidden(recovery, notice);
    } else if (error.status === 401) {
        requireLogin(notice);
    } else if (creation && error.outcomeUnknown) {
        setCreationOutcomeUnknown(true);
        el("confirm").textContent = "同じ内容で再試行";
        notice.textContent = "処理済みの可能性があります。同じ内容で再試行してください。";
    } else if (creation && error.status === 422 || !creation && (error.outcomeUnknown || [404, 409].includes(error.status))) {
        const unresolved = creationOutcomeUnknown || error.outcomeUnknown;
        draft = null;
        setCreationOutcomeUnknown(false);
        operationDialog.close();
        stopList(unresolved ? "書込結果を確認できませんでした。一覧を再試行してください。"
            : "この操作は続行できません。一覧を再試行してください。");
    } else if (!creationOutcomeUnknown && error.fieldRejected) {
        notice.textContent = "";
        setNoteError(invalidNoteMessage);
    } else {
        notice.textContent = creationOutcomeUnknown ? "先の作成要求の結果は未確定です。 " + errorMessage(error) : errorMessage(error);
    }
}
el("invite").addEventListener("click", () => open("create"));
el("operation-form").addEventListener("submit", event => {
    event.preventDefault();
    return perform();
});
el("login-again").addEventListener("click", recoverOperation);
noteInput.addEventListener("input", () => setNoteError(""));
function requestOperationClose() {
    if (busy || discardDialog.open) return;
    if (!creationOutcomeUnknown) {
        operationDialog.close();
        return;
    }
    discardDialog.returnValue = "";
    discardDialog.showModal();
}
el("close").addEventListener("click", requestOperationClose);
operationDialog.addEventListener("cancel", event => {
    if (!busy && !creationOutcomeUnknown) return;
    event.preventDefault();
    requestOperationClose();
});
discardDialog.addEventListener("close", () => {
    if (discardDialog.open || discardDialog.returnValue !== "discard" || !creationOutcomeUnknown) return;
    clearOperation();
    stopList("作成結果は未確認です。一覧を再試行してください。");
    operationDialog.close();
});
function confirmPageDeparture(event) {
    event.preventDefault();
}
function setCreationOutcomeUnknown(value) {
    if (value === creationOutcomeUnknown) return;
    creationOutcomeUnknown = value;
    if (value) window.addEventListener("beforeunload", confirmPageDeparture);
    else window.removeEventListener("beforeunload", confirmPageDeparture);
}
function clearOperation() {
    draft = null;
    setCreationOutcomeUnknown(false);
    setRecoveryStep(null);
    if (discardDialog.open) discardDialog.close();
    clearIssuedInvitation();
    el("target").textContent = "";
    noteInput.value = "";
    setNoteError("");
    el("dialog-message").textContent = "";
}
operationDialog.addEventListener("close", () => {
    if (operationDialog.open) return;
    clearOperation();
    setBusy(busy);
});
el("copy").addEventListener("click", async () => {
    const signal = pageSignal();
    if (signal.aborted || el("issued").hidden) return;
    const url = el("invitation-url").value;
    try {
        await navigator.clipboard.writeText(url);
        if (!signal.aborted && el("invitation-url").value === url)
            el("dialog-message").textContent = "コピーしました。送付先を限定してください。";
    } catch {
        if (!signal.aborted && el("invitation-url").value === url)
            el("dialog-message").textContent = "コピーできませんでした。招待URLを選択してコピーしてください。";
    }
});
el("reload").addEventListener("click", () => refresh());
async function refresh() {
    const signal = pageSignal();
    if (signal.aborted || busy || recoveryStep || operationDialog.open) return;
    setBusy(true);
    const notice = el("message");
    try {
        if ((retryListOnly || await identity(notice, signal)) && !signal.aborted) await load(signal);
    } catch {
        if (!signal.aborted) stopList(listUnavailableMessage);
    } finally {
        if (!signal.aborted) setBusy(false);
    }
}
const pageSignal = pageLifetime(() => {
    clearOperation();
    if (operationDialog.open) operationDialog.close();
    clearAccountList();
    el("message").textContent = "現在の認証状態を確認しています。";
    setBusy(true);
}, () => {
    busy = false;
    return refresh();
});
refresh();
})();
