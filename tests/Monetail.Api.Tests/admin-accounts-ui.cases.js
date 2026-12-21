"use strict";
const test = require("node:test"), assert = require("node:assert/strict"), vm = require("node:vm");
const fs = require("node:fs"), path = require("node:path");
const { PublicKeyCredential, assertionCredential } = require("./webauthn-fixture.js");
const pages = path.resolve(__dirname, "../../src/Monetail.Authentication/Pages");
const url = "https://monetail.example.test/auth/enroll#token=" + "S".repeat(43);
const row = (authUserId, registrationStatus = "active", adminNote = null, displayName = null) =>
    ({ authUserId, registrationStatus, adminNote, displayName, isGlobalAdmin: false, invitationExpiresAtUtc: null });
const flush = () => new Promise(setImmediate);

// 製品のDOM操作・共通WebAuthn/CSRF処理を実行し、端末とHTTPだけを合成する。
async function browser(rows = [], { stale = false, waitFor } = {}) {
    const elements = new Map(), all = [], calls = [], copies = [];
    let count = 0, getCount = 0, failure = 0, loseResponse = false, cancel = false, uuid = 0;
    let allowClose = true, invalidCreationResponse;
    const closePrompts = [], created = new Map();
    let current = { authUserId: "11111111-1111-4111-8111-333333333333", expiresAtUtc: "2030-01-01T00:00:00Z", displayName: "管理者", isGlobalAdmin: true, verifiedAtUtc: new Date(Date.now() - (stale ? 360000 : 0)).toISOString() };
    let knownStoreFailure, recovery, meStatus = 200, listFailure, loseRoleOnVerification = false, loginAccount;
    function element(tag = "div") {
        const item = { tag, value: "", textContent: "", hidden: false, disabled: false, children: [], listeners: {},
            addEventListener(event, action) { this.listeners[event] = action; }, append(child) { this.children.push(child); },
            replaceChildren() { this.children = []; }, focus() {}, showModal() { this.open = true; },
            close() { this.open = false; this.listeners.close?.(); } };
        Object.defineProperty(item, "innerHTML", { set() { throw new Error("HTML injection forbidden"); } });
        all.push(item); return item;
    }
    const el = id => { if (!elements.has(id)) elements.set(id, element()); return elements.get(id); };
    const document = { getElementById: el, createElement: element, querySelectorAll: () => all.filter(e => e.tag === "button") };
    for (const id of ["invite", "reload", "confirm", "close", "login-again", "copy"]) el(id).tag = "button";
    el("login-again").hidden = true;
    const window = { isSecureContext: true, PublicKeyCredential,
        confirm(message) { closePrompts.push(message); return allowClose; },
        addEventListener(name, action) { this[name] = action; },
        removeEventListener(name, action) { if (this[name] === action) delete this[name]; } };
    for (const key of ["localStorage", "sessionStorage"]) Object.defineProperty(window, key, { get() { throw new Error("storage forbidden"); } });
    Object.defineProperty(document, "cookie", { get() { throw new Error("cookie forbidden"); }, set() { throw new Error("cookie forbidden"); } });
    const context = vm.createContext({ window, document, navigator: {
        credentials: { async get() { getCount++; if (cancel) throw { name: "NotAllowedError" }; return assertionCredential(); } },
        clipboard: { async writeText(value) { copies.push(value); } } },
        crypto: { randomUUID() { return `11111111-1111-4111-8111-${String(++uuid).padStart(12, "0")}`; } },
        URL, URLSearchParams, Intl, Date, Uint8Array, atob, btoa, AbortController,
        location: { origin: "https://monetail.example.test", search: "", assign() { throw new Error("unexpected navigation"); } },
        async fetch(endpoint, options = {}) {
            const body = options.body ? JSON.parse(options.body) : undefined;
            const key = options.headers?.["Idempotency-Key"];
            calls.push({ endpoint, method: options.method || "GET", body, key, rawBody: options.body });
            const response = (status, data) => ({ status, ok: status >= 200 && status < 300, json: async () => data });
            const deferred = waitFor?.(endpoint, options);
            if (deferred) return deferred;
            if (endpoint === "/auth/csrf") return response(200, { token: "csrf" });
            if (endpoint === "/auth/me") {
                assert.equal(options.headers?.Authorization, undefined);
                if (meStatus === 0) throw new TypeError("offline");
                return response(meStatus, { ...current });
            }
            if (endpoint === "/auth/login/options") {
                if (meStatus === 200) return response(409, {});
                return response(200, { challenge: "AQID", allowCredentials: [] });
            }
            if (endpoint === "/auth/login/verify") {
                meStatus = 200;
                Object.assign(current, loginAccount, { verifiedAtUtc: new Date().toISOString() });
                return response(204);
            }
            if (endpoint === "/auth/reauthentication/options") return response(200, { challenge: "AQID", allowCredentials: [] });
            if (endpoint === "/auth/reauthentication/verify") {
                current.verifiedAtUtc = new Date().toISOString();
                if (loseRoleOnVerification) current.isGlobalAdmin = false;
                return response(204);
            }
            if (endpoint === "/admin/accounts" && !options.method) {
                if (listFailure) {
                    meStatus = listFailure.identityStatus ?? meStatus;
                    return response(listFailure.status, {});
                }
                return response(200, [...rows]);
            }
            if (failure) {
                if (recovery) { meStatus = recovery.status; Object.assign(current, recovery.account); }
                if (failure === 503 && knownStoreFailure) return { ...response(503, { type: "about:blank", title: "保存先障害", status: 503 }),
                    headers: new Headers({ "Content-Type": "application/problem+json" }) };
                return response(failure, {});
            }
            if (endpoint === "/admin/accounts") {
                assert.match(key, /^"[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}"$/);
                const prior = created.get(key);
                if (prior) return response(200, { authUserId: prior, enrollmentUrl: null, expiresAtUtc: null });
                const id = `11111111-1111-4111-8111-${String(++count).padStart(12, "0")}`;
                created.set(key, id);
                rows.push(row(id, "invited", body.adminNote));
                if (loseResponse) { loseResponse = false; throw new TypeError("lost response"); }
                if (invalidCreationResponse) return invalidCreationResponse;
                return response(201, { authUserId: id, enrollmentUrl: url, expiresAtUtc: "2026-12-15T00:00:00Z" });
            }
            if (endpoint.endsWith("/admin-note")) {
                rows.find(r => endpoint.includes("/" + r.authUserId + "/")).adminNote = body.adminNote;
                return response(204);
            }
            return response(options.method === "DELETE" ? 204 : 200, { authUserId: endpoint.split("/")[3], enrollmentUrl: url,
                expiresAtUtc: "2026-12-15T00:00:00Z" });
        } });
    for (const file of ["PasskeyClient.js", "AdminAccounts.js"]) vm.runInContext(fs.readFileSync(path.join(pages, file), "utf8"), context, { filename: file });
    await flush();
    return { el, calls, copies, rows, closePrompts, count: () => count, getCount: () => getCount,
        pagehide: () => window.pagehide({ persisted: true }), pageshow: persisted => window.pageshow({ persisted }),
        departureWarning() {
            let warned = false;
            window.beforeunload?.({ preventDefault() { warned = true; } });
            return warned;
        },
        open: () => el("invite").listeners.click(), submit: () => el("operation-form").listeners.submit({ preventDefault() {} }),
        loginAgain: () => el("login-again").listeners.click(),
        signInAs(account) { loginAccount = account; },
        reload: () => el("reload").listeners.click(),
        failList(status, identityStatus) { listFailure = status ? { status, identityStatus } : null; },
        setIdentity(status, account) { meStatus = status; Object.assign(current, account); },
        loseRoleWhileVerifying() { loseRoleOnVerification = true; },
        close: () => el("close").listeners.click(),
        escape() {
            let blocked = false;
            el("operation").listeners.cancel({ preventDefault() { blocked = true; } });
            if (!blocked) el("operation").close();
        },
        allowClose(value) { allowClose = value; },
        invalidCreation(status, data) { invalidCreationResponse = { ok: true, status, json: async () => data }; },
        fail(status, afterWrite) { failure = status; recovery = afterWrite; },
        failStore() { failure = 503; knownStoreFailure = true; },
        loseResponse() { loseResponse = true; }, cancel(value) { cancel = value; },
        action(id, label) { const tr = el("accounts").children.find(r => r.children[0].textContent === id);
            return tr.children.at(-1).children.find(b => b.textContent === label).listeners.click(); } };
}

