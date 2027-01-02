"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const vm = require("node:vm");
const fs = require("node:fs");
const path = require("node:path");
const { PublicKeyCredential, assertionCredential } = require("./webauthn-fixture.js");
const pages = path.resolve(__dirname, "../../src/Monetail.Authentication/Pages");
const token = Buffer.alloc(32, 19).toString("base64url"); // 実際の招待情報を使わない。

// 製品スクリプトをそのまま実行し、DOM・WebAuthn・HTTPの境界だけを置き換える。
function browser({ mode = "invitation", hash = "#token=" + token, search = "", cancel = false, fail = "", globalAdmin = false,
    accountManagementPage = true, identityResponse, loginIdentityResponses = [], invitationReturn = false, waitFor, signedIn = false,
    loginPage = false } = {}) {
    const elements = new Map();
    function element(id) {
        if (!elements.has(id)) elements.set(id, { hidden: ["enrollment-form", "login", "retry", "enrollment-logout"].includes(id), disabled: false,
            value: " 名前 ", textContent: "", listeners: {}, dataset: {}, focus() {}, replaceChildren() {}, append() {},
            addEventListener(event, action) { this.listeners[event] = action; } });
        return elements.get(id);
    }
    element("passkeys").dataset.maximumPasskeys = "20";
    const calls = [];
    const transitions = [];
    const sequence = [];
    let createCount = 0, getCount = 0, didFail = false, loggedIn = signedIn;
    const pendingResponses = new Map();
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
        const pending = pendingResponses.get(url);
        if (pending?.length) {
            const reply = pending.shift();
            if (reply === "lost") throw new TypeError("synthetic lost response");
            return response(...reply);
        }
        if (url === "/auth/csrf") return response(200, { token: "synthetic-csrf" });
        if (url === "/auth/me" && loggedIn && loginIdentityResponses.length)
            return response(...loginIdentityResponses.shift());
        if (url === "/auth/me" && identityResponse) return response(...identityResponse);
        if (url === "/auth/me") return response(loggedIn ? 200 : 401, { authUserId: "11111111-1111-4111-8111-111111111111", isGlobalAdmin: globalAdmin, displayName: "名前", expiresAtUtc: "2030-01-01T00:00:00Z", verifiedAtUtc: "2026-01-01T00:00:00Z" });
        if (url === "/auth/passkeys") return response(200, [{ id: "AQID", name: "パスキー", createdAtUtc: "2026-01-01T00:00:00Z" }]);
        if (!didFail && fail && url.endsWith(fail)) { didFail = true; throw new TypeError("synthetic network failure"); }
        if (url === "/auth/login/options") return response(200, { challenge: "AQID", allowCredentials: [] });
        if (url.endsWith("/options")) return response(200, { challenge: "AQID", user: { id: "AQID" }, excludeCredentials: [{ id: "-_8", type: "public-key" }] });
        if (url === "/auth/login/verify") loggedIn = true;
        if (url === "/auth/logout") loggedIn = false;
        if (url.endsWith("/verify") || url === "/auth/logout") return response(204);
        throw new Error("unexpected request: " + url);
    } });
    function response(status, body, headers) {
        return { status, ok: status >= 200 && status < 300, headers: new Headers(headers), json: async () => {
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
    const ready = loginPage ? Promise.resolve() : window.DOMContentLoaded();
    return { elements, calls, sequence, transitions, run, window, ready,
        pagehide: () => window.pagehide({ persisted: true }),
        pageshow: persisted => window.pageshow({ persisted }),
        setIdentity(response) { identityResponse = response; },
        queue(url, ...replies) { pendingResponses.set(url, replies); },
        submit: async () => { await ready; return element("enrollment-form").listeners.submit({ preventDefault() {} }); },
        login: async () => { await ready; return element("login").listeners.click(); },
        logout: async () => { await ready; return element("enrollment-logout").listeners.click(); },
        retry: () => element("retry").listeners.click(),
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

for (const hash of ["", "#token=invalid", "#token=" + token + "&other=value", "#token=" + token.slice(0, -1) + "N"]) test(`不正・欠落リンクは秘密を表示せず通信しない:${hash.length}`, () => {
    const page = browser({ hash });
    assert.equal(page.element("enrollment-form").hidden, true);
    assert.equal(page.calls.length, 0);
    assert.equal(page.element("message").textContent, "無効な招待です。");
    assert.equal(page.element("login").hidden, true);
    assert.ok(!page.element("message").textContent.includes(token));
});

for (const endpoint of ["options", "verify"]) test(`登録の確定400は招待の利用不能と断定せず、明示再試行を待つ：${endpoint}`, async () => {
    const page = browser();
    page.queue(`/auth/enrollment/${endpoint}`, [400, { detail: "分類できないエラー" }]);
    await page.submit();
    assert.equal(page.element("enrollment-form").hidden, false);
    assert.equal(page.element("login").hidden, true);
    assert.doesNotMatch(page.element("message").textContent, /無効な招待/);
    assert.match(page.element("message").textContent, /やり直してください/);
    assert.equal(page.element("display-name").value, " 名前 ");
    const attempts = () => page.calls.filter(c => c.url === "/auth/enrollment/options");
    assert.equal(attempts().length, 1);
    await page.submit();
    assert.equal(attempts().length, 2);
    assert.ok(attempts().every(c => c.body.token === token));
    assert.equal(page.element("heading").textContent, "登録完了");
});

test("入力不備は欄の近くへ表示し、APIへ送らない", async () => {
    const page = browser();
    page.element("display-name").value = " ";
    await page.submit();
    assert.deepEqual(page.calls.map(call => call.url), ["/auth/me"]);
    assert.equal(page.element("display-name").ariaInvalid, "true");
    assert.ok(page.element("name-error").textContent.includes("100文字"));
    page.element("display-name").listeners.input();
    assert.equal(page.element("display-name").ariaInvalid, null);
    assert.equal(page.element("name-error").textContent, "");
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
    const page = browser({ loginPage: true, mode: "public", hash: "" });
    page.run("Login.js");
    await new Promise(setImmediate);
    await page.element("login").listeners.click();
    assert.equal(page.getCount(), 1);
    assert.ok(page.calls.some(c => c.url === "/auth/login/verify"));
    assert.equal(page.element("message").textContent, "ログインしました。");
});

test("ログイン中は登録リンクを隠し、429の待ち時間を示してから手動再試行を待つ", async () => {
    const pending = Promise.withResolvers();
    const started = Promise.withResolvers();
    const page = browser({ loginPage: true, mode: "public", hash: "", waitFor(url) {
        if (url === "/auth/login/options") {
            started.resolve();
            return pending.promise;
        }
    } });
    page.run("Login.js");
    await new Promise(setImmediate);
    assert.equal(page.element("registration-link").hidden, false);
    page.queue("/auth/login/options", [429, undefined, { "Retry-After": "12" }]);
    const login = page.login();
    await started.promise;
    assert.equal(page.element("registration-link").hidden, true);
    assert.match(page.element("message").textContent, /ログイン中/);
    pending.resolve();
    await login;
    assert.match(page.element("message").textContent, /12秒以上/);
    assert.equal(page.element("registration-link").hidden, false);
    assert.equal(page.calls.filter(call => call.url === "/auth/login/options").length, 1);
    assert.equal(page.getCount(), 0);
});

test("管理者のログアウト中は管理リンクを隠し、失敗後は同じ本人の権限に従って戻す", async () => {
    const pending = Promise.withResolvers();
    const started = Promise.withResolvers();
    const page = browser({ loginPage: true, hash: "", signedIn: true, globalAdmin: true, waitFor(url) {
        if (url === "/auth/logout") {
            started.resolve();
            return pending.promise;
        }
    } });
    page.run("Login.js");
    await new Promise(setImmediate);
    assert.equal(page.element("account-management").hidden, false);
    page.queue("/auth/logout", [503]);
    const logout = page.element("logout").listeners.click();
    await started.promise;
    assert.equal(page.element("account-management").hidden, true);
    pending.resolve();
    await logout;
    assert.equal(page.element("account-management").hidden, false);
    assert.equal(page.calls.filter(call => call.url === "/auth/logout").length, 1);
});

test("登録後の明示ログインでも429の待ち時間を表示し、登録をやり直さない", async () => {
    const page = browser();
    await page.submit();
    page.queue("/auth/login/options", [429, undefined, { "Retry-After": "15" }]);
    await page.login();
    assert.match(page.element("login-message").textContent, /15秒以上/);
    assert.equal(page.element("enrollment-form").hidden, true);
    assert.equal(page.calls.filter(call => call.url === "/auth/enrollment/verify").length, 1);
    assert.equal(page.calls.filter(call => call.url === "/auth/login/options").length, 1);
});

// 共通CIの同じNode実行で、管理画面の製品スクリプトも検証する。
require("./admin-accounts-ui.cases.js");

for (const globalAdmin of [false, true]) test(`ログイン後の管理入口は全体Adminだけに表示:${globalAdmin}`, async () => {
    const page = browser({ loginPage: true, mode: "public", hash: "", globalAdmin });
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
    const page = browser({ loginPage: true, mode: "public", hash: "", globalAdmin: true, accountManagementPage: false });
    page.run("Login.js");
    await new Promise(setImmediate);
    await page.element("login").listeners.click();
    assert.equal(page.element("logout").hidden, false);
    await page.element("logout").listeners.click();
    assert.equal(page.element("login").hidden, false);
    assert.ok(page.calls.some(call => call.url === "/auth/logout"));
});

require("./ledger-invitation-ui.cases.js");
require("./record-home-ui.cases.js");
require("./receipt-new-ui.cases.js");
require("./receipt-detail-ui.cases.js");
require("./receipt-form-fields.cases.js");
require("./transfer-form-fields.cases.js");
require("./transfer-editor-ui.cases.js");

require("./passkey-management-ui.cases.js");

const validIdentity = { authUserId: "11111111-1111-4111-8111-111111111111", displayName: "本人", isGlobalAdmin: false,
    expiresAtUtc: "2030-01-01T00:00:00Z", verifiedAtUtc: "2026-01-01T00:00:00.1234567+00:00" };
test("標準認証画面は応答の文字コード処理をブラウザーに任せ、解析後の本人情報を検証する", async () => {
    const json = JSON.stringify(validIdentity);
    const [beforeName, afterName] = json.split(validIdentity.displayName);
    const invalidByte = Buffer.from([0xff]);
    const source = fs.readFileSync(path.join(pages, "PasskeyClient.js"), "utf8");
    let body;
    const context = { window: {}, fetch: async () => new Response(body, { headers: { "Content-Type": "application/json" } }) };
    vm.runInNewContext(source, context);
    for (const [bytes, name] of [
        [Buffer.from("\uFEFF" + json), validIdentity.displayName],
        [Buffer.concat([Buffer.from(beforeName), invalidByte, Buffer.from(afterName)]), "\uFFFD"],
        [beforeName + "\\ud800" + afterName, "\ud800"]
    ]) {
        body = bytes;
        assert.equal((await context.window.AuthPasskeys.readCurrentAccount()).displayName, name);
    }
    const [beforeId, afterId] = json.split(validIdentity.authUserId);
    body = Buffer.concat([Buffer.from(beforeId), invalidByte, Buffer.from(afterId)]);
    await assert.rejects(context.window.AuthPasskeys.readCurrentAccount());
});

test("標準認証画面は成功JSONのContent-Typeだけで本人情報を拒否しない", async () => {
    const body = Buffer.from(JSON.stringify(validIdentity));
    const source = fs.readFileSync(path.join(pages, "PasskeyClient.js"), "utf8");
    for (const headers of [{}, { "Content-Type": "text/plain" }, { "Content-Type": "application/json; charset=Shift_JIS" }]) {
        const context = { window: {}, fetch: async () => new Response(body, { headers }) };
        vm.runInNewContext(source, context);
        assert.equal((await context.window.AuthPasskeys.readCurrentAccount()).displayName, validIdentity.displayName);
    }
});

for (const [label, status, fields] of [
    ["異常な2xx", 202, {}], ["不正な認証ID", 200, { authUserId: "invalid" }],
    ["期限欠落", 200, { expiresAtUtc: undefined }], ["nullの期限", 200, { expiresAtUtc: null }],
    ["存在しない暦日", 200, { expiresAtUtc: "2030-02-30T00:00:00Z" }], ["UTC以外", 200, { verifiedAtUtc: "2026-01-01T09:00:00+09:00" }]
]) test(`本人情報を採用しない ${label}`, async () => {
    const page = browser({ identityResponse: [status, { ...validIdentity, ...fields }] });
    await assert.rejects(page.window.AuthPasskeys.readCurrentAccount());
});

for (const mode of ["invitation", "public", "recovery"]) test(`有効なログインがある登録画面は明示ログアウト後にだけ同じ画面へ戻る：${mode}`, async () => {
    const page = browser({ mode, signedIn: true });
    await page.ready;
    assert.equal(page.element("enrollment-form").hidden, true);
    assert.equal(page.element("enrollment-logout").hidden, false);
    await page.submit();
    assert.deepEqual(page.calls.map(c => c.url), ["/auth/me"]);
    await page.logout();
    assert.deepEqual(page.calls.map(c => c.url), ["/auth/me", "/auth/me", "/auth/csrf", "/auth/logout"]);
    assert.equal(page.element("enrollment-form").hidden, false);
    assert.equal(page.element("enrollment-logout").hidden, true);
    assert.equal(page.element("display-name").value, " 名前 ");
    assert.deepEqual(page.transitions, []);
    await page.submit();
    const options = page.calls.find(c => c.url.endsWith("/options"));
    assert.deepEqual(options.body, mode === "recovery" ? { token } : mode === "public" ? { displayName: "名前" }
        : { token, displayName: "名前" });
});

for (const response of [[503], [200, {}]]) test(`本人情報を確定できなければ登録せず、明示再試行は本人情報のみ：${response[0]}`, async () => {
    const page = browser({ identityResponse: response });
    await page.ready;
    assert.equal(page.element("enrollment-form").hidden, true);
    assert.equal(page.element("retry").hidden, false);
    await page.submit();
    await page.logout();
    assert.deepEqual(page.calls.map(c => c.url), ["/auth/me"]);
    page.setIdentity([401]);
    await page.retry();
    assert.deepEqual(page.calls.map(c => c.url), ["/auth/me", "/auth/me"]);
    assert.equal(page.element("enrollment-form").hidden, false);
});

for (const [label, reply] of [["失効", [401]], ["再ログイン", [200, validIdentity]], ["不明", [503]]])
    test(`開始409は本人確認だけを行い、登録を再送しない：${label}`, async () => {
        const page = browser();
        await page.ready;
        page.queue("/auth/enrollment/options", [409]);
        page.queue("/auth/me", reply);
        await page.submit();
        assert.deepEqual(page.calls.map(c => c.url), ["/auth/me", "/auth/csrf", "/auth/enrollment/options", "/auth/me"]);
        assert.equal(page.element("display-name").value, " 名前 ");
        assert.equal(page.element("enrollment-form").hidden, reply[0] !== 401);
        assert.equal(page.element("enrollment-logout").hidden, reply[0] !== 200);
        assert.equal(page.element("retry").hidden, reply[0] !== 503);
    });

test("完了409は先の書込結果不明扱いにせず、本人情報を確認して登録を待つ", async () => {
    const page = browser();
    await page.ready;
    page.queue("/auth/enrollment/verify", [409]);
    page.queue("/auth/me", [401]);
    await page.submit();
    assert.equal(page.element("enrollment-form").hidden, false);
    assert.equal(page.element("login").hidden, true);
    assert.equal(page.calls.filter(c => c.url === "/auth/enrollment/verify").length, 1);
    assert.equal(page.calls.at(-1).url, "/auth/me");
});

for (const [label, next] of [["同じ本人", [200, validIdentity]], ["ログアウト済み", [401]],
    ["別の本人", [200, { ...validIdentity, authUserId: "22222222-2222-4222-8222-222222222222" }]], ["確認失敗", [503]]])
    test(`ログアウトの応答喪失は本人情報だけで状態を確認する：${label}`, async () => {
        const page = browser({ signedIn: true });
        await page.ready;
        page.queue("/auth/me", [200, validIdentity], next);
        page.queue("/auth/logout", "lost");
        await page.logout();
        assert.deepEqual(page.calls.map(c => c.url), ["/auth/me", "/auth/me", "/auth/csrf", "/auth/logout", "/auth/me"]);
        assert.equal(page.element("enrollment-form").hidden, next[0] !== 401);
        assert.equal(page.element("enrollment-logout").hidden, next[0] !== 200);
        assert.equal(page.element("retry").hidden, next[0] !== 503);
        if (label === "別の本人") {
            assert.equal(page.element("display-name").value, "");
            assert.match(page.element("login-message").textContent, /アカウントが変わりました/);
        }
        if (label === "確認失敗") {
            page.queue("/auth/me", [401]);
            await page.retry();
            assert.equal(page.calls.at(-1).url, "/auth/me");
            assert.equal(page.calls.filter(c => c.url === "/auth/logout").length, 1);
            assert.equal(page.element("enrollment-form").hidden, false);
        }
    });

for (const [label, next] of [
    ["別の本人", [200, { ...validIdentity, authUserId: "22222222-2222-4222-8222-222222222222" }]],
    ["同じ本人", [200, validIdentity]],
    ["失効", [401]]
]) test(`ログアウト前の本人確認失敗は比較元を保持し、GETだけで再確認する：${label}`, async () => {
    const page = browser();
    await page.ready;
    const name = page.element("display-name");
    const nameError = page.element("name-error");
    name.value = "　";
    await page.submit();
    assert.equal(name.ariaInvalid, "true");
    const draftError = nameError.textContent;
    page.pagehide();
    page.setIdentity([200, validIdentity]);
    await page.pageshow(true);

    page.queue("/auth/me", [503], [503], next);
    const before = page.calls.length;
    await page.logout();
    await page.retry();
    assert.equal(page.element("retry").hidden, false);
    assert.equal(page.element("enrollment-logout").hidden, true);
    assert.equal(page.element("enrollment-form").hidden, true);
    assert.equal(name.value, "　");
    assert.equal(nameError.textContent, draftError);

    await page.retry();
    assert.deepEqual(page.calls.slice(before).map(c => c.url), ["/auth/me", "/auth/me", "/auth/me"]);
    assert.equal(page.element("retry").hidden, true);
    assert.equal(page.element("enrollment-form").hidden, next[0] !== 401);
    assert.equal(page.element("enrollment-logout").hidden, next[0] !== 200);
    if (label === "別の本人") {
        assert.equal(name.value, "");
        assert.equal(nameError.textContent, "");
        assert.equal(name.ariaInvalid, null);
        assert.match(page.element("login-message").textContent, /アカウントが変わりました/);
    } else {
        assert.equal(name.value, "　");
        assert.equal(nameError.textContent, draftError);
        assert.equal(name.ariaInvalid, "true");
        assert.doesNotMatch(page.element("login-message").textContent, /ログアウトしました/);
    }
});

test("ログアウト直前に別の本人になった場合はログアウト要求を送らない", async () => {
    const page = browser({ signedIn: true });
    await page.ready;
    page.queue("/auth/me", [200, { ...validIdentity, authUserId: "22222222-2222-4222-8222-222222222222" }]);
    await page.logout();
    assert.deepEqual(page.calls.map(c => c.url), ["/auth/me", "/auth/me"]);
    assert.match(page.element("login-message").textContent, /アカウントが変わりました/);
});

for (const [endpoint, header, expected] of [["options", "20", /20秒/], ["verify", "0", /0秒/],
    ["options", undefined, /時間をおいて/], ["verify", "1.5", /時間をおいて/], ["options", "999999999999999999999", /時間をおいて/]])
    test(`429では有効なRetry-Afterだけを案内し、自動送信しない：${endpoint}/${header}`, async () => {
        const page = browser();
        page.queue(`/auth/enrollment/${endpoint}`, [429, undefined, header === undefined ? {} : { "Retry-After": header }]);
        await page.submit();
        assert.match(page.element("message").textContent, expected);
        assert.equal(page.element("enrollment-form").hidden, false);
        assert.equal(page.element("login").hidden, true);
        assert.equal(page.element("display-name").value, " 名前 ");
        assert.equal(page.calls.filter(c => c.url === "/auth/enrollment/options").length, 1);
    });

for (const endpoint of ["options", "verify"]) test(`処理中は表示名も無効で、重複操作・再送を行わない：${endpoint}`, async () => {
    let release, reached;
    const wait = new Promise(resolve => { release = resolve; });
    const started = new Promise(resolve => { reached = resolve; });
    const page = browser({ waitFor(url) {
        if (url !== `/auth/enrollment/${endpoint}`) return;
        reached();
        return wait;
    } });
    const inFlight = page.submit();
    await started;
    assert.equal(page.element("register").disabled, true);
    assert.equal(page.element("display-name").disabled, true);
    assert.match(page.element("message").textContent, /登録中/);
    await page.submit();
    release();
    await inFlight;
    assert.equal(page.calls.filter(c => c.url.endsWith("/options")).length, 1);
    assert.equal(page.calls.filter(c => c.url.endsWith("/verify")).length, 1);
    assert.equal(page.element("display-name").disabled, false);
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
        const page = browser({ loginPage: true, mode: "public", hash: "", search: "?returnUrl=" + encodeURIComponent(destination),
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
    const page = browser({ loginPage: true, mode: "public", hash: "", search: "?returnUrl=" + encodeURIComponent(destination), identityResponse });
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
    assert.equal(page.calls.filter(c => c.url === "/auth/me").length, 1);
    await page.pageshow(true);
    assert.equal(page.calls.filter(c => c.url === "/auth/me").length, 2);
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
    const page = browser({ waitFor(url) {
        if (url === "/auth/enrollment/verify") {
            ready();
            return wait;
        }
    } });
    const old = page.submit();
    await entered;
    page.pagehide();
    page.setIdentity([503]);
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
    const page = browser({ mode: "public", waitFor(url) {
        if (url === "/auth/csrf" && ++csrfCount === 2) {
            ready();
            return wait;
        }
    } });
    const old = page.submit();
    await entered;
    page.pagehide();
    page.setIdentity([200, { ...validIdentity, authUserId: "22222222-2222-4222-8222-222222222222" }]);
    await page.pageshow(true);
    assert.equal(page.element("enrollment-logout").hidden, false);
    assert.equal(page.element("enrollment-form").hidden, true);
    assert.doesNotMatch(page.element("message").textContent, /結果を確認できません/);
    release();
    await old;
    assert.equal(page.calls.some(c => c.url.endsWith("/verify")), false);
});

test("形式不正の招待はキャッシュ復帰でも登録やログインを開始しない", async () => {
    const page = browser({ hash: "#token=invalid" });
    await page.ready;
    page.pagehide();
    await page.pageshow(true);
    assert.equal(page.element("enrollment-form").hidden, true);
    assert.equal(page.element("login").hidden, true);
    assert.equal(page.element("message").textContent, "無効な招待です。");
    await page.submit();
    assert.equal(page.calls.length, 0);
});
