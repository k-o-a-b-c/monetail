"use strict";
(() => {
const { pageLifetime, normalizeSavedText, send, authenticate, signIn, readCurrentAccount, needsRecentVerification, explainForbidden } = window.AuthPasskeys;
const el = id => document.getElementById(id);
const labels = { invited: "招待中", unregistered: "未登録・招待なし", active: "利用中", suspended: "停止中" };
const states = Object.keys(labels);
const collator = new Intl.Collator("ja");
let current, draft, busy = false, awaitingLogin = false;
let creationOutcomeUnknown = false, listAvailable = false;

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
        else if (awaitingLogin) throw error;
        else discardChangedAccount("現在の認証状態を取得できません。再試行してください。");
        return false;
    }
    if (signal.aborted) return false;
    if (draft && account.authUserId !== draft.accountId) {
        discardChangedAccount("ログイン中のアカウントが変わったため、操作を中止しました。");
        return false;
    }
    if (!account.isGlobalAdmin) {
        stopForPermissionLoss(notice);
        return false;
    }
    current = account;
    return true;
}
function availableModes(account) {
    return account.registrationStatus === "invited" ? ["reissue", "cancel", "note"]
        : account.registrationStatus === "unregistered" ? ["reissue", "note"] : ["note"];
}
function accountSummary(account) {
    return `${account.adminNote || account.displayName || "名称未設定"}（${account.authUserId}）`;
}
async function load(signal) {
    let rows;
    try {
        rows = await read("/admin/accounts", signal);
        if (signal.aborted) return false;
        if (!Array.isArray(rows) || rows.some(row => typeof row?.authUserId !== "string")) throw new Error();
    }
    catch (error) {
        if (signal.aborted) return false;
        if (error.status === 401) {
            requireLogin(el("message"));
            return false;
        }
        if (error.status === 403 && !el("issued").hidden) {
            clearIssuedInvitation();
            el("dialog-message").textContent = "招待は発行済みです。管理権限を確認できないためURLを非表示にしました。";
        }
        stopList("一覧を取得できませんでした。再試行してください。");
        return false;
    }
    el("accounts").replaceChildren();
    for (const account of rows.sort(compare)) {
        const row = document.createElement("tr");
        for (const value of [account.authUserId, account.displayName ?? "—", account.adminNote ?? "—",
            account.isGlobalAdmin ? "全体管理者" : "一般ユーザー", labels[account.registrationStatus],
            account.invitationExpiresAtUtc ? new Date(account.invitationExpiresAtUtc).toLocaleString() : "—"]) {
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
            actions.append(button);
        }
        row.append(actions);
        el("accounts").append(row);
    }
    listAvailable = true;
    el("reload").textContent = "再読み込み";
    el("message").textContent = `${rows.length}件のアカウント`;
    return rows;
}
function setBusy(value) {
    busy = value;
    for (const button of document.querySelectorAll("button")) button.disabled = value;
    el("note").disabled = value || awaitingLogin;
    el("note").readOnly = creationOutcomeUnknown || draft?.submission !== undefined;
    el("invite").disabled = value || awaitingLogin || !current?.isGlobalAdmin || !listAvailable;
    el("reload").disabled = value || awaitingLogin;
    if (!value && awaitingLogin) el("login-again").focus();
}
function open(mode, account) {
    if (busy || awaitingLogin || el("operation").open || !current?.isGlobalAdmin || !listAvailable) return;
    el("operation-details").hidden = false;
    draft = { mode, id: account?.authUserId, accountId: current.authUserId, requestId: mode === "create" ? crypto.randomUUID() : null };
    el("dialog-title").textContent = { create: "新規招待", reissue: "招待を再発行", cancel: "招待を取り消す", note: "招待先メモを編集" }[mode];
    el("target").textContent = account ? accountSummary(account) : "一般ユーザーを招待します。招待の有効期間は7日間です。";
    el("note-field").hidden = mode !== "create" && mode !== "note";
    el("note").readOnly = false;
    el("note").value = account?.adminNote ?? "";
    el("dialog-message").textContent = mode === "reissue" ? "以前の招待リンクは使えなくなります。再発行しますか？"
        : mode === "cancel" ? "招待リンクを取り消しますか？ アカウントは削除されません。" : "";
    el("confirm").textContent = { create: "招待を発行", reissue: "再発行", cancel: "取り消す", note: "保存" }[mode];
    el("confirm").hidden = false;
    el("issued").hidden = true;
    el("invitation-url").value = "";
    el("close").textContent = "キャンセル";
    el("operation").showModal();
    (el("note-field").hidden ? el("confirm") : el("note")).focus();
}
function errorMessage(error) {
    if (error.status === 429) return "操作が続いています。時間をおいてやり直してください。";
    if (error.status === 400) return "入力を確認してください。招待先メモは100文字以内です。";
    if (error.name === "NotAllowedError" || error.name === "AbortError") return "本人確認を中止しました。入力は保持しています。もう一度お試しください。";
    return "操作を完了できませんでした。入力は保持しています。もう一度お試しください。";
}
function stopList(text) {
    listAvailable = false;
    el("accounts").replaceChildren();
    el("reload").textContent = "再試行";
    el("message").textContent = text;
}
function clearAccountList() {
    current = null;
    stopList("");
}