test("管理一覧は状態・メモ優先の五十音・欠損・IDの安定順で、操作は状態に対応する", async () => {
    const page = await browser([row("z", "suspended", "あ"), row("b", "invited", null, "か"), row("c", "unregistered"),
        row("d", "active"), row("a2", "invited", "あ", "さ"), row("a1", "invited", "あ"), row("x", "active", "<img onerror=evil>"),
        row("d2", "active"), row("e", "unregistered", null, "さ")]);
    assert.deepEqual(page.el("accounts").children.map(r => r.children[0].textContent), ["a1", "a2", "b", "e", "c", "x", "d", "d2", "z"]);
    const buttons = id => page.el("accounts").children.find(r => r.children[0].textContent === id).children.at(-1).children.map(b => b.textContent);
    assert.deepEqual(buttons("b"), ["再発行", "取消", "メモ編集"]);
    assert.deepEqual(buttons("c"), ["再発行", "メモ編集"]);
    assert.deepEqual(buttons("z"), ["メモ編集"]);
});

test("新規招待は明示コピーだけでURLを渡し、ダイアログを閉じると破棄する", async () => {
    const page = await browser(); page.open(); page.el("note").value = "送付先";
    await page.submit();
    assert.equal(page.count(), 1); assert.equal(page.el("invitation-url").value, url); assert.equal(page.copies.length, 0);
    await page.el("copy").listeners.click(); assert.deepEqual(page.copies, [url]);
    page.close(); assert.equal(page.el("invitation-url").value, ""); assert.equal(page.el("issued").hidden, true);
    page.open(); assert.equal(page.el("invitation-url").value, "");
    assert.ok(page.calls.every(c => !c.endpoint.includes("token=")));
});

