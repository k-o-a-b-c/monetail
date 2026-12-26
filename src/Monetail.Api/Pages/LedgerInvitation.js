"use strict";
(() => {
const key = "monetail.ledgerInvitation";
const el = id => document.getElementById(id);
const actions = ["accept", "check", "preview", "back"];
const loginUrl = "/auth/login?returnUrl=/ledger-invitation";
const tokenFormat = /^[A-Za-z0-9_-]{43}$/;
const uuid = value => typeof value === "string" && /^(?:[0-9a-f]{32}|[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12})$/i.test(value);
const validUuid = value => uuid(value) && /[1-9a-f]/i.test(value);
const canonicalUuid = value => value?.toLowerCase().replace(/^([0-9a-f]{8})([0-9a-f]{4})([0-9a-f]{4})([0-9a-f]{4})([0-9a-f]{12})$/, "$1-$2-$3-$4-$5");
const same = (a, b) => canonicalUuid(a) === canonicalUuid(b);
let state, preview, viewer, visit, busy = false;
const problemBase = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#";
const unavailableMessages = {
    invitation_invalid: "無効な招待です。",
    invitation_used: "この招待リンクは使用済みです。",
    invitation_revoked: "無効な招待です。",
    invitation_expired: "招待の期限が切れています。"
};
// DEC-398・555。期限は実際の1要求ごとに設け、本文の読取完了まで維持する。
async function fetchInvitation(path, options) {
    const auth = path === "/auth/me" || path === "/auth/csrf";
    const limit = auth ? Infinity : 16 * 1024 * 1024;
    const signal = AbortSignal.any([options.signal, AbortSignal.timeout(10_000)]);
    const response = await fetch(path, { ...options, signal });
    const reader = response.body?.getReader();
    const cancel = () => { void reader?.cancel().catch(() => {}); };
    signal.addEventListener("abort", cancel, { once: true });
    try {
        signal.throwIfAborted();
        // Cookie経路は非圧縮。Fetchが公開しない展開前のバイト数は推定しない。
        const encoding = response.headers.get("Content-Encoding");
        const length = response.headers.get("Content-Length");
        if (!auth && ((encoding !== null && encoding.trim().toLowerCase() !== "identity") ||
            (length !== null && /^\d+$/.test(length) && Number(length) > limit))) throw new Error();

        let bytes = new Uint8Array(0), size = 0;
        while (reader) {
            const { done, value } = await reader.read();
            signal.throwIfAborted();
            if (done) break;
            // 認証エラーは本文終端を確認してからHTTP状態を渡す。不要な本文は保持しない。
            if (auth && response.status !== 200) continue;
            if (value.byteLength > limit - size) throw new Error();
            const end = size + value.byteLength;
            if (end > bytes.length) {
                const next = new Uint8Array(Math.min(limit, Math.max(end, bytes.length * 2)));
                next.set(bytes);
                bytes = next;
            }
            bytes.set(value, size);
            size = end;
        }
        // 後続のJSON・境界エラー識別には読取が完了した応答だけを渡す。
        return new Response(size ? bytes.subarray(0, size) : null, { status: response.status, headers: response.headers });
    } catch (error) {
        cancel();
        throw error;
    } finally {
        signal.removeEventListener("abort", cancel);
        reader?.releaseLock();
    }
}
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
        ["field", "latest", "permissions"].some(key => Object.hasOwn(result, key))) throw new Error();
    if (Object.hasOwn(result, "errors") && !(status === 400 && result.type === problemBase + "invalid_input" &&
        result.errors && typeof result.errors === "object" && !Array.isArray(result.errors) &&
        Object.entries(result.errors).length > 0 && Object.values(result.errors).every(items =>
            Array.isArray(items) && items.length > 0 && items.every(item => typeof item === "string")))) throw new Error();
    return result.type;
}
async function unavailable(response) {
    if (response.status === 409) {
        const type = await readProblem(response, 409);
        return ["invitation_used", "invitation_revoked", "invitation_expired"].find(code => type === problemBase + code);
    }
    if (response.status === 404) {
        const type = await readProblem(response, 404);
        if (type === problemBase + "invitation_invalid") return "invitation_invalid";
    }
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
const readSuccess = response => readJson(response, "application/json");

function display(text, ...visible) {
    el("message").textContent = text;
    for (const id of actions) el(id).hidden = !visible.includes(id);
    el("back").textContent = viewer ? "アカウント設定に戻る" : "戻る";
    const showName = !!viewer && visible.includes("accept");
    el("account-name").hidden = !showName;
    el("account-name").textContent = showName ? "ログイン中：" + viewer.displayName : "";
}

function clearStorage() {
    try { sessionStorage.removeItem(key); return true; }
    catch {
        // 削除が拒否されても、上書きできれば旧操作は復元させない。
        try { sessionStorage.setItem(key, "null"); return true; }
        catch { return false; }
    }
}

function stopStorage() {
    state = preview = null;
    display("招待情報を一時保存・復元できません。参加処理を中止しました。");
}

function store(next) {
    state = next;
    try { sessionStorage.setItem(key, JSON.stringify(next)); return true; }
    catch {
        // 古い機密値を戻さず、安全な新状態だけを保存できる場合は残す。
        clearStorage();
        try { sessionStorage.setItem(key, JSON.stringify(next)); } catch { /* 再読込後は保証できない。 */ }
        stopStorage();
        return false;
    }
}

function finish(text, allowBack = true) {
    state = preview = null;
    const cleared = clearStorage();
    display(cleared ? text : text + "\n招待情報の一時保存を削除できません。操作を終了しました。",
        ...(cleared && allowBack ? ["back"] : []));
}
function complete() { finish("家計簿に参加しました。Windows版で家計簿を開いてください。"); }
function unknown(notice = "") {
    display("参加できたか確認できませんでした。" + (notice ? "\n" + notice : ""), "check", "back");
}
function confirm(notice = "") {
    display("「" + preview.ledgerName + "」に参加しますか？" + (notice ? "\n" + notice : ""), "accept", "back");
}
function redirectLogin() {
    viewer = preview = null;
    display("ログイン画面へ移動します。");
    location.assign(loginUrl);
}

async function identify(signal) {
    let user;
    try { user = await window.AuthPasskeys.readCurrentAccount(signal, readSuccess, fetchInvitation); }
    catch (error) {
        signal.throwIfAborted();
        viewer = preview = null;
        throw error;
    }
    signal.throwIfAborted();
    viewer = user;
    if (state.pending && !same(user.authUserId, state.pending.accountId)) {
        finish("元の操作と異なるアカウントです。元の操作を終了しました。");
        return false;
    }
    return true;
}

async function previewForViewer(signal) {
    const response = await window.AuthPasskeys.sendWithCsrf("/ledger-invitations/preview",
        { token: state.token }, "POST", undefined, { signal, readSuccess, sendRequest: fetchInvitation });
    signal.throwIfAborted();
    if (response.status === 401) { redirectLogin(); return; }
    const code = await unavailable(response);
    signal.throwIfAborted();
    if (code) { finish(unavailableMessages[code], false); return; }
    if (response.status !== 200) throw Object.assign(new Error(), { notice: waitNotice(response) });
    const result = await readSuccess(response);
    signal.throwIfAborted();
    if (!validPreview(result) || !["valid", "already_member"].includes(result.status)) throw new Error();
    if (result.status === "already_member") { finish("この家計簿には参加済みです。"); return; }
    preview = result;
    confirm();
}

async function initialRead(signal) {
    if (!await identify(signal)) return;
    signal.throwIfAborted();
    if (state.pending) unknown();
    else await previewForViewer(signal);
}

function waitNotice(response) {
    if (response.status !== 429) return "";
    const header = response.headers?.get("Retry-After");
    const seconds = /^\d+$/.test(header ?? "") ? Number(header) : NaN;
    return Number.isSafeInteger(seconds)
        ? "操作が続いています。" + seconds + "秒以上おいてやり直してください。"
        : "操作が続いています。時間をおいてやり直してください。";
}

// 送信後は、操作が許す正規の拒否と、状態だけが一致する応答異常を区別する。
async function definiteRejection(response) {
    const status = response.status;
    const media = response.headers?.get("Content-Type")?.split(";")[0].trim().toLowerCase();
    if (status === 400 || status === 503) {
        if (media === "application/problem+json")
            return await readProblem(response, status) === problemBase + (status === 400 ? "invalid_input" : "store_unavailable");
        if (media !== "application/json")
            return window.AuthPasskeys.isEmptyStoreFailure(response);
        // ホストの認証・CSRFフィルターの拒否。表示文言ではなく実際の形式で確認する。
        const value = await readSuccess(response);
        return typeof value.message === "string" && value.message.trim().length > 0 &&
            !["type", "status", "title", "detail", "code", "field", "latest", "permissions", "errors"].some(k => Object.hasOwn(value, k));
    }
    if (![401, 403, 413, 415, 429].includes(status)) return false;
    if (media === "application/problem+json") return false;
    // JSONと明示された場合は空・不正JSONや誤った問題応答を境界拒否とみなさない。
    if (media === "application/json" || media?.endsWith("+json")) {
        const value = await readSuccess(response);
        if (status === 401 && value.code === "authentication_changed") {
            return typeof value.message === "string" && value.message.trim().length > 0 &&
                value.field === null && value.latest === null && value.permissions === null &&
                !["type", "status", "title", "detail", "errors"].some(k => Object.hasOwn(value, k));
        }
        return !hasProblemShape(value);
    }
    // 通常の本文なし・HTMLの境界拒否は許すが、別の業務問題を誤った媒体で返した場合は確定させない。
    const body = await response.text();
    try { return !hasProblemShape(JSON.parse(body)); }
    catch { return true; }
}

function hasProblemShape(value) {
    return value && typeof value === "object" &&
        ["type", "status", "title", "detail", "code", "errors", "field", "latest", "permissions"].some(k => Object.hasOwn(value, k));
}

async function acceptRequest(signal, recovering) {
    let sent = false;
    let response;
    try {
        response = await window.AuthPasskeys.sendWithCsrf("/ledger-invitations/accept", { token: state.token },
            "POST", undefined, { signal, readSuccess, sendRequest: fetchInvitation, beforeSend() {
                signal.throwIfAborted();
                if (!recovering) {
                    // CSRF取得後、実際のaccept送信直前にだけ記録する。記録不能なら送信しない。
                    const next = { token: state.token, pending: { accountId: viewer.authUserId, ledgerId: preview.ledgerId } };
                    try { sessionStorage.setItem(key, JSON.stringify(next)); }
                    catch { stopStorage(); throw new Error(); }
                    state = next;
                }
                sent = true;
            } });
    } catch (error) {
        signal.throwIfAborted();
        if (!state) return;
        if (!sent && !recovering) {
            if (error.status === 401) redirectLogin();
            else confirm("参加要求を送信できませんでした。時間をおいてやり直してください。");
            return;
        }
        throw error;
    }
    signal.throwIfAborted();
    if (response.status === 200) {
        const result = await readSuccess(response);
        signal.throwIfAborted();
        if (result.status === "joined" && validLedger(result.ledger) && result.ledger.role === "Viewer" &&
            result.ledger.myPersonId === null && same(result.ledger.ledgerId, state.pending.ledgerId) ||
            result.status === "already_member" && validPreview(result) && same(result.ledgerId, state.pending.ledgerId)) {
            complete();
            return;
        }
        throw new Error();
    }
    const code = await unavailable(response);
    signal.throwIfAborted();
    if (code) {
        if (!recovering) finish(unavailableMessages[code], false);
        else if (store({ pending: state.pending })) await membership(signal);
        return;
    }
    const rejected = await definiteRejection(response);
    signal.throwIfAborted();
    if (!rejected) throw new Error();
    if (!recovering && !store({ token: state.token })) return;
    if (response.status === 401) redirectLogin();
    else if (recovering) unknown(waitNotice(response));
    else confirm(waitNotice(response) || "参加できませんでした。時間をおいてやり直してください。");
}

async function accept(signal) {
    const previous = viewer.authUserId;
    if (!await identify(signal)) return;
    signal.throwIfAborted();
    if (!same(previous, viewer.authUserId)) {
        preview = null;
        await previewForViewer(signal);
        return;
    }
    await acceptRequest(signal, false);
}

async function membership(signal) {
    if (!await identify(signal)) return;
    signal.throwIfAborted();
    const response = await fetchInvitation("/ledgers/" + encodeURIComponent(canonicalUuid(state.pending.ledgerId)),
        { credentials: "same-origin", cache: "no-store", signal });
    signal.throwIfAborted();
    if (response.status === 401) { redirectLogin(); return; }
    if (response.status === 200) {
        const result = await readSuccess(response);
        signal.throwIfAborted();
        if (!validLedger(result) || !same(result.ledgerId, state.pending.ledgerId)) throw new Error();
        complete();
        return;
    }
    if (response.status !== 404) { unknown(waitNotice(response)); return; }
    const type = await readProblem(response, 404);
    signal.throwIfAborted();
    if (type !== problemBase + "not_found") throw new Error();
    if (!state.token) { finish("家計簿に参加できませんでした。", false); return; }
    if (!await identify(signal)) return;
    signal.throwIfAborted();
    await acceptRequest(signal, true);
}
async function run(action, working) {
    if (busy || !state || !visit || visit.signal.aborted) return;
    const signal = visit.signal;
    busy = true;
    if (action === initialRead) display(working);
    else el("message").textContent = working;
    for (const id of actions) el(id).disabled = true;
    try { await action(signal); }
    catch (error) {
        if (signal.aborted || !state) return;
        if (error.status === 401) redirectLogin();
        else if (state.pending) unknown(error.notice);
        else {
            viewer = preview = null;
            display(error.notice || "確認できませんでした。通信状態を確認して再試行してください。", "preview", "back");
        }
    } finally {
        if (!signal.aborted) {
            busy = false;
            for (const id of actions) el(id).disabled = false;
        }
    }
}

function release() {
    visit?.abort();
    visit = null;
    busy = false;
    state = viewer = preview = null;
    for (const id of actions) el(id).disabled = false;
    display("招待を確認しています…");
}

function initialize() {
    release();
    visit = new AbortController();
    const hash = location.hash;
    try {
        if (hash) {
            // 新しいリンクは旧結果不明より優先する。秘密は保存・通信より前に表示URLから除去する。
            history.replaceState(null, "", "/ledger-invitation");
            if (!/^#token=[A-Za-z0-9_-]{43}$/.test(hash)) { finish(unavailableMessages.invitation_invalid, false); return; }
            if (!store({ token: hash.slice(7) })) return;
        } else {
            const stored = sessionStorage.getItem(key);
            state = stored ? JSON.parse(stored) : null;
            if (!state) { display(unavailableMessages.invitation_invalid); return; }
            if (typeof state !== "object" || Array.isArray(state) ||
                (state.token === undefined ? !state.pending : typeof state.token !== "string" || !tokenFormat.test(state.token)) ||
                state.pending !== undefined && (!validUuid(state.pending?.accountId) || !validUuid(state.pending?.ledgerId))) {
                stopStorage();
                return;
            }
        }
    } catch { stopStorage(); return; }
    return run(initialRead, "招待を確認しています…");
}

for (const [id, action, working] of [
    ["preview", initialRead, "招待を確認しています…"],
    ["accept", accept, "参加処理中…"], ["check", membership, "参加処理中…"]
]) {
    el(id).addEventListener("click", () => {
        if (!el(id).hidden) return run(action, working);
    });
}
el("back").addEventListener("click", () => {
    if (busy || el("back").hidden) return;
    if (!clearStorage()) { stopStorage(); return; }
    release();
    location.assign("/auth/login");
});
const documentSignal = window.AuthPasskeys.pageLifetime(release, initialize);
// 同じ文書で別の招待URLへ移動した場合も、古い通信は新しい状態を書き換えない。
window.addEventListener("hashchange", () => { if (!documentSignal().aborted && location.hash) return initialize(); });
initialize();
})();
