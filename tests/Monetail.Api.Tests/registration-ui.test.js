"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const vm = require("node:vm");
const fs = require("node:fs");
const path = require("node:path");
const { PublicKeyCredential, assertionCredential } = require("./webauthn-fixture.js");
const pages = path.resolve(__dirname, "../../src/Monetail.Authentication/Pages");
const token = "S".repeat(43); // 実際の招待情報を使わない。

// 製品スクリプトをそのまま実行し、DOM・WebAuthn・HTTPの境界だけを置き換える。
function browser({ mode = "invitation", hash = "#token=" + token, search = "", cancel = false, fail = "", invalid = false, globalAdmin = false, accountManagementPage = true, identityResponse, loginIdentityResponses = [], invitationReturn = false, waitFor } = {}) {
    const elements = new Map();
    function element(id) {
        if (!elements.has(id)) elements.set(id, { hidden: ["enrollment-form", "login", "retry", "enrollment-account-settings"].includes(id), disabled: false,
            value: " 名前 ", textContent: "", listeners: {}, dataset: {}, focus() {}, replaceChildren() {}, append() {},
            addEventListener(event, action) { this.listeners[event] = action; } });
        return elements.get(id);
    }
    element("passkeys").dataset.maximumPasskeys = "20";
    const calls = [];
    const transitions = [];
    const sequence = [];
    let createCount = 0, getCount = 0, didFail = false, loggedIn = false;
    const pathname = mode === "recovery" ? "/auth/recover" : mode === "public" ? "/auth/register" : "/auth/enroll";
    const location = { origin: "https://monetail.example.test", pathname,
        hash, search, assign(value) { transitions.push(value); } };
    const window = { isSecureContext: true, PublicKeyCredential,
        addEventListener(name, action) { this[name] = action; } };
    Object.defineProperty(window, "localStorage", { get() { throw new Error("persistent storage forbidden"); } });
    Object.defineProperty(window, "sessionStorage", { get() { throw new Error("persistent storage forbidden"); } });
    const document = {
        body: { dataset: { registration: mode } },
        getElementById(id) {
            if (id === "account-management" && !accountManagementPage) return null;
            if (mode === "recovery" && (id === "display-name" || id === "name-error")) return null;
            return element(id);
        },
        querySelectorAll: () => [],
        createElement: () => element("item")
    };
    Object.defineProperty(document, "cookie", { get() { throw new Error("cookie access forbidden"); }, set() { throw new Error("cookie access forbidden"); } });
    const credential = { toJSON: () => ({ id: "AQID", rawId: "AQID", type: "public-key", authenticatorAttachment: "platform",
        response: { clientDataJSON: "AQID", attestationObject: "AQID", transports: ["internal"] }, clientExtensionResults: {} }) };
    const context = vm.createContext({ window, document, location, history: { replaceState(state, unused, url) {
        assert.equal(state, null);
        assert.ok(!url.includes(token));
        sequence.push("history");
        location.hash = "";
    } }, navigator: { credentials: {
        async create({ publicKey }) {
            createCount++;
            assert.deepEqual([...new Uint8Array(publicKey.challenge)], [1, 2, 3]);
            assert.deepEqual([...new Uint8Array(publicKey.user.id)], [1, 2, 3]);
            assert.deepEqual([...new Uint8Array(publicKey.excludeCredentials[0].id)], [251, 255]);
            if (cancel) throw { name: "NotAllowedError" };
            return credential;
        },
        async get({ publicKey }) {
            assert.deepEqual([...new Uint8Array(publicKey.challenge)], [1, 2, 3]);
            getCount++;
            return assertionCredential();
        }
    } }, URL, URLSearchParams, Uint8Array, atob, btoa, Intl,
    AbortController,
    async fetch(url, options) {
        sequence.push("fetch");
        calls.push({ url, ...options, body: options?.body ? JSON.parse(options.body) : undefined });
        assert.ok(!url.includes(token));
        const deferred = waitFor?.(url, options.signal);
        if (deferred) await deferred;
        if (url === "/auth/csrf") return response(200, { token: "synthetic-csrf" });
        if (url === "/auth/me" && loggedIn && loginIdentityResponses.length)
            return response(...loginIdentityResponses.shift());
        if (url === "/auth/me" && identityResponse) return response(...identityResponse);
        if (url === "/auth/me") return response(loggedIn ? 200 : 401, { authUserId: "11111111-1111-4111-8111-111111111111", isGlobalAdmin: globalAdmin, displayName: "名前", expiresAtUtc: "2030-01-01T00:00:00Z", verifiedAtUtc: "2026-01-01T00:00:00Z" });
        if (url === "/auth/passkeys") return response(200, [{ id: "AQID", name: "パスキー", createdAtUtc: "2026-01-01T00:00:00Z" }]);
        if (invalid && url.includes("/options")) return response(400, {});
        if (!didFail && fail && url.endsWith(fail)) { didFail = true; throw new TypeError("synthetic network failure"); }
        if (url === "/auth/login/options") return response(200, { challenge: "AQID", allowCredentials: [] });
        if (url.endsWith("/options")) return response(200, { challenge: "AQID", user: { id: "AQID" }, excludeCredentials: [{ id: "-_8", type: "public-key" }] });
        if (url === "/auth/login/verify") loggedIn = true;
        if (url === "/auth/logout") loggedIn = false;
        if (url.endsWith("/verify") || url === "/auth/logout") return response(204);
        throw new Error("unexpected request: " + url);
    } });
    function response(status, body) {
        return { status, ok: status >= 200 && status < 300, json: async () => {
            if (status === 204) throw new SyntaxError("no JSON body on 204");
            return body;
        } };
    }
    const run = file => {
        const source = fs.readFileSync(path.join(pages, file), "utf8");
        vm.runInContext(invitationReturn ? source.replace("/* additional-return-path */ null", '"/ledger-invitation"') : source,
            context, { filename: file });
    };
    run("Enrollment.js");
    assert.equal(location.hash, "");
    assert.equal(calls.length, 0); // 開封では送信・消費しない。
    run("PasskeyClient.js");
    window.DOMContentLoaded();
    return { elements, calls, sequence, transitions, run, window,
        pagehide: () => window.pagehide({ persisted: true }),
        pageshow: persisted => window.pageshow({ persisted }),
        setIdentity(response) { identityResponse = response; },
        submit: () => element("enrollment-form").listeners.submit({ preventDefault() {} }),
        login: () => element("login").listeners.click(),
        element, createCount: () => createCount, getCount: () => getCount };
}