test("作成成功後の応答喪失は同じヘッダーと送信済みの本文で再試行する", async () => {
    const page = await browser(); page.open(); page.el("note").value = "送付先"; page.loseResponse();
    await page.submit(); assert.equal(page.el("note").value, "送付先");
    assert.equal(page.el("note").readOnly, true);
    assert.equal(page.calls.filter(c => c.endpoint === "/admin/accounts" && c.method === "POST").length, 1);
    assert.equal(page.el("invitation-url").value, "");
    page.el("note").value = "送信後のDOM値";
    await page.submit();
    const writes = page.calls.filter(c => c.endpoint === "/admin/accounts" && c.method === "POST");
    assert.equal(writes.length, 2);
    assert.equal(writes[0].key, writes[1].key);
    assert.deepEqual(writes[0].body, { adminNote: "送付先" });
    assert.equal(writes[0].rawBody, writes[1].rawBody);
    assert.equal(page.count(), 1); assert.ok(page.el("dialog-message").textContent.includes("再発行"));
    assert.equal(page.el("invitation-url").value, "");
});

for (const status of [500, 503]) for (const listFails of [false, true]) test(`招待作成の不明な${status}は一覧の明示再試行を待つ（一覧取得失敗=${listFails}）`, async () => {
    const page = await browser([row("old")]);
    page.open();
    page.el("note").value = "送付先";
    page.rows.push(row("another"));
    page.fail(status);
    if (listFails) page.failList(status);
    await page.submit();
    const methods = () => page.calls.filter(c => c.endpoint === "/admin/accounts").map(c => c.method);
    assert.deepEqual(methods(), ["GET", "POST"]);
    assert.equal(page.el("note").value, "送付先");
    assert.equal(page.el("note").readOnly, true);
    assert.equal(page.el("confirm").textContent, "同じ内容で再試行");
    assert.match(page.el("dialog-message").textContent, /処理済みの可能性/);
    page.close();
    assert.equal(page.el("invite").disabled, true);
    assert.deepEqual(methods(), ["GET", "POST"]);
    await page.reload();
    assert.deepEqual(methods(), ["GET", "POST", "GET"]);
    assert.equal(page.el("accounts").children.length, listFails ? 0 : 2);
    assert.equal(page.el("invite").disabled, listFails);
});

test("結果不明時の閉じるボタンとEscは作成済みの可能性を通知して確認する", async () => {
    const page = await browser();
    page.open(); page.el("note").value = "未確定"; page.loseResponse();
    await page.submit();
    page.allowClose(false);
    page.close(); page.escape();
    assert.equal(page.closePrompts.length, 2);
    assert.ok(page.closePrompts.every(message => message.includes("作成されている可能性")));
    assert.equal(page.el("operation").open, true);
    assert.equal(page.el("note").value, "未確定");
    page.allowClose(true);
    page.escape();
    assert.equal(page.el("operation").open, false);
    assert.equal(page.el("invite").disabled, true);
    await page.reload();
    page.open();
    assert.equal(page.el("note").readOnly, false);
    await page.submit();
    const writes = page.calls.filter(c => c.endpoint === "/admin/accounts" && c.method === "POST");
    assert.notEqual(writes[0].key, writes[1].key);
});

