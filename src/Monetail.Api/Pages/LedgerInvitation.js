"use strict";
(() => {
const key = "monetail.ledgerInvitation", el = id => document.getElementById(id);
let state, preview, previewAccount, busy = false;
const uuid = value => typeof value === "string" && /^(?:[0-9a-f]{32}|[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12})$/i.test(value);
const validUuid = value => uuid(value) && /[1-9a-f]/i.test(value);
const same = (a, b) => a?.replaceAll("-", "").toLowerCase() === b?.replaceAll("-", "").toLowerCase();
function message(text) { el("message").textContent = text; }
function buttons(...ids) { for (const id of ["preview", "accept", "check", "invitation-login"]) el(id).hidden = !ids.includes(id); el("back").hidden = !!state?.pending; }
function loginAction() {
    el("invitation-login").textContent = state?.pending ? "元のアカウントでログインし直す" : "ログイン";
    buttons("invitation-login");
}
function save() { sessionStorage.setItem(key, JSON.stringify(state)); }
function saveWithoutToken() {
    // 利用不能が確定したトークンは、保存の成否に関係なく使用しない。
    state = { pending: state.pending };
    try {
        save();
        return true;
    } catch {
        // 古いトークンを残さないようにし、可能ならトークンなしの結果不明記録だけを保存する。
        try { sessionStorage.removeItem(key); } catch { /* 保存先が利用できない。 */ }
        try { save(); } catch { /* 記録の復元は保証できない。 */ }
        stopStorage();
        return false;
    }
}
const problemBase = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#";
const unavailableMessages = {
    invitation_invalid: "無効な招待です。",
    invitation_used: "この招待リンクは使用済みです。",
    invitation_revoked: "無効な招待です。",
    invitation_expired: "招待の期限が切れています。"
};
async function readJson(response, mediaType, problemStatus) {
    const contentType = response.headers?.get("Content-Type")?.trim() ?? "";
    const type = /^(application\/(?:problem\+)?json)(?:\s*;\s*charset\s*=\s*(?:utf-8|"utf-8"))?$/i.exec(contentType);
    if (type?.[1].toLowerCase() !== mediaType) throw new Error();
    // BOMを除去せず、文字コード不正も置換しない。構文解析は標準JSONに委ねる。
    const text = new TextDecoder("utf-8", { fatal: true, ignoreBOM: true }).decode(await response.arrayBuffer());
    const value = JSON.parse(text);
    // JSON.parseが上書きする重複キーと単独サロゲートだけを、構文確認済み文字列から検出する。
    const objects = [];
    for (const match of text.matchAll(/("(?:[^"\\]|\\.)*")\s*(:)?|[{}]/g)) {
        if (match[0] === "{") objects.push(new Set());
        else if (match[0] === "}") objects.pop();
        else {
            const decoded = JSON.parse(match[1]);
            if (!decoded.isWellFormed()) throw new Error();
            if (match[2]) {
                const keys = objects.at(-1);
                if (keys.has(decoded)) throw new Error();
                keys.add(decoded);
                if (problemStatus !== undefined && objects.length === 1 && decoded === "status" &&
                    /^\s*(\d+)\s*[,}]/.exec(text.slice(match.index + match[0].length))?.[1] !== String(problemStatus)) throw new Error();
            }
        }
    }
    if (!value || typeof value !== "object" || Array.isArray(value)) throw new Error();
    return value;
}
async function readProblem(response, status) {
    if (response.status !== status) throw new Error();
    const result = await readJson(response, "application/problem+json", status);
    if (typeof result.type !== "string" || result.status !== status ||
        typeof result.title !== "string" || typeof result.detail !== "string" ||
        ["field", "latest", "errors", "permissions"].some(key => Object.hasOwn(result, key))) throw new Error();
    return result.type;
}
async function unavailable(response) {
    if (response.status === 409) {
        const type = await readProblem(response, 409);
        return ["invitation_used", "invitation_revoked", "invitation_expired"].find(code => type === problemBase + code);
    }
    if (response.status === 404) {
        // invitation_invalidの標準化までは、現行の業務エラー形式だけを受け入れる。
        const result = await readJson(response, "application/json");
        if (result.code === "invitation_invalid" && typeof result.message === "string" &&
            result.field === null && result.latest === null && result.permissions === null &&
            !["type", "title", "status", "detail", "errors"].some(key => Object.hasOwn(result, key))) return result.code;
    }
}
function showUnavailable(code) {
    if (!clear()) return;
    buttons();
    el("back").hidden = true;
    message(unavailableMessages[code]);
}
function validName(value) {
    return typeof value === "string" && value.length >= 1 && value.length <= 100 &&
        window.AuthPasskeys.normalizeSavedText(value) === value;
}
function validLedger(result) {
    return validUuid(result?.ledgerId) && validName(result.name) &&
        ["Admin", "Editor", "Viewer"].includes(result.role) && validUuid(result.revision) &&
        (result.myPersonId === null || validUuid(result.myPersonId));
}
function validPreview(result) {
    return validUuid(result.ledgerId) && validName(result.ledgerName) &&
        window.AuthPasskeys.isUtcDateTime(result.expiresAtUtc);
}
function discardMemory() {
    state = null;
    preview = null;
    previewAccount = null;
    el("ledger-name").textContent = "";
}
function stopStorage() {
    discardMemory();
    buttons();
    el("back").hidden = true;
    message("招待情報を一時保存・復元できません。参加処理を中止しました。");
}
function clear() {
    discardMemory();
    try {
        sessionStorage.removeItem(key);
        return true;
    } catch {
        // 削除できない場合も、上書きできれば旧記録を復元させない。
        try { sessionStorage.setItem(key, "null"); } catch { /* 保存先が利用できない。 */ }
        stopStorage();
        return false;
    }
}
function complete() {
    if (!clear()) return;
    buttons();
    message("家計簿に参加しました。Windows版で家計簿を開いてください。");
}
function unknown() { buttons("check"); message("参加できたか確認できませんでした。"); }
async function me() {
    let user;
    try { user = await window.AuthPasskeys.readCurrentAccount(); }
    catch (error) {
        if (error.status !== 401) throw error;
        el("back").textContent = "ログイン画面に戻る";
        loginAction();
        message("ログインしてから操作を続けてください。");
        return null;
    }
    el("back").textContent = "ログイン情報に戻る";
    if (state.pending && !same(user.authUserId, state.pending.accountId)) {
        if (!clear()) return null;
        buttons();
        el("back").textContent = "アカウント設定に戻る";
        message("元の操作と異なるアカウントです。元の操作を終了しました。");
        return null;
    }
    return user;
}
async function run(action) {
    if (busy) return; busy = true;
    for (const button of document.querySelectorAll("button")) button.disabled = true;
    try { await action(); }
    catch { if (state?.pending) unknown(); else { buttons("preview"); message("確認できませんでした。通信状態を確認して再試行してください。"); } }
    finally { busy = false; for (const button of document.querySelectorAll("button")) button.disabled = false; }
}
async function showPreview() {
    if (!state || state.pending) { if (state?.pending) unknown(); return; }
    const viewer = await me(); if (!viewer) return;
    const response = await window.AuthPasskeys.sendWithCsrf("/ledger-invitations/preview", { token: state.token });
    if (response.status === 401) {
        loginAction();
        message("ログインしてください。");
        return;
    }
    const unavailableCode = await unavailable(response);
    if (unavailableCode) {
        showUnavailable(unavailableCode);
        return;
    }
    if (response.status !== 200) throw new Error();
    const result = await readJson(response, "application/json");
    if (!validPreview(result) || !["valid", "already_member"].includes(result.status)) throw new Error();
    previewAccount = viewer.authUserId; preview = result; el("ledger-name").textContent = result.ledgerName;
    if (result.status === "already_member") {
        if (!clear()) return;
        buttons();
        message("この家計簿には参加済みです。");
    }
    else { buttons("accept"); message(`「${result.ledgerName}」に参加しますか？`); }
}
async function accept() {
    if (!state || !preview || state.pending) return;
    const user = await me(); if (!user) return;
    if (!same(user.authUserId, previewAccount)) { buttons(); message("確認時と異なるアカウントです。招待を開き直してください。"); return; }
    // 保存できた場合だけ送信する。応答より先に結果不明を記録し、再読込でも自動再送しない。
    state.pending = { accountId: user.authUserId, ledgerId: preview.ledgerId };
    try { save(); } catch { stopStorage(); return; }
    unknown();
    await sendAccept(false);
}
async function sendAccept(recovering) {
    const response = await window.AuthPasskeys.sendWithCsrf("/ledger-invitations/accept", { token: state.token });
    if (response.status === 401) {
        loginAction();
        message("ログインしてから参加状況を確認してください。");
        return false;
    }
    const unavailableCode = await unavailable(response);
    if (unavailableCode) {
        if (!recovering) showUnavailable(unavailableCode);
        else return saveWithoutToken();
        return false;
    }
    if (response.status !== 200) return false;
    const result = await readJson(response, "application/json");
    if (result.status === "joined" && validLedger(result.ledger) && result.ledger.role === "Viewer" &&
        result.ledger.myPersonId === null && same(result.ledger.ledgerId, state.pending.ledgerId)) complete();
    else if (result.status === "already_member" && validPreview(result) && same(result.ledgerId, state.pending.ledgerId)) complete();
    else unknown();
    return false;
}
async function checkMembership() {
    if (!await me()) return false;
    const response = await fetch("/ledgers/" + encodeURIComponent(state.pending.ledgerId), { credentials: "same-origin", cache: "no-store" });
    if (response.status === 200) {
        const result = await readJson(response, "application/json");
        if (!validLedger(result) || !same(result.ledgerId, state.pending.ledgerId)) throw new Error();
        complete();
    } else if (response.status === 404) {
        if (await readProblem(response, 404) !== problemBase + "not_found") throw new Error();
        if (state.token) return true;
        if (!clear()) return false;
        buttons();
        el("back").hidden = true;
        message("家計簿に参加できませんでした。");
    } else if (response.status === 401) {
        loginAction();
        message("ログインしてから参加状況を確認してください。");
    } else unknown();
    return false;
}
async function check() {
    if (!state?.pending) return;
    if (!await checkMembership()) return;
    if (!await me()) return;
    // 明示再試行1回の中で、未参加を確認した場合だけ同じトークンを送る。
    if (await sendAccept(true)) await checkMembership();
}
el("preview").addEventListener("click", () => run(showPreview));
el("accept").addEventListener("click", () => run(accept));
el("check").addEventListener("click", () => run(check));
el("back").addEventListener("click", () => {
    if (busy || state?.pending || el("back").hidden) return;
    if (clear()) location.assign("/auth/login");
});
// フラグメントは保存・通信に先立って除去する。結果不明の記録を別リンクで置き換えない。
const hash = location.hash;
history.replaceState(null, "", "/ledger-invitation");
try {
    const stored = sessionStorage.getItem(key);
    state = stored ? JSON.parse(stored) : null;
    if (state && ((state.token === undefined ? !state.pending :
        typeof state.token !== "string" || !/^[A-Za-z0-9_-]{43}$/.test(state.token)) ||
        state.pending && (!validUuid(state.pending.accountId) || !validUuid(state.pending.ledgerId)))) throw new Error();
    if (hash && !state?.pending) {
        if (!/^#token=[A-Za-z0-9_-]{43}$/.test(hash)) { clear(); throw new Error(); }
        state = { token: hash.slice(7) }; save();
    }
    if (!state) { buttons(); el("back").hidden = true; message("招待リンクを開き直してください。"); }
    else if (state.pending) unknown();
    else run(showPreview);
} catch { stopStorage(); }
})();