test("招待はフラグメント除去後にPOST本文だけで渡し、成功後も明示操作まで認証しない", async () => {
    const page = browser();
    await page.submit();
    assert.equal(page.sequence[0], "history");
    const options = page.calls.find(c => c.url === "/auth/enrollment/options");
    assert.deepEqual(options.body, { token, displayName: "名前" });
    assert.equal(options.headers["X-CSRF-TOKEN"], "synthetic-csrf");
    assert.deepEqual(page.calls.find(c => c.url === "/auth/enrollment/verify").body, { credential: {
        id: "AQID", rawId: "AQID", type: "public-key", authenticatorAttachment: "platform",
        response: { clientDataJSON: "AQID", attestationObject: "AQID", transports: ["internal"] },
        clientExtensionResults: {}
    } });
    assert.equal(page.element("enrollment-form").hidden, true);
    assert.equal(page.element("login").hidden, false);
    assert.equal(page.getCount(), 0);
    await page.login();
    assert.equal(page.getCount(), 1);
    const loginVerify = page.calls.find(c => c.url === "/auth/login/verify");
    assert.deepEqual(loginVerify.body, { credential: assertionCredential().toJSON() });
    assert.deepEqual(page.transitions, ["/auth/login"]);
});

test("緊急復旧は表示名の要素も送信項目もなく、明示操作までログインしない", async () => {
    const page = browser({ mode: "recovery" });
    await page.submit();
    assert.equal(page.sequence[0], "history");
    assert.deepEqual(page.calls.find(c => c.url === "/auth/enrollment/options").body, { token });
    assert.ok(page.calls.some(c => c.url === "/auth/enrollment/verify"));
    assert.equal(page.element("enrollment-form").hidden, true);
    assert.equal(page.element("login").hidden, false);
    assert.equal(page.getCount(), 0);
});