for (const previousUnknown of [false, true]) test(`422で同一要求の再送を終了する（先行結果不明=${previousUnknown}）`, async () => {
    const page = await browser();
    page.open(); page.el("note").value = "送付先";
    if (previousUnknown) {
        page.loseResponse();
        await page.submit();
    }
    page.fail(422);
    await page.submit();
    assert.equal(page.el("operation").open, false);
    assert.equal(page.el("note").value, "");
    assert.equal(page.el("invite").disabled, true);
    assert.equal(page.el("message").textContent.includes("書込結果を確認できません"), previousUnknown);
    await page.submit();
    const writes = page.calls.filter(c => c.method === "POST" && c.endpoint === "/admin/accounts");
    assert.equal(writes.length, previousUnknown ? 2 : 1);
    if (previousUnknown) assert.deepEqual(writes[0], writes[1]);
    await page.reload();
    page.fail(0); page.open(); await page.submit();
    assert.notEqual(page.calls.filter(c => c.key).at(-1).key, writes[0].key);
});

test("契約外の成功応答では招待URLを表示せず、同じ要求の再試行を待つ", async () => {
    const page = await browser();
    page.open(); page.el("note").value = "送付先";
    page.invalidCreation(200, { authUserId: "11111111-1111-4111-8111-111111111111", enrollmentUrl: url, expiresAtUtc: null });
    await page.submit();
    assert.equal(page.el("issued").hidden, true);
    assert.equal(page.el("note").readOnly, true);
    assert.equal(page.el("operation").open, true);
    await page.submit();
    assert.equal(page.count(), 1);
    assert.equal(page.el("invitation-url").value, "");
    assert.match(page.el("dialog-message").textContent, /再発行/);
});

for (const [status, authUserId] of [
    [200, "00000000-0000-0000-0000-000000000000"],
    [201, "00000000-0000-0000-0000-000000000000"],
    [201, "11111111-1111-7111-8111-111111111111"],
    [201, "11111111-1111-4111-1111-111111111111"]
]) test(`作成の${status}で不正な認証IDを成功扱いしない（${authUserId}）`, async () => {
    const page = await browser();
    page.open();
    page.el("note").value = "送付先";
    page.invalidCreation(status, { authUserId, enrollmentUrl: status === 201 ? url : null,
        expiresAtUtc: status === 201 ? "2026-12-15T00:00:00Z" : null });
    await page.submit();
    assert.equal(page.el("invitation-url").value, "");
    assert.equal(page.el("issued").hidden, true);
    assert.equal(page.el("confirm").hidden, false);
    assert.equal(page.el("confirm").textContent, "同じ内容で再試行");
    assert.equal(page.el("note").readOnly, true);
    assert.match(page.el("dialog-message").textContent, /処理済みの可能性/);
    await page.submit();
    const writes = page.calls.filter(c => c.endpoint === "/admin/accounts" && c.method === "POST");
    assert.equal(writes.length, 2);
    assert.deepEqual(writes[0], writes[1]);
    assert.equal(page.count(), 1);
});

test("本人確認をキャンセルしてもメモを保持し、再試行まで更新しない", async () => {
    const page = await browser([], { stale: true }); page.open(); page.el("note").value = "未保存"; page.cancel(true);
    await page.submit(); assert.equal(page.count(), 0); assert.equal(page.el("note").value, "未保存");
    assert.ok(page.el("dialog-message").textContent.includes("中止"));
    page.cancel(false); await page.submit(); assert.equal(page.getCount(), 2); assert.equal(page.count(), 0);
    await page.submit(); assert.equal(page.count(), 1);
});

for (const status of [400, 401, 403, 404, 409]) test(`更新エラー${status}では状態に応じて操作を停止する`, async () => {
    const page = await browser([row("target", "active", "元のメモ")]); page.action("target", "メモ編集");
    page.el("note").value = "未保存"; page.fail(status); await page.submit();
    const ended = status === 404 || status === 409;
    assert.equal(page.el("note").value, ended ? "" : "未保存");
    assert.equal(page.rows[0].adminNote, "元のメモ");
    assert.equal(page.el("operation").open, !ended);
    if (ended) assert.equal(page.el("invite").disabled, true);
    if (status === 401) assert.equal(page.el("operation-details").hidden, true);
    assert.equal(page.el("invitation-url").value, "");
    assert.equal(page.calls.filter(c => c.method === "PATCH").length, 1);
    assert.equal(page.calls.filter(c => c.endpoint === "/admin/accounts" && c.method === "GET").length, 1);
});

test("管理APIの403が本人確認期限切れなら元のダイアログで再確認し、明示操作を待つ", async () => {
    const page = await browser([row("target", "active", "元のメモ")]);
    page.action("target", "メモ編集");
    page.el("note").value = "未保存";
    page.fail(403, { status: 200, account: { verifiedAtUtc: new Date(Date.now() - 360000).toISOString() } });
    await page.submit();
    assert.equal(page.getCount(), 1);
    assert.equal(page.el("confirm").hidden, false);
    assert.equal(page.calls.filter(c => c.method === "PATCH").length, 1);
    assert.equal(page.el("note").value, "未保存");
    assert.equal(page.rows[0].adminNote, "元のメモ");
    page.fail(0);
    await page.submit();
    assert.equal(page.rows[0].adminNote, "未保存");
});

