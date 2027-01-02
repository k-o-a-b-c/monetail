"use strict";
(() => {
// 戻り先は同じOriginの認可経路と、ホストが指定した固定パスに限定する。
const additionalReturnPath = /* additional-return-path */ null;
function authorizationTarget() {
    const value = new URLSearchParams(location.search).get("returnUrl");
    if (!value) return null;
    try {
        const target = new URL(value, location.origin);
        return target.origin === location.origin && (target.pathname === "/connect/authorize" || target.pathname === additionalReturnPath && !target.search) &&
            !target.username && !target.password && !target.hash ? target.href : null;
    } catch { return null; }
}
function continueAuthorization() {
    const target = authorizationTarget();
    if (!target) return false;
    location.assign(target);
    return true;
}

// 復帰時に旧通信・WebAuthnの続きを新しい表示や操作に引き継がない。
function pageLifetime(hide, restore) {
    let lifetime = new AbortController();
    window.addEventListener("pagehide", () => {
        lifetime.abort();
        hide();
    });
    window.addEventListener("pageshow", event => {
        if (!event.persisted) return;
        lifetime = new AbortController();
        return restore();
    });
    return () => lifetime.signal;
}

function normalizeSavedText(value) {
    return value.replace(/[\r\n\v\f\u0085\u2028\u2029]/g, "").replace(/^\p{White_Space}+|\p{White_Space}+$/gu, "");
}

// 匿名・ログイン後の本人に対応するCSRFトークンを、その操作直前に取得する。
async function sendWithCsrf(path, body, method = "POST", idempotencyKey, { signal, beforeSend, readSuccess, sendRequest = fetch, expectedAuthUserId } = {}) {
    signal?.throwIfAborted();
    let token;
    try {
        const response = await sendRequest("/auth/csrf", { credentials: "same-origin", cache: "no-store", signal });
        const data = response.status === 200
            ? await (readSuccess ? readSuccess(response) : response.json()).catch(() => null)
            : null;
        token = data?.token;
        if (typeof token !== "string" || !token || expectedAuthUserId !== undefined && !isAuthUserId(data.authUserId))
            throw Object.assign(new Error("認証処理を利用できません。時間をおいてやり直してください。"),
                readSuccess && response.status === 401 ? { status: 401 } :
                readSuccess && [403, 404].includes(response.status) ? { responseStatus: response.status } : {});
        // このトークンを発行した本人だけを照合する。送信後の照合はサーバーの標準検証が担う。
        if (expectedAuthUserId !== undefined && expectedAuthUserId !== data.authUserId)
            throw Object.assign(new Error("ログイン中のアカウントが変わりました。"), { accountChanged: true });
    } catch (error) {
        signal?.throwIfAborted();
        if (expectedAuthUserId !== undefined && !error.accountChanged) error.accountUnconfirmed = true;
        throw error;
    }
    const headers = { "X-CSRF-TOKEN": token };
    if (idempotencyKey !== undefined) headers["Idempotency-Key"] = `"${idempotencyKey}"`;
    const request = { method, credentials: "same-origin", cache: "no-store", headers, signal };
    if (body !== undefined) {
        headers["Content-Type"] = "application/json";
        request.body = JSON.stringify(body);
    }
    signal?.throwIfAborted();
    beforeSend?.();
    try { return await sendRequest(path, request); }
    catch (error) {
        // 業務応答の本文が壊れていても、受信した拒否状態を本人・権限の再確認に利用できるようにする。
        if (readSuccess && error?.outcomeUnknown && [401, 403, 404].includes(error.responseStatus)) throw error;
        throw Object.assign(new Error("通信を完了できませんでした。"), { outcomeUnknown: true });
    }
}

async function confirmedStoreFailure(response) {
    const mediaType = response.headers?.get("Content-Type")?.split(";", 1)[0].trim().toLowerCase();
    if (mediaType === "application/problem+json") {
        const problem = await response.json().catch(() => null);
        return problem?.type === "about:blank" && problem.status === 503 && typeof problem.title === "string" && !!problem.title;
    }
    return isEmptyStoreFailure(response);
}

// 受付前の認証ストア障害は、本文なしだけでなく実際の共通HTTP境界のヘッダーで識別する。
async function isEmptyStoreFailure(response) {
    return response.status === 503 && !response.headers?.get("Content-Type") && response.headers?.get("Cache-Control") === "no-store" &&
        response.headers.get("Referrer-Policy") === "no-referrer" &&
        response.headers.get("Permissions-Policy") === "publickey-credentials-create=(self), publickey-credentials-get=(self)" &&
        await response.text().then(body => body === "", () => false);
}

async function rejectedInputField(response, field) {
    const mediaType = response.headers?.get("Content-Type")?.split(";", 1)[0].trim().toLowerCase();
    if (mediaType !== "application/problem+json") return false;
    const problem = await response.json().catch(() => null);
    const messages = problem?.errors?.[field];
    return problem?.type === "about:blank" && problem.status === 400 && typeof problem.title === "string" &&
        Array.isArray(messages) && messages.every(message => typeof message === "string") && messages.some(Boolean);
}

async function send(path, body, method = "POST", { idempotencyKey, readSuccess, successStatus, signal, beforeSend, inputField } = {}) {
    const response = await sendWithCsrf(path, body, method, idempotencyKey, { signal, beforeSend });
    signal?.throwIfAborted();
    if (!response.ok) {
        const status = response.status;
        const signedOutRequired = status === 409 && /^(?:\/auth\/(?:login|enrollment|self-registration)\/)/.test(path);
        const retryAfter = status === 429 ? response.headers?.get("Retry-After") : null;
        const seconds = /^\d+$/.test(retryAfter ?? "") ? Number(retryAfter) : NaN;
        const retryAfterSeconds = Number.isSafeInteger(seconds) ? seconds : undefined;
        const wait = retryAfterSeconds === undefined ? "時間をおいて" : `${retryAfterSeconds}秒以上おいて`;
        const detail = status === 429 ? `操作が続いています。${wait}やり直してください。`
            : status === 409 && method === "DELETE" && path.startsWith("/auth/passkeys/") ? "最後のパスキーは削除できません。"
            : signedOutRequired ? "既にログインしています。ログアウトしてからやり直してください。"
            : "操作を完了できませんでした。もう一度お試しください。";
        const targetOperation = path.startsWith("/admin/accounts/") || path.startsWith("/auth/passkeys/") && method !== "POST";
        const definite = [400, 401, 403, 413, 415, 429].includes(status) ||
            status === 404 && targetOperation ||
            status === 409 && (targetOperation || signedOutRequired || path === "/auth/passkeys/verify") ||
            status === 422 && path === "/admin/accounts" ||
            status === 503 && await confirmedStoreFailure(response);
        const fieldRejected = status === 400 && inputField !== undefined && await rejectedInputField(response, inputField);
        throw Object.assign(new Error(detail), { status, outcomeUnknown: !definite, fieldRejected, retryAfterSeconds });
    }
    try {
        if (successStatus !== undefined && response.status !== successStatus) throw new Error();
        if (readSuccess) return await readSuccess(response);
        return response.status === 204 ? null : await response.json();
    } catch {
        throw Object.assign(new Error("応答を確認できませんでした。"), { outcomeUnknown: true });
    }
}

function isUtcDateTime(value) {
    if (typeof value !== "string" || !/^(?!0000)\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|\+00:00)$/.test(value))
        return false;
    const date = new Date(value);
    return Number.isFinite(date.getTime()) && date.toISOString().slice(0, 19) === value.slice(0, 19);
}

function isCanonicalBase64Url(value, minimumBytes, maximumBytes = minimumBytes) {
    if (typeof value !== "string" || !/^[A-Za-z0-9_-]+$/.test(value)) return false;
    try {
        const bytes = atob(value.replaceAll("-", "+").replaceAll("_", "/"));
        if (bytes.length < minimumBytes || bytes.length > maximumBytes) return false;
        return btoa(bytes).replaceAll("+", "-").replaceAll("/", "_").replace(/=+$/, "") === value;
    } catch {
        return false;
    }
}

function isAuthUserId(value) {
    return typeof value === "string" && /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/.test(value);
}

async function readCurrentAccount(signal, readSuccess, sendRequest = fetch) {
    signal?.throwIfAborted();
    const response = await sendRequest("/auth/me", { credentials: "same-origin", cache: "no-store", signal });
    const failure = new Error("ログイン状態を確認できません。時間をおいてやり直してください。");
    if (response.status !== 200) throw Object.assign(failure, { status: response.status });

    const account = await (readSuccess ? readSuccess(response) : response.json()).catch(() => { throw failure; });
    if (!isAuthUserId(account?.authUserId) ||
        typeof account.displayName !== "string" || !account.displayName.trim() ||
        typeof account.isGlobalAdmin !== "boolean" || !isUtcDateTime(account.expiresAtUtc) || !isUtcDateTime(account.verifiedAtUtc))
        throw failure;
    return account;
}

function needsRecentVerification(account) {
    const verified = Date.parse(account.verifiedAtUtc), now = Date.now();
    return Number.isFinite(verified) && (verified > now || now - verified >= 300000);
}

// 403の本文に依存せず、現在の本人・権限を読み取り専用で確認する。
async function explainForbidden(accountId, { admin = false, recent = false, signal } = {}) {
    let account;
    try { account = await readCurrentAccount(signal); }
    catch (error) {
        return error.status === 401
            ? { reason: "signedOut", message: "ログインが失効しました。同じアカウントでログインし直してください。" }
            : { reason: "unavailable", message: "現在の認証状態を取得できません。時間をおいてやり直してください。" };
    }
    if (account.authUserId !== accountId)
        return { reason: "differentAccount", message: "ログイン中のアカウントが変わったため、操作を中止しました。" };
    if (admin && !account.isGlobalAdmin)
        return { reason: "permission", message: "全体管理者の権限がありません。" };
    if (recent && needsRecentVerification(account))
        return { reason: "verification", message: "本人確認の期限が切れました。本人確認をやり直してください。" };
    return { reason: "denied", message: "現在の状態ではこの操作を行えません。" };
}

function createCredential(options, signal) {
    signal?.throwIfAborted();
    const credentialType = window.PublicKeyCredential;
    if (typeof credentialType?.parseCreationOptionsFromJSON !== "function")
        throw new Error("対応するブラウザーでパスキーを作成してください。");
    return navigator.credentials.create({ publicKey: credentialType.parseCreationOptionsFromJSON(options), signal });
}

async function authenticate(path, body, signal) {
    const credentialType = window.PublicKeyCredential;
    if (!window.isSecureContext || typeof credentialType?.parseRequestOptionsFromJSON !== "function" || !navigator.credentials)
        throw new Error("対応するブラウザーでHTTPSのログイン画面を開いてください。");
    const options = await send(`${path}/options`, body, "POST", { successStatus: 200, signal }).catch(error => {
        error.outcomeUnknown = false; // まだ完了要求を送っていない。
        throw error;
    });
    signal?.throwIfAborted();
    const credential = await navigator.credentials.get({ publicKey: credentialType.parseRequestOptionsFromJSON(options), signal });
    if (!credential) throw new Error("本人確認を中止しました。やり直してください。");
    await send(`${path}/verify`, { credential: credential.toJSON() }, "POST", { successStatus: 204, signal });
}

async function signIn(signal) {
    let timeZone = null;
    try { timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone; } catch { /* サーバーの地域へ補完する。 */ }
    await authenticate("/auth/login", { timeZone }, signal);
}

window.AuthPasskeys = Object.freeze({ pageLifetime, normalizeSavedText, send, sendWithCsrf, isEmptyStoreFailure, createCredential, authenticate, signIn, continueAuthorization, authorizationTarget, readCurrentAccount, needsRecentVerification, explainForbidden, isUtcDateTime, isAuthUserId, isCanonicalBase64Url });
})();