test("公開登録はDEC-112を使用し、招待トークンを送らない", async () => {
    const page = browser({ mode: "public" });
    await page.submit();
    const options = page.calls.find(c => c.url.endsWith("/options"));
    assert.equal(options.url, "/auth/self-registration/options");
    assert.deepEqual(options.body, { displayName: "名前" });
});

test("キャンセルで表示名を失わず、同じリンクから再試行できる", async () => {
    const page = browser({ cancel: true });
    await page.submit();
    await page.submit();
    assert.equal(page.element("display-name").value, " 名前 ");
    assert.equal(page.element("enrollment-form").hidden, false);
    assert.equal(page.element("register").disabled, false);
    assert.equal(page.createCount(), 2);
    assert.equal(page.calls.filter(c => c.url.endsWith("/verify")).length, 0);
    assert.ok(page.calls.filter(c => c.url.endsWith("/options")).every(c => c.body.token === token));
});

test("標準JSON変換がないブラウザーでは鍵を作成せず、登録完了要求も送らない", async () => {
    const page = browser();
    page.window.PublicKeyCredential = {};
    await page.submit();
    assert.equal(page.createCount(), 0);
    assert.equal(page.calls.some(c => c.url.endsWith("/verify")), false);
    assert.equal(page.element("display-name").value, " 名前 ");
    assert.equal(page.element("register").disabled, false);
});

test("登録完了要求の前の通信失敗は入力を保持して再試行できる", async () => {
    const page = browser({ fail: "/options" });
    await page.submit();
    assert.equal(page.element("display-name").value, " 名前 ");
    assert.equal(page.element("enrollment-form").hidden, false);
    await page.submit();
    assert.equal(page.element("enrollment-form").hidden, true);
    assert.ok(page.calls.filter(c => c.url.endsWith("/options")).every(c => c.body.token === token));
});

for (const hash of ["", "#token=invalid", "#token=" + token + "&other=value"]) test(`不正・欠落リンクは秘密を表示せず通信しない:${hash.length}`, () => {
    const page = browser({ hash });
    assert.equal(page.element("enrollment-form").hidden, true);
    assert.equal(page.calls.length, 0);
    assert.ok(!page.element("message").textContent.includes(token));
});

test("期限切れ・取消・使用済みの共通エラーを画面内に表示する", async () => {
    const page = browser({ invalid: true });
    await page.submit();
    assert.equal(page.element("enrollment-form").hidden, true);
    assert.equal(page.element("login").hidden, false);
    assert.ok(page.element("message").textContent.includes("発行者"));
});

test("入力不備は欄の近くへ表示し、APIへ送らない", async () => {
    const page = browser();
    page.element("display-name").value = " ";
    await page.submit();
    assert.equal(page.calls.length, 0);
    assert.ok(page.element("name-error").textContent.includes("100文字"));
});

test("登録後ログインは同じOriginのOAuth認可要求へだけ戻る", async () => {
    const page = browser({ search: "?returnUrl=" + encodeURIComponent("/connect/authorize?request_uri=synthetic") });
    await page.submit();
    await page.login();
    assert.deepEqual(page.transitions, ["https://monetail.example.test/connect/authorize?request_uri=synthetic"]);
});

for (const target of ["https://wrong.example.test/connect/authorize", "/auth/logout", "/connect/authorize#secret"]) test(`外部・任意経路へ転送しない:${target}`, async () => {
    const page = browser({ search: "?returnUrl=" + encodeURIComponent(target) });
    await page.submit();
    await page.login();
    assert.deepEqual(page.transitions, ["/auth/login"]);
});