for (const [label, state, closes] of [
    ["ログインが失効", { status: 401 }, false],
    ["アカウントが変わった", { status: 200, account: { authUserId: "22222222-2222-4222-8222-222222222222" } }, true],
    ["全体管理者の権限", { status: 200, account: { isGlobalAdmin: false } }, false],
    ["現在の認証状態を取得できません", { status: 503 }, true],
    ["現在の認証状態を取得できません", { status: 0 }, true]
]) test(`管理APIの403後に本人情報で復帰先を判定する:${label}/${state.status}`, async () => {
    const page = await browser([row("target", "active", "元のメモ")]);
    page.action("target", "メモ編集");
    page.el("note").value = "未保存";
    page.fail(403, state);
    await page.submit();
    assert.ok(page.el(closes ? "message" : "dialog-message").textContent.includes(label));
    assert.equal(page.el("operation").open, !closes);
    assert.equal(page.el("note").value, closes || state.account?.isGlobalAdmin === false ? "" : "未保存");
    assert.equal(page.el("login-again").hidden, state.status !== 401);
    assert.equal(page.calls.filter(c => c.method === "PATCH").length, 1);
});

test("書込の403で全体Admin権限を失った操作は権限が戻っても再送できない", async () => {
    const page = await browser([row("target", "active", "元のメモ")]);
    page.action("target", "メモ編集");
    page.el("note").value = "未保存";
    page.fail(403, { status: 200, account: { isGlobalAdmin: false } });
    await page.submit();
    assert.equal(page.el("accounts").children.length, 0);
    assert.equal(page.el("invite").disabled, true);
    assert.equal(page.el("operation").open, true);
    assert.equal(page.el("note").value, "");
    assert.equal(page.el("confirm").hidden, true);

    page.fail(0);
    page.setIdentity(200, { isGlobalAdmin: true });
    await page.submit();
    assert.equal(page.calls.filter(c => c.method === "PATCH").length, 1);
    assert.equal(page.rows[0].adminNote, "元のメモ");
});

for (const duringVerification of [false, true]) test(
    `全体Admin権限が送信前に失われたら入力を破棄して操作を中止する（本人確認中: ${duringVerification}）`, async () => {
    const page = await browser([row("target", "active", "元のメモ")], { stale: duringVerification });
    page.action("target", "メモ編集");
    page.el("note").value = "未保存";
    if (duringVerification) page.loseRoleWhileVerifying();
    else page.setIdentity(200, { isGlobalAdmin: false });
    await page.submit();
    assert.equal(page.getCount(), duringVerification ? 1 : 0);
    assert.equal(page.calls.filter(c => c.method === "PATCH").length, 0);
    assert.equal(page.el("accounts").children.length, 0);
    assert.ok(page.el("dialog-message").textContent.includes("全体管理者の権限"));
    assert.equal(page.el("operation").open, true);
    assert.equal(page.el("note").value, "");
    assert.equal(page.el("confirm").hidden, true);
});

for (const status of [401, 200]) test(
    `再読込の本人情報で失効・全体Admin権限喪失を確認したら旧一覧を消す:${status}`, async () => {
    const page = await browser([row("target")]);
    assert.equal(page.el("accounts").children.length, 1);
    page.setIdentity(status, { isGlobalAdmin: false });
    await page.reload();
    assert.ok(page.el("message").textContent.includes(status === 401 ? "ログインが失効" : "全体管理者の権限"));
    assert.equal(page.el("accounts").children.length, 0);
    assert.equal(page.el("invite").disabled, true);
    assert.equal(page.calls.filter(c => c.endpoint === "/admin/accounts").length, 1);
});

test("失効したら入力と一覧を隠し、同じ管理者の再ログイン後も明示保存を待つ", async () => {
    const page = await browser([row("target")]);
    page.open(); page.el("note").value = "未保存";
    page.setIdentity(401);
    await page.submit();
    assert.equal(page.el("accounts").children.length, 0);
    assert.equal(page.el("operation").open, true);
    assert.equal(page.el("operation-details").hidden, true);
    assert.equal(page.el("note").value, "未保存");
    assert.equal(page.el("confirm").hidden, true);
    assert.equal(page.el("login-again").hidden, false);
    assert.equal(page.calls.filter(c => c.method === "POST").length, 0);
    await page.submit();
    await page.loginAgain();
    assert.deepEqual(page.calls.filter(c => c.method === "POST").map(c => c.endpoint),
        ["/auth/login/options", "/auth/login/verify"]);
    assert.equal(page.el("operation").open, true);
    assert.equal(page.el("operation-details").hidden, false);
    assert.equal(page.el("confirm").hidden, false);
    assert.equal(page.el("login-again").hidden, true);
    assert.equal(page.el("note").value, "未保存");
    assert.equal(page.el("accounts").children.length, 1);
    await page.submit();
    assert.equal(page.count(), 1);
    assert.deepEqual(page.calls.find(c => c.endpoint === "/admin/accounts" && c.method === "POST").body,
        { adminNote: "未保存" });
});