function discardChangedAccount(text) {
    clearOperation();
    if (el("operation").open) el("operation").close();
    clearAccountList();
    el("message").textContent = text;
}
function clearIssuedInvitation() {
    el("invitation-url").value = "";
    el("issued").hidden = true;
}
function stopForPermissionLoss(notice) {
    draft = null;
    setCreationOutcomeUnknown(false);
    awaitingLogin = false;
    el("operation-details").hidden = true;
    el("target").textContent = "";
    el("note").value = "";
    el("confirm").hidden = true;

    el("login-again").hidden = true;
    clearIssuedInvitation();
    clearAccountList();
    notice.textContent = "全体管理者の権限がありません。";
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
    awaitingLogin = true;
    el("confirm").hidden = true;

    el("login-again").hidden = false;
    el("dialog-message").textContent = message + "同じアカウントでログインし直すと、入力を確認して続けられます。";
}
function showForbidden(recovery, notice) {
    if (recovery.reason === "unavailable" && awaitingLogin) {
        clearAccountList();
        notice.textContent = recovery.message;
    } else if (recovery.reason === "differentAccount" || recovery.reason === "unavailable")
        discardChangedAccount(recovery.message);
    else if (recovery.reason === "permission")
        stopForPermissionLoss(notice);
    else if (recovery.reason === "signedOut")
        requireLogin(notice);
    else
        notice.textContent = recovery.message;
}

async function loginAgain() {
    const signal = pageSignal();
    if (signal.aborted || busy || !awaitingLogin || !draft) return;
    setBusy(true);
    const notice = el("dialog-message");
    notice.textContent = "端末でパスキーを選んでログインしてください。";
    try {
        try { await signIn(signal); }
        catch (error) {
            // 他のタブでログイン済みでも、本人と管理権限の照合を省かない。
            if (error.status !== 409) throw error;
        }
        if (signal.aborted || !await identity(notice, signal) || signal.aborted) return;
        const rows = await load(signal);
        if (signal.aborted || !rows) return;
        if (draft.id) {
            const target = rows.find(account => account.authUserId === draft.id);
            if (!target || !availableModes(target).includes(draft.mode)) {
                el("operation").close();
                el("message").textContent = "対象の状態が変わったため操作を中止しました。一覧を確認してください。";
                return;
            }
            el("target").textContent = accountSummary(target);
        }
        awaitingLogin = false;
        el("operation-details").hidden = false;
        el("login-again").hidden = true;
        el("confirm").hidden = false;
        notice.textContent = "ログインし直しました。内容を確認して操作してください。";
    } catch (error) {
        if (signal.aborted) return;
        clearAccountList();
        notice.textContent = error.name === "NotAllowedError" || error.name === "AbortError"
            ? "ログインを中止しました。もう一度お試しください。"
            : "ログインまたは認証状態の確認ができませんでした。もう一度お試しください。";
    } finally { if (!signal.aborted) setBusy(false); }
    if (!awaitingLogin) el("confirm").focus();
}

async function readCreationResult(response) {
    const result = await response.json();
    if (typeof result?.authUserId !== "string" ||
        !/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i.test(result.authUserId))
        throw new Error();
    if (response.status === 200 && result.enrollmentUrl === null && result.expiresAtUtc === null) return result;
    if (response.status !== 201) throw new Error();
    return validateInvitation(result);
}