test("通常のログイン画面も共通WebAuthn処理で認証できる", async () => {
    const page = browser({ mode: "public", hash: "" });
    page.run("Login.js");
    await new Promise(setImmediate);
    await page.element("login").listeners.click();
    assert.equal(page.getCount(), 1);
    assert.ok(page.calls.some(c => c.url === "/auth/login/verify"));
});

// 共通CIの同じNode実行で、管理画面の製品スクリプトも検証する。
require("./admin-accounts-ui.cases.js");

for (const globalAdmin of [false, true]) test(`ログイン後の管理入口は全体Adminだけに表示:${globalAdmin}`, async () => {
    const page = browser({ mode: "public", hash: "", globalAdmin });
    page.run("Login.js");
    await new Promise(setImmediate);
    await page.element("login").listeners.click();
    assert.equal(page.element("account-management").hidden, !globalAdmin);
    await page.element("logout").listeners.click();
    const logout = page.calls.find(call => call.url === "/auth/logout");
    assert.equal(logout.body, undefined);
    assert.equal(logout.headers["Content-Type"], undefined);
    assert.equal(logout.headers["X-CSRF-TOKEN"], "synthetic-csrf");
    assert.equal(page.element("account-management").hidden, true);
});

test("管理リンクのない標準ログイン画面でも全体管理者がログイン・ログアウトできる", async () => {
    const page = browser({ mode: "public", hash: "", globalAdmin: true, accountManagementPage: false });
    page.run("Login.js");
    await new Promise(setImmediate);
    await page.element("login").listeners.click();
    assert.equal(page.element("logout").hidden, false);
    await page.element("logout").listeners.click();
    assert.equal(page.element("login").hidden, false);
    assert.ok(page.calls.some(call => call.url === "/auth/logout"));
});

require("./ledger-invitation-ui.cases.js");

require("./passkey-management-ui.cases.js");

const validIdentity = { authUserId: "11111111-1111-4111-8111-111111111111", displayName: "本人", isGlobalAdmin: false,
    expiresAtUtc: "2030-01-01T00:00:00Z", verifiedAtUtc: "2026-01-01T00:00:00.1234567+00:00" };
for (const [label, status, fields] of [
    ["異常な2xx", 202, {}], ["不正な認証ID", 200, { authUserId: "invalid" }],
    ["期限欠落", 200, { expiresAtUtc: undefined }], ["nullの期限", 200, { expiresAtUtc: null }],
    ["存在しない暦日", 200, { expiresAtUtc: "2030-02-30T00:00:00Z" }], ["UTC以外", 200, { verifiedAtUtc: "2026-01-01T09:00:00+09:00" }]
]) test(`本人情報を採用しない ${label}`, async () => {
    const page = browser({ identityResponse: [status, { ...validIdentity, ...fields }] });
    await assert.rejects(page.window.AuthPasskeys.readCurrentAccount());
});

test("登録完了応答を失った後は同じ画面で再登録しない", async () => {
    const page = browser({ fail: "/verify" });
    await page.submit();
    assert.equal(page.element("enrollment-form").hidden, true);
    assert.equal(page.element("login").hidden, false);
    await page.submit();
    assert.equal(page.calls.filter(c => c.url === "/auth/enrollment/options").length, 1);
});


test("本人情報はZと小数秒付きのUTCオフセットを採用する", async () => {
    const page = browser({ identityResponse: [200, validIdentity] });
    assert.deepEqual(await page.window.AuthPasskeys.readCurrentAccount(), validIdentity);
});