test("失効前に結果不明だった招待の再送は新しいログイン後も同じ本文と要求IDを使う", async () => {
    const page = await browser();
    page.open(); page.el("note").value = "送付先"; page.loseResponse();
    await page.submit();
    page.setIdentity(401);
    await page.submit();
    await page.loginAgain();
    const writes = () => page.calls.filter(c => c.endpoint === "/admin/accounts" && c.method === "POST");
    assert.equal(writes().length, 1);
    assert.equal(page.el("note").readOnly, true);
    page.el("note").value = "送信後のDOM値";
    await page.submit();
    assert.equal(writes().length, 2);
    assert.equal(writes()[0].key, writes()[1].key);
    assert.equal(writes()[0].rawBody, writes()[1].rawBody);
    assert.equal(page.count(), 1);
    assert.equal(page.el("invitation-url").value, "");
});

for (const account of [{ authUserId: "22222222-2222-4222-8222-222222222222" }, { isGlobalAdmin: false }]) {
    test(`再ログイン時の本人・権限不一致では入力を引き継がない:${JSON.stringify(account)}`, async () => {
        const page = await browser([row("target")]);
        page.open(); page.el("note").value = "未保存";
        page.setIdentity(401); await page.submit();
        page.signInAs(account); await page.loginAgain();
        assert.equal(page.el("note").value, "");
        assert.equal(page.el("login-again").hidden, true);
        assert.equal(page.el("accounts").children.length, 0);
        await page.submit();
        assert.equal(page.calls.filter(c => c.endpoint === "/admin/accounts" && c.method === "POST").length, 0);
    });
}

test("再ログインの取消と一覧取得の失敗時は入力を隠したまま保存を停止する", async () => {
    const page = await browser([row("target")]);
    page.open(); page.el("note").value = "未保存";
    page.setIdentity(401); await page.submit();
    page.cancel(true); await page.loginAgain();
    assert.match(page.el("dialog-message").textContent, /ログインを中止/);
    page.cancel(false); page.failList(503); await page.loginAgain();
    await page.submit();
    assert.equal(page.el("operation-details").hidden, true);
    assert.equal(page.el("note").value, "未保存");
    assert.equal(page.el("confirm").hidden, true);
    assert.equal(page.el("accounts").children.length, 0);
    assert.equal(page.count(), 0);
    // ログイン自体は成功済み。409の後にも現在の本人と一覧を再確認する。
    page.failList(0); await page.loginAgain();
    assert.equal(page.el("confirm").hidden, false);
    assert.equal(page.el("note").value, "未保存");
    assert.equal(page.count(), 0);
});

test("再ログイン後に対象を操作できない状態なら元の入力を破棄する", async () => {
    const page = await browser([row("target", "invited", "元のメモ")]);
    page.action("target", "取消");
    page.setIdentity(401); await page.submit();
    page.rows[0].registrationStatus = "active";
    await page.loginAgain();
    assert.equal(page.el("operation").open, false);
    assert.match(page.el("message").textContent, /対象の状態が変わった/);
    assert.equal(page.calls.filter(c => c.method === "DELETE").length, 0);
});

test("作業を中止すると失効中の入力を破棄し、再訪しても元の操作を復元しない", async () => {
    const page = await browser();
    page.open(); page.el("note").value = "未保存";
    page.setIdentity(401); await page.submit(); page.close();
    assert.equal(page.el("note").value, "");
    assert.equal(page.el("login-again").hidden, true);
    await page.loginAgain();
    assert.equal(page.getCount(), 0);
    assert.equal(page.count(), 0);
});

for (const status of [401, 403]) test(`管理一覧の拒否は追加の本人照会をせず旧一覧を消す:${status}`, async () => {
    const page = await browser([row("target")]);
    const before = page.calls.length;
    page.failList(status);
    await page.reload();
    assert.deepEqual(page.calls.slice(before).map(call => call.endpoint), ["/auth/me", "/admin/accounts"]);
    assert.match(page.el("message").textContent, status === 401 ? /ログインが失効/ : /一覧を取得できませんでした/);
    assert.equal(page.el("accounts").children.length, 0);
    assert.equal(page.el("invite").disabled, true);
});