function validateInvitation(result) {
    if (typeof result?.enrollmentUrl !== "string" || typeof result.expiresAtUtc !== "string" ||
        !Number.isFinite(Date.parse(result.expiresAtUtc))) throw new Error();
    const url = new URL(result.enrollmentUrl);
    if (url.origin !== location.origin || url.pathname !== "/auth/enroll" || url.username || url.password || url.search ||
        !/^#token=[A-Za-z0-9_-]{43}$/.test(url.hash)) throw new Error();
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
            idempotencyKey: operation.requestId, readSuccess: readCreationResult, signal
        });
    }

    const target = base + "/" + encodeURIComponent(operation.id);
    if (operation.mode === "note")
        return send(target + "/admin-note", { adminNote: note }, "PATCH", { successStatus: 204, signal });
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

async function completeOperation(mode, result, notice, signal) {
    el("confirm").hidden = true;
    el("close").textContent = "閉じる";
    if (result?.enrollmentUrl) {
        el("invitation-url").value = result.enrollmentUrl;
        el("issued").hidden = false;
        notice.textContent = "発行しました。招待URLはこの場でのみ表示できます。送付先を限定してください。";
    } else {
        notice.textContent = mode === "create"
            ? `作成済みのアカウントです（${result.authUserId}）。URLは復元できません。一覧から招待を再発行してください。`
            : "保存しました。";
    }
    draft = null;
    setCreationOutcomeUnknown(false);
    if (!await load(signal) && !signal.aborted)
        el("message").textContent = "操作は成功しました。 " + el("message").textContent;
}

async function perform() {
    const signal = pageSignal();
    if (signal.aborted || busy || awaitingLogin || !draft || el("confirm").hidden) return;
    const note = el("note").value;
    const notice = el("dialog-message");
    if (!draft.submission && normalizeSavedText(note).length > 100) {
        notice.textContent = "招待先メモは100文字以内で入力してください。";
        return;
    }
    setBusy(true);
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

        if (!signal.aborted) await completeOperation(operation.mode, result, notice, signal);
    } finally {
        if (!signal.aborted) setBusy(false);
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
        el("operation").close();
        stopList(unresolved ? "書込結果を確認できませんでした。一覧を再試行してください。"
            : "この操作は続行できません。一覧を再試行してください。");
    } else {
        notice.textContent = creationOutcomeUnknown ? "先の作成要求の結果は未確定です。 " + errorMessage(error) : errorMessage(error);
    }
}
el("invite").addEventListener("click", () => open("create"));
el("operation-form").addEventListener("submit", event => {
    event.preventDefault();
    return perform();
});
el("login-again").addEventListener("click", loginAgain);
function canCloseOperation() {
    return !busy && (!creationOutcomeUnknown || window.confirm("既にアカウントが作成されている可能性があります。閉じるとこの要求は再試行できなくなります。閉じますか？"));
}
el("close").addEventListener("click", () => { if (canCloseOperation()) el("operation").close(); });
el("operation").addEventListener("cancel", event => { if (!canCloseOperation()) event.preventDefault(); });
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
    awaitingLogin = false;
    el("login-again").hidden = true;
    clearIssuedInvitation();
    el("target").textContent = "";
    el("note").value = "";
    el("dialog-message").textContent = "";
}
el("operation").addEventListener("close", () => {
    if (el("operation").open) return;
    if (creationOutcomeUnknown)
        stopList("作成結果は未確認です。一覧を再試行してください。");
    clearOperation();
    setBusy(busy);
});
el("copy").addEventListener("click", async () => {
    const signal = pageSignal();
    if (signal.aborted || el("issued").hidden) return;
    try {
        await navigator.clipboard.writeText(el("invitation-url").value);
        if (!signal.aborted) el("dialog-message").textContent = "コピーしました。送付先を限定してください。";
    }
    catch { if (!signal.aborted) el("dialog-message").textContent = "コピーできませんでした。招待URLを選択してコピーしてください。"; }
});
el("reload").addEventListener("click", () => refresh());
async function refresh() {
    const signal = pageSignal();
    if (signal.aborted || busy || awaitingLogin || el("operation").open) return;
    setBusy(true);
    const notice = el("message");
    try { if (await identity(notice, signal) && !signal.aborted) await load(signal); }
    catch { if (!signal.aborted) stopList("一覧を取得できませんでした。再試行してください。"); }
    finally { if (!signal.aborted) setBusy(false); }
}
const pageSignal = pageLifetime(() => {
    clearOperation();
    if (el("operation").open) el("operation").close();
    clearAccountList();
    el("message").textContent = "現在の認証状態を確認しています。";
    setBusy(true);
}, () => {
    busy = false;
    return refresh();
});
refresh();
})();
