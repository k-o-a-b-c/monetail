"use strict";
(() => {
const uuid = value => typeof value === "string" && /^(?:[0-9a-f]{32}|[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12})$/i.test(value);
const validUuid = value => uuid(value) && /[1-9a-f]/i.test(value);
const canonicalUuid = value => value?.toLowerCase().replace(/^([0-9a-f]{8})([0-9a-f]{4})([0-9a-f]{4})([0-9a-f]{4})([0-9a-f]{12})$/, "$1-$2-$3-$4-$5");
const same = (a, b) => validUuid(a) && validUuid(b) && canonicalUuid(a) === canonicalUuid(b);
const problemBase = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#";
// DEC-398・555。期限は実際の1要求ごとに設け、本文の読取完了まで維持する。
async function request(path, options) {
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
        if ([401, 403, 404].includes(response.status))
            throw Object.assign(new Error("応答本文を確認できませんでした。"), { responseStatus: response.status, outcomeUnknown: true });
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
// 現在のフォームでなく固定済みPUT本文の、実在する項目だけを受理する。
function hasReceiptMasterField(groups, field) {
    if (!Array.isArray(groups) || typeof field !== "string") return false;
    if (field === "paymentMethodId") return true;
    const path = /^groups\[(0|[1-9]\d*)\]\.(?:categoryId|details\[(0|[1-9]\d*)\]\.(?:expenseType|taxRate|personIds\[(0|[1-9]\d*)\]))$/.exec(field);
    if (!path) return false;
    const [, groupIndex, detailIndex, personIndex] = path;
    const group = groups[groupIndex];
    if (!group || detailIndex === undefined) return Boolean(group);
    const detail = group.details[detailIndex];
    return Boolean(detail) && (personIndex === undefined || Object.hasOwn(detail.personIds, personIndex));
}
async function readProblem(response, status, acceptsMasterField) {
    if (response.status !== status) throw new Error();
    const result = await readJson(response, "application/problem+json", status);
    if (typeof result.type !== "string" || result.status !== status ||
        typeof result.title !== "string" || typeof result.detail !== "string" ||
        ["latest", "permissions"].some(key => Object.hasOwn(result, key))) throw new Error();
    if (status === 400 && result.type === problemBase + "master_changed") {
        if (!acceptsMasterField?.(result.field)) throw new Error();
    } else if (Object.hasOwn(result, "field")) throw new Error();
    if (Object.hasOwn(result, "errors") && !(status === 400 && result.type === problemBase + "invalid_input" &&
        result.errors && typeof result.errors === "object" && !Array.isArray(result.errors) &&
        Object.entries(result.errors).length > 0 && Object.values(result.errors).every(items =>
            Array.isArray(items) && items.length > 0 && items.every(item => typeof item === "string")))) throw new Error();
    return result;
}
const problemType = async (response, status) => (await readProblem(response, status)).type;

const json = response => readJson(response, "application/json");
const account = signal => window.AuthPasskeys.readCurrentAccount(signal, json, request);
const send = (path, body, { signal, key, beforeSend, expectedAuthUserId, method = "POST" }) =>
    window.AuthPasskeys.sendWithCsrf(path, body, method, key, { signal, beforeSend, expectedAuthUserId, readSuccess: json, sendRequest: request });

async function readFailure(response, acceptsRequestConflict, acceptsRevisionConflict, acceptsMasterField) {
    const { status } = response;
    const unknown = () => Object.assign(new Error("応答を確認できませんでした。"), { responseStatus: status, outcomeUnknown: true });
    const media = response.headers.get("Content-Type")?.split(";")[0].trim().toLowerCase();
    const messages = { 400: "入力内容を確認してください。", 401: "ログインし直してください。",
        403: "この操作を行う権限を確認できません。", 404: "対象を確認できません。",
        409: "現在の状態では登録できません。", 413: "入力のサイズが上限を超えています。",
        415: "送信形式を確認できません。", 422: "同じ要求として登録できません。",
        429: "時間をおいて再試行してください。", 503: "一時的に利用できません。" };
    const expected = { invalid_input: 400, forbidden: 403, not_found: 404, store_unavailable: 503 };
    if (acceptsRequestConflict) expected.request_conflict = 422;
    if (acceptsRevisionConflict) expected.revision_conflict = 409;
    if (acceptsMasterField) expected.master_changed = 400;
    let code, problem;
    try {
        if (media === "application/problem+json") {
            problem = await readProblem(response, status, acceptsMasterField);
            const { type } = problem;
            code = type.startsWith(problemBase) ? type.slice(problemBase.length) : undefined;
            if (!code || expected[code] !== status) return unknown();
        } else if ([401, 403, 413, 415, 429].includes(status)) {
            let value;
            if (media === "application/json" || media?.endsWith("+json")) value = await json(response);
            else {
                try { value = JSON.parse(await response.text()); } catch { /* HTML・空本文等の境界拒否。 */ }
            }
            if (value && typeof value === "object" &&
                ["type", "status", "title", "detail", "code", "errors", "field", "latest", "permissions"].some(k => Object.hasOwn(value, k))) return unknown();
        } else if (!await window.AuthPasskeys.isEmptyStoreFailure(response)) return unknown();
    } catch { return unknown(); }
    const header = response.headers.get("Retry-After");
    const seconds = status === 429 && /^\d+$/.test(header ?? "") ? Number(header) : NaN;
    const retryAfter = Number.isSafeInteger(seconds) ? seconds : null;
    return Object.assign(new Error(retryAfter === null ? problem?.detail || messages[status] : retryAfter + "秒以上おいて再試行してください。"),
        { status, responseStatus: status, code, field: problem?.field, detail: problem?.detail, errors: problem?.errors, retryAfter, outcomeUnknown: false });
}
function failure(response, requestConflict = false, revisionConflict = false, receiptGroups = null) {
    return readFailure(response, requestConflict, revisionConflict,
        Array.isArray(receiptGroups) ? field => hasReceiptMasterField(receiptGroups, field) : null);
}
function transferFailure(response, method) {
    return readFailure(response, true, method !== "POST",
        method === "PUT" ? field => field === "fromPaymentMethodId" || field === "toPaymentMethodId" : null);
}
async function get(path, signal) {
    const response = await request(path, { credentials: "same-origin", cache: "no-store", signal });
    if (response.status !== 200) throw await failure(response);
    return json(response);
}
window.BusinessHttp = Object.freeze({ request, canonicalUuid, readJson, problemType, account, send, json, get, failure, transferFailure, isId: validUuid, sameId: same });
})();