test("書込成功後の一覧再取得が401なら旧一覧を消し、書込の成功表示を保持する", async () => {
    const page = await browser([row("target", "active", "元のメモ")]);
    page.action("target", "メモ編集");
    page.el("note").value = "更新後のメモ";
    page.failList(401);
    await page.submit();
    assert.equal(page.el("message").textContent.includes("ログインが失効"), true);
    assert.equal(page.el("accounts").children.length, 0);
    assert.equal(page.el("invite").disabled, true);
    assert.equal(page.el("dialog-message").textContent, "保存しました。");
    assert.equal(page.rows[0].adminNote, "更新後のメモ");
    assert.equal(page.calls.filter(c => c.method === "PATCH").length, 1);
});

test("取消成功後の一覧取得に失敗しても明示再試行では一覧だけを取得する", async () => {
    const page = await browser([row("target", "invited")]);
    page.action("target", "取消");
    page.failList(503);
    await page.submit();

    const listAndCancel = () => page.calls
        .filter(call => call.endpoint === "/admin/accounts" || call.endpoint === "/admin/accounts/target/enrollment-invitation")
        .map(call => call.method);
    assert.deepEqual(listAndCancel(), ["GET", "DELETE", "GET"]);
    assert.match(page.el("message").textContent, /操作は成功しました/);
    assert.equal(page.el("invite").disabled, true);

    page.close();
    page.failList(0);
    await page.reload();
    assert.deepEqual(listAndCancel(), ["GET", "DELETE", "GET", "GET"]);
    assert.equal(page.el("invite").disabled, false);
});

for (const reissue of [false, true]) for (const status of [401, 403, 503]) {
    test(`招待の成功直後の一覧拒否で結果を区別する:${reissue ? "再発行" : "新規"}/${status}`, async () => {
        const rows = reissue ? [row("target", "unregistered")] : [];
        const page = await browser(rows);
        const before = page.calls.length;
        if (reissue) page.action("target", "再発行");
        else page.open();
        page.failList(status);
        await page.submit();

        const denied = status === 401 || status === 403;
        const target = reissue ? "/admin/accounts/target/enrollment-invitation" : "/admin/accounts";
        assert.deepEqual(page.calls.slice(before).map(call => [call.method, call.endpoint]), [
            ["GET", "/auth/me"], ["GET", "/auth/csrf"], ["POST", target], ["GET", "/admin/accounts"]
        ]);
        assert.equal(page.rows.length, 1);
        assert.equal(page.el("accounts").children.length, 0);
        assert.equal(page.el("invite").disabled, true);
        assert.match(page.el("message").textContent, /操作は成功しました/);
        assert.equal(page.el("issued").hidden, denied);
        assert.equal(page.el("invitation-url").value, denied ? "" : url);

        const notice = page.el("dialog-message").textContent;
        await page.el("copy").listeners.click();
        assert.deepEqual(page.copies, denied ? [] : [url]);
        assert.match(notice, denied ? /招待は発行済み/ : /発行しました/);
    });
}

test("再発行と取消は対象確認後だけ実行し、取消でも一覧のアカウントは残す", async () => {
    const page = await browser([row("target", "invited", "招待先")]);
    page.action("target", "再発行"); assert.ok(page.el("target").textContent.includes("target"));
    assert.equal(page.calls.filter(c => c.method === "POST").length, 0); page.close();
    page.action("target", "再発行"); await page.submit(); assert.equal(page.el("invitation-url").value, url); page.close();
    page.action("target", "取消"); await page.submit(); assert.equal(page.el("invitation-url").value, "");
    assert.equal(page.rows.length, 1); assert.equal(page.calls.filter(c => c.method === "DELETE").length, 1);
});

test("100文字超のメモは画面内に表示し送信しない", async () => {
    const page = await browser(); page.open(); page.el("note").value = "あ".repeat(101); await page.submit();
    assert.equal(page.count(), 0); assert.ok(page.el("dialog-message").textContent.includes("100文字"));
});

test("本人再確認が済んでも明示操作まで招待を発行しない", async () => {
    const page = await browser([], { stale: true });
    page.open();
    page.el("note").value = "保持する入力";
    await page.submit();
    assert.equal(page.getCount(), 1);
    assert.equal(page.count(), 0);
    assert.equal(page.el("note").value, "保持する入力");
    await page.submit();
    assert.equal(page.count(), 1);
});

