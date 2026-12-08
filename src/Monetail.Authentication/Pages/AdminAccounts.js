"use strict";
(() => {
const { normalizeSavedText, send, authenticate, readCurrentAccount, needsRecentVerification, explainForbidden } = window.AuthPasskeys;
const el = id => document.getElementById(id);
const labels = { invited: "招待中", unregistered: "未登録・招待なし", active: "利用中", suspended: "停止中" };
const states = Object.keys(labels);
const collator = new Intl.Collator("ja");
let current, draft, busy = false;
let creationOutcomeUnknown = false;

// 状態はAPIの判定を使い、メモ優先の五十音順とIDで表示順を安定させる。
function compare(a, b) {
    const state = states.indexOf(a.registrationStatus) - states.indexOf(b.registrationStatus);
    if (state) return state;
    const left = a.adminNote || a.displayName, right = b.adminNote || b.displayName;
    if (!left && right) return 1;
    if (left && !right) return -1;
    return (left && right ? collator.compare(left, right) : 0) || (a.authUserId < b.authUserId ? -1 : a.authUserId > b.authUserId ? 1 : 0);
}
async function read(path) {
    const response = await fetch(path, { credentials: "same-origin", cache: "no-store" });
    if (!response.ok) { const error = new Error(); error.status = response.status; throw error; }
    return response.json();
}
async function identity(notice) {
    const account = await readCurrentAccount();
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
async function load() {
    let rows;
    try { rows = await read("/admin/accounts"); }
    catch (error) {
        if (error.status === 401) {
            showOperationError(error, el("message"));
            return false;
        }
        if (error.status !== 403) throw error;
        showForbidden(await explainForbidden(current.authUserId, { admin: true }),
            el(draft ? "dialog-message" : "message"));
        return false;
    }
    el("accounts").replaceChildren();
    for (const account of rows.sort(compare)) {
        const row = document.createElement("tr");
        for (const value of [account.authUserId, account.displayName ?? "—", account.adminNote ?? "—",
            account.isGlobalAdmin ? "全体管理者" : "一般ユーザー", labels[account.registrationStatus],
            account.invitationExpiresAtUtc ? new Date(account.invitationExpiresAtUtc).toLocaleString() : "—"]) {
            const cell = document.createElement("td"); cell.textContent = value; row.append(cell);
        }
        const actions = document.createElement("td");
        const modes = account.registrationStatus === "invited" ? ["reissue", "cancel", "note"]
            : account.registrationStatus === "unregistered" ? ["reissue", "note"] : ["note"];
        for (const mode of modes) {
            const button = document.createElement("button"); button.type = "button";
            button.textContent = { reissue: "再発行", cancel: "取消", note: "メモ編集" }[mode];
            button.disabled = busy; button.addEventListener("click", () => open(mode, account)); actions.append(button);
        }
        row.append(actions); el("accounts").append(row);
    }
    el("message").textContent = `${rows.length}件のアカウント`;
    return true;
}
function setBusy(value) {
    busy = value;
    for (const button of document.querySelectorAll("button")) button.disabled = value;
    el("note").disabled = value;
    el("note").readOnly = creationOutcomeUnknown || draft?.submission !== undefined;
    el("invite").disabled = value || !current?.isGlobalAdmin;
}
function open(mode, account) {
    if (!current?.isGlobalAdmin) return;
    draft = { mode, id: account?.authUserId, accountId: current.authUserId, requestId: mode === "create" ? crypto.randomUUID() : null };
    el("dialog-title").textContent = { create: "新規招待", reissue: "招待を再発行", cancel: "招待を取り消す", note: "招待先メモを編集" }[mode];
    el("target").textContent = account ? `${account.adminNote || account.displayName || "名称未設定"}（${account.authUserId}）` : "一般ユーザーを招待します。招待の有効期間は7日間です。";
    el("note-field").hidden = mode !== "create" && mode !== "note";
    el("note").readOnly = false;
    el("note").value = account?.adminNote ?? "";
    el("dialog-message").textContent = mode === "reissue" ? "以前の招待リンクは使えなくなります。再発行しますか？"
        : mode === "cancel" ? "招待リンクを取り消しますか？ アカウントは削除されません。" : "";
    el("confirm").textContent = { create: "招待を発行", reissue: "再発行", cancel: "取り消す", note: "保存" }[mode];
    el("confirm").hidden = false; el("verify").hidden = true; el("issued").hidden = true;
    el("invitation-url").value = ""; el("close").textContent = "キャンセル";
    el("operation").showModal();
    (el("note-field").hidden ? el("confirm") : el("note")).focus();
}
function errorMessage(error) {
    if (error.status === 401) return "ログインが失効しました。別タブで同じアカウントにログインし直し、再試行してください。入力は保持しています。";
    if (error.status === 409) return "対象の状態が変わったため操作できません。一覧を確認してください。入力は保持しています。";
    if (error.status === 422) {
        const guidance = "この要求IDでは操作できません。一覧を確認してください。新規作成する場合はダイアログを開き直してください。";
        return creationOutcomeUnknown
            ? "先の作成要求の結果は未確定です。既に作成されている可能性があります。" + guidance
            : guidance;
    }
    if (error.status === 429) return "操作が続いています。時間をおいてやり直してください。";
    if (error.status === 404) return "対象アカウントを確認できません。入力は保持しています。";
    if (error.status === 400) return "入力を確認してください。招待先メモは100文字以内です。";
    if (error.name === "NotAllowedError" || error.name === "AbortError") return "本人確認を中止しました。入力は保持しています。もう一度お試しください。";
    return "通信または操作に失敗しました。処理済みの可能性があります。一覧を確認し、このダイアログから再試行してください。新規招待には同じ要求IDを使います。";
}
function clearAccountList() {
    current = null;
    el("accounts").replaceChildren();
    el("message").textContent = "";
}
function discardChangedAccount(text) {
    draft = null;
    if (el("operation").open) el("operation").close();
    clearAccountList();
    el("message").textContent = text;
}
function stopForPermissionLoss(notice) {
    // 入力はダイアログに残し、権限が戻ってもこの操作は再送できないようにする。
    draft = null;
    el("confirm").hidden = true;
    el("verify").hidden = true;
    clearAccountList();
    notice.textContent = "全体管理者の権限がありません。";
}
function showOperationError(error, notice) {
    if (error.status === 401) clearAccountList();
    notice.textContent = errorMessage(error);
}
function showForbidden(recovery, notice) {
    if (recovery.reason === "differentAccount") {
        discardChangedAccount(recovery.message);
        return;
    }
    if (recovery.reason === "permission") {
        stopForPermissionLoss(notice);
        return;
    }
    if (recovery.reason === "signedOut") clearAccountList();
    notice.textContent = recovery.message;
}

async function readCreationResult(response) {
    const result = await response.json();
    if (typeof result?.authUserId !== "string" ||
        !/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i.test(result.authUserId))
        throw new Error();
    if (response.status === 200 && result.enrollmentUrl === null && result.expiresAtUtc === null) return result;
    if (response.status !== 201 || typeof result.enrollmentUrl !== "string" || typeof result.expiresAtUtc !== "string" ||
        !Number.isFinite(Date.parse(result.expiresAtUtc))) throw new Error();
    const url = new URL(result.enrollmentUrl);
    if (url.origin !== location.origin || url.pathname !== "/auth/enroll" || url.username || url.password || url.search ||
        !/^#token=[A-Za-z0-9_-]{43}$/.test(url.hash)) throw new Error();
    return result;
}

function isUncertainCreationFailure(status) {
    return ![400, 401, 403, 413, 415, 422, 429].includes(status);
}

async function createAccount(note) {
    draft.submission ??= { adminNote: note };
    try {
        return await send("/admin/accounts", draft.submission, "POST", {
            idempotencyKey: draft.requestId, readSuccess: readCreationResult
        });
    } catch (error) {
        if (error.status === 422) {
            el("confirm").hidden = true;
        } else if (isUncertainCreationFailure(error.status)) {
            creationOutcomeUnknown = true;
            el("confirm").textContent = "同じ内容で再試行";
        } else if (!creationOutcomeUnknown) {
            delete draft.submission;
        }
        throw error;
    }
}

async function perform(verifyOnly = false) {
    if (busy || !draft || (verifyOnly ? el("verify").hidden : el("confirm").hidden)) return;
    const note = el("note").value;
    if (!draft.submission && normalizeSavedText(note).length > 100) { el("dialog-message").textContent = "招待先メモは100文字以内で入力してください。"; return; }
    setBusy(true); el("verify").hidden = true;
    const notice = el("dialog-message");
    let verifying = false;
    try {
        if (!await identity(notice)) return;
        if (verifyOnly || needsRecentVerification(current)) {
            verifying = true;
            el("dialog-message").textContent = "端末でパスキーを選んで本人確認してください。";
            await authenticate("/auth/reauthentication");
            if (!await identity(notice)) return;
            verifying = false;
            if (verifyOnly) {
                el("confirm").hidden = false;
                el("dialog-message").textContent = "本人確認が完了しました。入力内容を確認して操作してください。";
                return;
            }
        }
        const base = "/admin/accounts", target = base + "/" + encodeURIComponent(draft.id);
        const result = draft.mode === "create" ? await createAccount(note)
            : draft.mode === "note" ? await send(target + "/admin-note", { adminNote: note }, "PATCH")
            : await send(target + "/enrollment-invitation", undefined, draft.mode === "cancel" ? "DELETE" : "POST");
        el("confirm").hidden = true; el("close").textContent = "閉じる";
        if (result?.enrollmentUrl) {
            el("invitation-url").value = result.enrollmentUrl; el("issued").hidden = false;
            el("dialog-message").textContent = "発行しました。招待URLはこの場でのみ表示できます。送付先を限定してください。";
        } else {
            el("dialog-message").textContent = draft.mode === "create"
                ? `作成済みのアカウントです（${result.authUserId}）。URLは復元できません。一覧から招待を再発行してください。`
                : "保存しました。";
        }
        draft = null;
        creationOutcomeUnknown = false;
        await load().catch(() => { el("message").textContent = "操作は成功しましたが一覧を取得できません。再読み込みしてください。"; });
    } catch (error) {
        if (error.status === 403) {
            const recovery = await explainForbidden(draft.accountId, { admin: true, recent: !verifying });
            showForbidden(recovery, notice);
            if (recovery.reason === "verification") {
                el("verify").hidden = false;
                el("confirm").hidden = true;
            }
        } else {
            showOperationError(error, notice);
            const uncertainCreation = creationOutcomeUnknown && isUncertainCreationFailure(error.status);
            if (!verifying && (!error.status || error.status >= 500 || uncertainCreation)) {
                if (!await load().catch(() => false)) {
                    const guidance = "一覧を取得できませんでした。再読み込みしてください。";
                    if (current) el("message").textContent = guidance;
                    if (el("operation").open) notice.textContent += " " + guidance;
                }
            }
        }
    } finally { setBusy(false); }
}
el("invite").addEventListener("click", () => open("create"));
el("operation-form").addEventListener("submit", event => { event.preventDefault(); return perform(); });
el("verify").addEventListener("click", () => perform(true));
function canCloseOperation() {
    return !busy && (!creationOutcomeUnknown || window.confirm("既にアカウントが作成されている可能性があります。閉じるとこの要求は再試行できなくなります。閉じますか？"));
}
el("close").addEventListener("click", () => { if (canCloseOperation()) el("operation").close(); });
el("operation").addEventListener("cancel", event => { if (!canCloseOperation()) event.preventDefault(); });
el("operation").addEventListener("close", () => {
    draft = null;
    creationOutcomeUnknown = false;
    el("invitation-url").value = "";
    el("issued").hidden = true;
    el("note").value = "";
});
el("copy").addEventListener("click", async () => {
    try { await navigator.clipboard.writeText(el("invitation-url").value); el("dialog-message").textContent = "コピーしました。送付先を限定してください。"; }
    catch { el("dialog-message").textContent = "コピーできませんでした。招待URLを選択してコピーしてください。"; }
});
el("reload").addEventListener("click", () => refresh());
async function refresh() {
    setBusy(true);
    const notice = el("message");
    try { if (await identity(notice)) await load(); }
    catch (error) { showOperationError(error, notice); }
    finally { setBusy(false); }
}
refresh();
})();