for (const destination of ["/connect/authorize?client_id=desktop", "/ledger-invitation"]) test(
    `ログイン後の本人情報の明示再試行で許可済み経路へ戻る:${destination}`, async () => {
        const page = browser({ mode: "public", hash: "", search: "?returnUrl=" + encodeURIComponent(destination),
            invitationReturn: true, loginIdentityResponses: [[503], [200, validIdentity]] });
        page.run("Login.js");
        await new Promise(setImmediate);
        await page.login();
        assert.deepEqual(page.transitions, []);
        assert.equal(page.element("retry").hidden, false);
        const before = page.calls.length;
        await page.element("retry").listeners.click();
        assert.deepEqual(page.calls.slice(before).map(c => c.url), ["/auth/me"]);
        assert.deepEqual(page.transitions, ["https://monetail.example.test" + destination]);
    });

for (const [resultUnknown, retryStatus] of [[false, 200], [true, 200], [true, 401]]) test(
    `登録からのログイン後は本人情報だけを再試行する:${resultUnknown}/${retryStatus}`, async () => {
        const destination = "/connect/authorize?client_id=desktop";
        const page = browser({ fail: resultUnknown ? "/verify" : "", search: "?returnUrl=" + encodeURIComponent(destination),
            loginIdentityResponses: [[503], [503], [retryStatus, validIdentity]] });
        await page.submit();
        const registrationNotice = page.element("message").textContent;
        await page.login();
        assert.equal(page.element("login").hidden, true);
        assert.equal(page.element("retry").hidden, false);
        const before = page.calls.length;
        await page.submit();
        await page.login();
        await page.element("retry").listeners.click();
        assert.equal(page.element("retry").hidden, false);
        assert.deepEqual(page.transitions, []);
        await page.element("retry").listeners.click();
        assert.deepEqual(page.calls.slice(before).map(c => c.url), ["/auth/me", "/auth/me"]);
        assert.equal(page.element("enrollment-form").hidden, true);
        if (retryStatus === 200) {
            assert.deepEqual(page.transitions, ["https://monetail.example.test" + destination]);
        } else {
            assert.equal(page.element("login").hidden, false);
            assert.equal(page.element("retry").hidden, true);
            assert.equal(page.element("message").textContent, registrationNotice);
        }
    });

test("ログイン画面の初回確認に失敗しても、本人情報の再取得だけで許可済み経路へ戻る", async () => {
    const destination = "/connect/authorize?client_id=desktop";
    const identityResponse = [503];
    const page = browser({ mode: "public", hash: "", search: "?returnUrl=" + encodeURIComponent(destination), identityResponse });
    page.run("Login.js");
    await new Promise(setImmediate);
    assert.equal(page.element("retry").hidden, false);
    identityResponse.splice(0, 1, 200, validIdentity);
    await page.element("retry").listeners.click();
    assert.deepEqual(page.calls.map(c => c.url), ["/auth/me", "/auth/me"]);
    assert.deepEqual(page.transitions, ["https://monetail.example.test" + destination]);
});

test("キャッシュ復帰は完了要求をまだ送っていない招待の入力とトークンを保持する", async () => {
    let ready, release, staleSignal;
    const entered = new Promise(resolve => { ready = resolve; });
    const wait = new Promise(resolve => { release = resolve; });
    const page = browser({ waitFor(url, signal) {
        if (url !== "/auth/enrollment/options" || staleSignal) return;
        staleSignal = signal;
        ready();
        return wait;
    } });
    const old = page.submit();
    await entered;
    page.pagehide();
    assert.ok(staleSignal.aborted);
    await page.pageshow(false);
    assert.equal(page.calls.some(c => c.url === "/auth/me"), false);
    await page.pageshow(true);
    assert.equal(page.element("enrollment-form").hidden, false);
    assert.equal(page.element("display-name").value, " 名前 ");
    assert.equal(page.createCount(), 0);
    release();
    await old;
    assert.equal(page.createCount(), 0);
    assert.equal(page.calls.some(c => c.url.endsWith("/verify")), false);
    await page.submit();
    assert.equal(page.calls.filter(c => c.url.endsWith("/options")).at(-1).body.token, token);
    assert.equal(page.calls.filter(c => c.url.endsWith("/verify")).length, 1);
});