test("招待発行の応答喪失時は一覧を自動取得しない", async () => {
    const page = await browser();
    page.open();
    page.loseResponse();
    await page.submit();
    assert.deepEqual(page.calls.filter(c => c.endpoint === "/admin/accounts").map(c => c.method), ["GET", "POST"]);
});


for (const previousUnknown of [false, true]) test(`確定503でも先行する結果不明は保持する:${previousUnknown}`, async () => {
    const page = await browser();
    page.open(); page.el("note").value = "送信済み";
    if (previousUnknown) { page.loseResponse(); await page.submit(); }
    page.failStore(); await page.submit();
    assert.equal(page.el("note").readOnly, previousUnknown);
    assert.equal(page.el("dialog-message").textContent.includes("未確定"), previousUnknown);
    assert.equal(page.calls.filter(c => c.endpoint === "/admin/accounts" && c.method === "GET").length, 1);
    assert.equal(new Set(page.calls.filter(c => c.key).map(c => c.key)).size, 1);
});

test("ブラウザー標準の離脱確認は新規招待の結果不明中だけ有効で、取消なら再送情報を保持する", async () => {
    const page = await browser();
    page.open();
    page.el("note").value = "失いたくない入力";
    assert.equal(page.departureWarning(), false);
    page.loseResponse();
    await page.submit();
    assert.equal(page.departureWarning(), true);
    assert.equal(page.el("operation").open, true);
    assert.equal(page.el("note").value, "失いたくない入力");
    await page.submit();
    const posts = page.calls.filter(c => c.method === "POST" && c.endpoint === "/admin/accounts");
    assert.equal(posts.length, 2);
    assert.equal(posts[0].key, posts[1].key);
    assert.equal(posts[0].rawBody, posts[1].rawBody);
    assert.equal(page.count(), 1);
    assert.equal(page.departureWarning(), false);
});

test("履歴復帰で表示済み招待URL・ダイアログ・一覧を破棄し、現在の権限を確認する", async () => {
    const page = await browser();
    page.open();
    await page.submit();
    assert.equal(page.el("invitation-url").value, url);
    assert.equal(page.departureWarning(), false);
    page.pagehide();
    assert.equal(page.el("operation").open, false);
    assert.equal(page.el("invitation-url").value, "");
    assert.deepEqual(page.el("accounts").children, []);
    await page.el("copy").listeners.click();
    assert.deepEqual(page.copies, []);
    page.setIdentity(200, { isGlobalAdmin: false });
    const length = page.calls.length;
    await page.pageshow(true);
    assert.deepEqual(page.calls.slice(length).map(c => c.endpoint), ["/auth/me"]);
    assert.equal(page.el("invite").disabled, true);
    assert.equal(page.count(), 1);
});

test("離脱で結果不明の招待を破棄し、復帰で再送せず新規操作には新しい要求IDを使う", async () => {
    const page = await browser();
    page.open();
    page.el("note").value = "旧入力";
    page.loseResponse();
    await page.submit();
    assert.equal(page.departureWarning(), true);
    page.pagehide();
    assert.equal(page.departureWarning(), false);
    assert.equal(page.el("note").value, "");
    await page.pageshow(true);
    assert.equal(page.count(), 1);
    assert.equal(page.el("operation").open, false);
    page.open();
    await page.submit();
    const posts = page.calls.filter(c => c.method === "POST" && c.endpoint === "/admin/accounts");
    assert.equal(posts.length, 2);
    assert.notEqual(posts[0].key, posts[1].key);
    assert.equal(page.count(), 2);
});

test("通信中の離脱はブラウザー離脱確認を追加せず、古い発行応答を後から表示しない", async () => {
    let ready, release, staleSignal;
    const entered = new Promise(resolve => { ready = resolve; });
    const wait = new Promise(resolve => { release = resolve; });
    const page = await browser([], { waitFor(endpoint, options) {
        if (endpoint !== "/admin/accounts" || options.method !== "POST") return;
        staleSignal = options.signal;
        ready();
        return wait;
    } });
    page.open();
    const pending = page.submit();
    await entered;
    assert.equal(page.departureWarning(), false);
    page.pagehide();
    assert.ok(staleSignal.aborted);
    await page.pageshow(true);
    release({ status: 201, ok: true, json: async () => ({
        authUserId: "11111111-1111-4111-8111-111111111111", enrollmentUrl: url, expiresAtUtc: "2027-01-01T00:00:00Z"
    }) });
    await pending;
    assert.equal(page.el("invitation-url").value, "");
    assert.equal(page.el("operation").open, false);
    assert.equal(page.departureWarning(), false);
    assert.equal(page.calls.filter(c => c.method === "POST" && c.endpoint === "/admin/accounts").length, 1);
});
