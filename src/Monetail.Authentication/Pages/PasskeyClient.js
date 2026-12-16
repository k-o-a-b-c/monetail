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

function decode(value) {
    return Uint8Array.from(atob(value.replace(/-/g, "+").replace(/_/g, "/")), char => char.charCodeAt(0));
}

// 署名などのバイト列を、POST本文用のbase64urlへ変換する。
function encode(buffer) {
    return btoa(Array.from(new Uint8Array(buffer), byte => String.fromCharCode(byte)).join(""))
        .replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

function normalizeSavedText(value) {
    return value.replace(/[\r\n\v\f\u0085\u2028\u2029]/g, "").replace(/^\p{White_Space}+|\p{White_Space}+$/gu, "");
}

// 匿名・ログイン後の本人に対応するCSRFトークンを、その操作直前に取得する。
async function send(path, body, method = "POST", { idempotencyKey, readSuccess } = {}) {
    const csrfResponse = await fetch("/auth/csrf", { credentials: "same-origin", cache: "no-store" });
    if (!csrfResponse.ok) throw new Error("認証処理を利用できません。時間をおいてやり直してください。");
    const { token } = await csrfResponse.json();
    const headers = { "X-CSRF-TOKEN": token };
    if (idempotencyKey !== undefined) headers["Idempotency-Key"] = `"${idempotencyKey}"`;
    const request = { method, credentials: "same-origin", cache: "no-store", headers };
    if (body !== undefined) {
        headers["Content-Type"] = "application/json";
        request.body = JSON.stringify(body);
    }
    const response = await fetch(path, request);
    if (!response.ok) {
        if (response.status === 429) {
            const error = new Error("操作が続いています。時間をおいてやり直してください。");
            if (idempotencyKey !== undefined) error.status = 429;
            throw error;
        }
        if (method === "DELETE" && path.startsWith("/auth/passkeys/") && response.status === 409)
            throw new Error("最後のパスキーは削除できません。");
        const signedOutRequired = response.status === 409 && /^(?:\/auth\/(?:login|enrollment|self-registration)\/)/.test(path);
        const error = new Error(signedOutRequired
            ? "既にログインしています。ログアウトしてからやり直してください。"
            : "操作を完了できませんでした。もう一度お試しください。");
        error.status = response.status;
        if (!path.startsWith("/auth/") && !path.startsWith("/admin/")) {
            try { error.code = (await response.json()).code; } catch { /* 業務APIでも本文なしの境界拒否を扱う。 */ }
        }
        throw error;
    }
    if (readSuccess) return readSuccess(response);
    return response.status === 204 ? null : response.json();
}

async function readCurrentAccount() {
    const response = await fetch("/auth/me", { credentials: "same-origin", cache: "no-store" });
    if (!response.ok) {
        const error = new Error("ログイン状態を確認できません。時間をおいてやり直してください。");
        error.status = response.status;
        throw error;
    }
    const account = await response.json();
    if (!account || typeof account.authUserId !== "string" || !account.authUserId ||
        typeof account.displayName !== "string" || !account.displayName.trim() ||
        typeof account.isGlobalAdmin !== "boolean" || typeof account.verifiedAtUtc !== "string" ||
        !Number.isFinite(Date.parse(account.verifiedAtUtc)))
        throw new Error("ログイン状態を確認できません。時間をおいてやり直してください。");
    return account;
}

function needsRecentVerification(account) {
    const verified = Date.parse(account.verifiedAtUtc), now = Date.now();
    return Number.isFinite(verified) && (verified > now || now - verified >= 300000);
}

// 403の本文に依存せず、現在の本人・権限を読み取り専用で確認する。
async function explainForbidden(accountId, { admin = false, recent = false } = {}) {
    let account;
    try { account = await readCurrentAccount(); }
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

function createCredential(options) {
    options.challenge = decode(options.challenge);
    options.user.id = decode(options.user.id);
    for (const credential of options.excludeCredentials || []) credential.id = decode(credential.id);
    return navigator.credentials.create({ publicKey: options });
}

function encodeCreationCredential(credential) {
    const response = credential.response;
    return {
        id: credential.id, rawId: encode(credential.rawId), type: credential.type,
        response: { clientDataJSON: encode(response.clientDataJSON), attestationObject: encode(response.attestationObject),
            transports: response.getTransports ? response.getTransports() : [] },
        clientExtensionResults: credential.getClientExtensionResults()
    };
}

async function authenticate(path, body) {
    if (!window.isSecureContext || !window.PublicKeyCredential || !navigator.credentials)
        throw new Error("対応するブラウザーでHTTPSのログイン画面を開いてください。");
    const options = await send(`${path}/options`, body);
    options.challenge = decode(options.challenge);
    for (const credential of options.allowCredentials || []) credential.id = decode(credential.id);
    const credential = await navigator.credentials.get({ publicKey: options });
    if (!credential) throw new Error("本人確認を中止しました。やり直してください。");
    const response = credential.response;
    await send(`${path}/verify`, { credential: {
        id: credential.id, rawId: encode(credential.rawId), type: credential.type,
        response: {
            clientDataJSON: encode(response.clientDataJSON), authenticatorData: encode(response.authenticatorData),
            signature: encode(response.signature), userHandle: response.userHandle ? encode(response.userHandle) : null
        },
        clientExtensionResults: credential.getClientExtensionResults()
    } });
}


window.AuthPasskeys = Object.freeze({ normalizeSavedText, decode, encode, send, createCredential, encodeCreationCredential, authenticate, continueAuthorization, authorizationTarget, readCurrentAccount, needsRecentVerification, explainForbidden });
})();