test("完了要求の送信後に戻ると旧成功を採用せず、状態確認だけを再試行する", async () => {
    let ready, release;
    const entered = new Promise(resolve => { ready = resolve; });
    const wait = new Promise(resolve => { release = resolve; });
    const page = browser({ identityResponse: [503], waitFor(url) {
        if (url === "/auth/enrollment/verify") {
            ready();
            return wait;
        }
    } });
    const old = page.submit();
    await entered;
    page.pagehide();
    await page.pageshow(true);
    assert.equal(page.element("enrollment-form").hidden, true);
    assert.equal(page.element("login").hidden, true);
    assert.equal(page.element("retry").hidden, false);
    assert.match(page.element("message").textContent, /登録結果を確認できません/);
    release();
    await old;
    assert.notEqual(page.element("heading").textContent, "登録完了");
    page.setIdentity([401]);
    await page.element("retry").listeners.click();
    assert.equal(page.element("retry").hidden, true);
    assert.equal(page.element("login").hidden, false);
    await page.submit();
    assert.deepEqual(page.calls.slice(-3).map(c => c.url), ["/auth/enrollment/verify", "/auth/me", "/auth/me"]);
});

test("完了を確認済みのキャッシュ復帰で有効な本人がいれば通常遷移、未ログインなら登録を再開しない", async () => {
    const page = browser();
    await page.submit();
    page.pagehide();
    await page.pageshow(true);
    assert.equal(page.element("heading").textContent, "登録完了");
    assert.equal(page.element("login").hidden, false);
    page.setIdentity([200, { authUserId: "22222222-2222-4222-8222-222222222222", displayName: "別の本人",
        isGlobalAdmin: false, expiresAtUtc: "2030-01-01T00:00:00Z", verifiedAtUtc: "2026-01-01T00:00:00Z" }]);
    page.pagehide();
    await page.pageshow(true);
    assert.deepEqual(page.transitions, ["/auth/login"]);
    assert.equal(page.element("enrollment-form").hidden, true);
    assert.equal(page.calls.filter(c => c.url.endsWith("/verify")).length, 1);
});

test("完了要求のCSRF取得中は未送信で、復帰後にログイン済みなら登録を止める", async () => {
    let csrfCount = 0, ready, release;
    const entered = new Promise(resolve => { ready = resolve; });
    const wait = new Promise(resolve => { release = resolve; });
    const page = browser({ mode: "public", identityResponse: [200, {
        authUserId: "22222222-2222-4222-8222-222222222222", displayName: "別の本人",
        isGlobalAdmin: false, expiresAtUtc: "2030-01-01T00:00:00Z", verifiedAtUtc: "2026-01-01T00:00:00Z" }],
    waitFor(url) {
        if (url === "/auth/csrf" && ++csrfCount === 2) {
            ready();
            return wait;
        }
    } });
    const old = page.submit();
    await entered;
    page.pagehide();
    await page.pageshow(true);
    assert.equal(page.element("enrollment-account-settings").hidden, false);
    assert.equal(page.element("enrollment-form").hidden, true);
    assert.doesNotMatch(page.element("message").textContent, /結果を確認できません/);
    release();
    await old;
    assert.equal(page.calls.some(c => c.url.endsWith("/verify")), false);
});

test("招待エラーで終了した登録はキャッシュ復帰でも再開しない", async () => {
    const page = browser({ invalid: true });
    await page.submit();
    assert.equal(page.element("enrollment-form").hidden, true);
    assert.match(page.element("message").textContent, /この招待リンクでは登録できません/);
    page.pagehide();
    await page.pageshow(true);
    assert.equal(page.element("enrollment-form").hidden, true);
    assert.equal(page.element("login").hidden, false);
    assert.match(page.element("message").textContent, /この招待リンクでは登録できません/);
    await page.submit();
    assert.equal(page.calls.filter(c => c.url === "/auth/enrollment/options").length, 1);
});
