"use strict";
const test = require("node:test"), assert = require("node:assert/strict"), vm = require("node:vm");
const fs = require("node:fs"), path = require("node:path");
const { PublicKeyCredential, assertionCredential } = require("./webauthn-fixture.js");
const pages = path.resolve(__dirname, "../../src/Monetail.Authentication/Pages");
const dummyToken = Buffer.alloc(32, 19).toString("base64url");
const url = "https://monetail.example.test/auth/enroll#token=" + dummyToken;
const expiration = "2026-12-15T00:00:00Z";
const testId = label => label.includes("-") ? label : `aaaaaaaa-aaaa-4aaa-8aaa-${Buffer.from(label).toString("hex").slice(0, 12).padEnd(12, "0")}`;
const row = (label, registrationStatus = "active", adminNote = null, displayName = null) => ({
    authUserId: testId(label), registrationStatus, adminNote,
    displayName: registrationStatus === "active" || registrationStatus === "suspended" ? displayName ?? label : null,
    isEnabled: registrationStatus === "active", isGlobalAdmin: false,
    invitationExpiresAtUtc: registrationStatus === "invited" ? expiration : null
});
const flush = () => new Promise(setImmediate);

// 製品のDOM操作・共通WebAuthn/CSRF処理を実行し、端末とHTTPだけを合成する。
async function browser(rows = [], { stale = false, waitFor } = {}) {
    const elements = new Map(), all = [], calls = [], copies = [], navigations = [];
    let count = 0, getCount = 0, failure = 0, loseResponse = false, cancel = false, uuid = 0;
    let invalidCreationResponse, invalidReissueResponse, failedNote, retryAfter;
    const created = new Map();
    let current = { authUserId: "11111111-1111-4111-8111-333333333333", expiresAtUtc: "2030-01-01T00:00:00Z", displayName: "管理者", isGlobalAdmin: true, verifiedAtUtc: new Date(Date.now() - (stale ? 360000 : 0)).toISOString() };
    let knownStoreFailure, recovery, meStatus = 200, listFailure, loseRoleOnVerification = false, loginAccount;
    const body = {};
    let activeElement = body;
    function element(tag = "div") {
        const item = { tag, value: "", textContent: "", hidden: false, disabled: false, children: [], listeners: {},
            addEventListener(event, action) { this.listeners[event] = action; }, append(child) { this.children.push(child); },
            replaceChildren() { this.children = []; },
            focus() {
                this.focused = !this.disabled;
                if (this.focused) activeElement = this;
            },
            showModal() {
                this.previousFocus = activeElement;
                this.open = true;
            },
            close(value) {
                if (value !== undefined) this.returnValue = value;
                this.open = false;
                activeElement = this.previousFocus?.disabled ? body : this.previousFocus ?? body;
                this.listeners.close?.();
            } };
        Object.defineProperty(item, "innerHTML", { set() { throw new Error("HTML injection forbidden"); } });
        all.push(item); return item;
    }
    const el = id => { if (!elements.has(id)) elements.set(id, element()); return elements.get(id); };
    const document = { body, get activeElement() { return activeElement; }, hasFocus: () => true,
        getElementById: el, createElement: element, querySelectorAll: () => all.filter(e => e.tag === "button") };
    for (const id of ["invite", "reload", "confirm", "close", "login-again", "copy"]) el(id).tag = "button";
    el("login-again").hidden = true;
    el("login-again").textContent = "パスキーでログインし直す";
    const window = { isSecureContext: true, PublicKeyCredential,
        addEventListener(name, action) { this[name] = action; },
        removeEventListener(name, action) { if (this[name] === action) delete this[name]; } };
    for (const key of ["localStorage", "sessionStorage"]) Object.defineProperty(window, key, { get() { throw new Error("storage forbidden"); } });
    Object.defineProperty(document, "cookie", { get() { throw new Error("cookie forbidden"); }, set() { throw new Error("cookie forbidden"); } });
    const context = vm.createContext({ window, document, navigator: {
        credentials: { async get() { getCount++; if (cancel) throw { name: "NotAllowedError" }; return assertionCredential(); } },
        clipboard: { async writeText(value) { copies.push(value); } } },
        crypto: { randomUUID() { return `11111111-1111-4111-8111-${String(++uuid).padStart(12, "0")}`; } },
        URL, URLSearchParams, Intl, Date, Uint8Array, atob, btoa, AbortController,
        location: { origin: "https://monetail.example.test", search: "", assign(path) { navigations.push(path); } },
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
                if (failure === 400 && failedNote !== undefined) return { ...response(400, { type: "about:blank", title: "Bad Request", status: 400,
                    errors: { adminNote: failedNote } }), headers: new Headers({ "Content-Type": "application/problem+json" }) };
                if (failure === 503 && knownStoreFailure) return { ...response(503, { type: "about:blank", title: "保存先障害", status: 503 }),
                    headers: new Headers({ "Content-Type": "application/problem+json" }) };
                if (failure === 429 && retryAfter !== undefined)
                    return { ...response(429, {}), headers: new Headers({ "Retry-After": retryAfter }) };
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
            const target = rows.find(r => endpoint.includes("/" + r.authUserId + "/"));
            if (options.method === "DELETE") {
                if (target) Object.assign(target, row(target.authUserId, "unregistered", target.adminNote));
                return response(204);
            }
            Object.assign(target, row(target.authUserId, "invited", target.adminNote));
            return response(200, invalidReissueResponse ?? { authUserId: target.authUserId, enrollmentUrl: url, expiresAtUtc: expiration });
        } });
    for (const file of ["PasskeyClient.js", "AdminAccounts.js"]) vm.runInContext(fs.readFileSync(path.join(pages, file), "utf8"), context, { filename: file });
    await flush();
    const displayedRow = id => {
        const model = rows.find(r => r.authUserId === testId(id));
        return el("accounts").children.find(tr => tr.children[0].textContent === (model.displayName ?? "—") &&
            tr.children[1].textContent === (model.adminNote ?? "—"));
    };
    return { el, calls, copies, navigations, rows, displayedRow, focused: () => document.activeElement, count: () => count, getCount: () => getCount,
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
            const dialog = el("discard-creation").open ? el("discard-creation") : el("operation");
            let blocked = false;
            dialog.listeners.cancel?.({ preventDefault() { blocked = true; } });
            if (!blocked) dialog.close();
        },
        dismissPrompt: value => el("discard-creation").close(value),
        invalidCreation(status, data) { invalidCreationResponse = { ok: true, status, json: async () => data }; },
        invalidReissue(data) { invalidReissueResponse = data; },
        failNote(messages) {
            failure = 400;
            failedNote = messages;
        },
        fail(status, afterWrite) { failure = status; recovery = afterWrite; },
        failRate(header) { failure = 429; retryAfter = header; },
        failStore() { failure = 503; knownStoreFailure = true; },
        loseResponse() { loseResponse = true; }, cancel(value) { cancel = value; },
        action(id, label) {
            return displayedRow(id).children.at(-1).children.find(b => b.textContent === label).listeners.click();
        } };
}

test("管理一覧は状態・メモ優先の五十音・欠損・IDの安定順で、操作は状態に対応する", async () => {
    const page = await browser([row("z", "suspended", "あ"), row("b", "invited", "か"), row("c", "unregistered"),
        row("d", "active"), row("a2", "invited", "あ"), row("a1", "invited", "あ"), row("x", "active", "<img onerror=evil>"),
        row("d2", "active"), row("e", "unregistered", "さ")]);
    const shown = page.el("accounts").children;
    const order = ["a1", "a2", "b", "e", "c", "x", "d", "d2", "z"];
    for (const [index, id] of order.entries()) {
        const cells = shown[index].children;
        assert.ok(cells.every(cell => !cell.textContent.includes(testId(id))));
        cells.at(-1).children.find(button => button.textContent === "メモ編集").listeners.click();
        assert.match(page.el("target").textContent, new RegExp(testId(id)));
        page.close();
    }
    const buttons = id => page.displayedRow(id).children.at(-1).children.map(b => b.textContent);
    assert.deepEqual(buttons("b"), ["再発行", "取消", "メモ編集"]);
    assert.deepEqual(buttons("c"), ["再発行", "メモ編集"]);
    assert.deepEqual(buttons("z"), ["メモ編集"]);
});

test("新規招待は明示コピーだけでURLを渡し、ダイアログを閉じると破棄する", async () => {
    const page = await browser(); page.open(); page.el("note").value = "送付先";
    await page.submit();
    assert.equal(page.count(), 1); assert.equal(page.el("invitation-url").value, url); assert.equal(page.copies.length, 0);
    assert.equal(page.el("invitation-expiration").textContent, "有効期限：" + new Date(expiration).toLocaleString());
    await page.el("copy").listeners.click(); assert.deepEqual(page.copies, [url]);
    page.close(); assert.equal(page.el("invitation-url").value, ""); assert.equal(page.el("issued").hidden, true);
    assert.equal(page.el("invitation-expiration").textContent, "");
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
    page.dismissPrompt("discard");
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
    page.close();
    assert.equal(page.el("discard-creation").open, true);
    page.escape();
    assert.equal(page.el("discard-creation").open, false);
    assert.equal(page.el("operation").open, true);
    assert.equal(page.el("note").value, "未確定");
    page.escape();
    assert.equal(page.el("discard-creation").open, true);
    page.dismissPrompt("discard");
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
    ["全体管理者の権限", { status: 200, account: { isGlobalAdmin: false } }, true],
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
    assert.deepEqual(page.navigations, state.account ? ["/auth/login?settings"] : []);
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
    assert.equal(page.el("operation").open, false);
    assert.equal(page.el("note").value, "");
    assert.deepEqual(page.navigations, ["/auth/login?settings"]);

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
    assert.ok(page.el("message").textContent.includes("全体管理者の権限"));
    assert.equal(page.el("operation").open, false);
    assert.equal(page.el("note").value, "");
    assert.deepEqual(page.navigations, ["/auth/login?settings"]);
});

for (const status of [401, 200]) test(
    `再読込の本人情報で失効・全体Admin権限喪失を確認したら旧一覧を消す:${status}`, async () => {
    const page = await browser([row("target")]);
    assert.equal(page.el("accounts").children.length, 1);
    page.setIdentity(status, { isGlobalAdmin: false });
    await page.reload();
    assert.ok(page.el("message").textContent.includes(status === 401 ? "ログインが失効" : "全体管理者の権限"));
    assert.deepEqual(page.navigations, status === 401 ? [] : ["/auth/login?settings"]);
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
    page.failList(503);
    await page.loginAgain();
    assert.equal(page.departureWarning(), true);
    assert.equal(page.el("operation-details").hidden, true);
    page.failList(0);
    const before = page.calls.length;
    await page.loginAgain();
    assert.deepEqual(page.calls.slice(before).map(c => c.endpoint), ["/auth/me", "/admin/accounts"]);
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
        assert.equal(page.el("operation").open, false);
        assert.deepEqual(page.navigations, ["/auth/login?settings"]);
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
    assert.equal(page.el("login-again").textContent, "再試行");
    assert.match(page.el("dialog-message").textContent, /一覧を取得できません/);
    page.failList(0);
    const before = page.calls.length;
    await page.loginAgain();
    assert.deepEqual(page.calls.slice(before).map(c => c.endpoint), ["/auth/me", "/admin/accounts"]);
    assert.equal(page.el("confirm").hidden, false);
    assert.equal(page.el("note").value, "未保存");
    assert.equal(page.count(), 0);
});

for (const [label, status, account] of [
    ["同じ管理者", 200],
    ["未認証", 401],
    ["本人確認不能", 503],
    ["別の管理者", 200, { authUserId: "22222222-2222-4222-8222-222222222222" }],
    ["権限喪失", 200, { isGlobalAdmin: false }]
]) test(`再ログインの完了応答を失ったら本人情報を確認する：${label}`, async () => {
    const page = await browser([row("target")], { waitFor(endpoint) {
        if (endpoint !== "/auth/login/verify") return;
        page.setIdentity(status, account);
        return Promise.reject(new TypeError("synthetic lost login response"));
    } });
    page.open();
    page.el("note").value = "未保存";
    page.setIdentity(401);
    await page.submit();

    const before = page.calls.length;
    await page.loginAgain();
    const restored = label === "同じ管理者";
    const redirected = !!account;
    const paths = ["/auth/csrf", "/auth/login/options", "/auth/csrf", "/auth/login/verify", "/auth/me"];
    if (restored) paths.push("/admin/accounts");
    assert.deepEqual(page.calls.slice(before).map(c => c.endpoint), paths);
    assert.deepEqual(page.navigations, redirected ? ["/auth/login?settings"] : []);
    assert.equal(page.el("note").value, redirected ? "" : "未保存");
    assert.equal(page.el("operation").open, !redirected);
    assert.equal(page.count(), 0);
    if (!redirected) assert.equal(page.el("operation-details").hidden, !restored);
    if (status === 401) {
        assert.equal(page.el("login-again").textContent, "パスキーでログインし直す");
        assert.match(page.el("dialog-message").textContent, /ログインが失効/);
    }
    if (status === 503) {
        assert.equal(page.el("login-again").textContent, "再試行");
        assert.match(page.el("dialog-message").textContent, /現在の認証状態を取得できません/);
        page.setIdentity(200);
        const retry = page.calls.length;
        await page.loginAgain();
        assert.deepEqual(page.calls.slice(retry).map(c => c.endpoint), ["/auth/me", "/admin/accounts"]);
        assert.equal(page.el("note").value, "未保存");
        assert.equal(page.el("operation-details").hidden, false);
        assert.equal(page.count(), 0);
    }
});

test("ログイン開始要求の通信失敗は完了結果不明として照合しない", async () => {
    const page = await browser([row("target")], { waitFor(endpoint) {
        if (endpoint === "/auth/login/options") return Promise.reject(new TypeError("synthetic options failure"));
    } });
    page.open();
    page.el("note").value = "未保存";
    page.setIdentity(401);
    await page.submit();
    const before = page.calls.length;
    await page.loginAgain();
    assert.deepEqual(page.calls.slice(before).map(c => c.endpoint), ["/auth/csrf", "/auth/login/options"]);
    assert.match(page.el("dialog-message").textContent, /ログインできませんでした/);
    assert.equal(page.el("login-again").textContent, "パスキーでログインし直す");
    assert.equal(page.el("operation-details").hidden, true);
    assert.equal(page.el("note").value, "未保存");
    assert.equal(page.count(), 0);
});

test("再ログイン後の本人情報失敗は認証をやり直さず、明示再試行まで入力を隠す", async () => {
    let failIdentity = false;
    const page = await browser([row("target")], { waitFor(endpoint) {
        if (failIdentity && endpoint === "/auth/me") return { status: 503 };
    } });
    page.open();
    page.el("note").value = "未保存";
    page.setIdentity(401);
    await page.submit();
    failIdentity = true;
    await page.loginAgain();
    assert.match(page.el("dialog-message").textContent, /現在の認証状態を取得できません/);
    assert.equal(page.el("login-again").textContent, "再試行");
    assert.equal(page.el("operation-details").hidden, true);
    assert.equal(page.el("confirm").hidden, true);

    failIdentity = false;
    const before = page.calls.length;
    await page.loginAgain();
    assert.deepEqual(page.calls.slice(before).map(c => c.endpoint), ["/auth/me", "/admin/accounts"]);
    assert.equal(page.el("operation-details").hidden, false);
    assert.equal(page.el("note").value, "未保存");
    assert.equal(page.count(), 0);
});

for (const account of [{ authUserId: "22222222-2222-4222-8222-222222222222" }, { isGlobalAdmin: false }])
    test(`再ログイン後の一覧403からの取得再試行でも、確認した本人と権限を照合する：${JSON.stringify(account)}`, async () => {
        const page = await browser([row("target")]);
        page.open();
        page.el("note").value = "未保存";
        page.setIdentity(401);
        await page.submit();
        page.failList(403);
        await page.loginAgain();
        assert.deepEqual(page.navigations, []);
        assert.equal(page.el("login-again").textContent, "再試行");
        assert.match(page.el("dialog-message").textContent, /一覧を取得できません/);
        assert.equal(page.el("operation-details").hidden, true);

        page.failList(0);
        page.setIdentity(200, account);
        const before = page.calls.length;
        await page.loginAgain();
        assert.deepEqual(page.calls.slice(before).map(c => c.endpoint), ["/auth/me"]);
        assert.deepEqual(page.navigations, ["/auth/login?settings"]);
        assert.equal(page.el("operation").open, false);
        assert.equal(page.el("note").value, "");
        assert.equal(page.count(), 0);
    });

test("再ログイン後に一覧が401なら、書込を止めて明示ログインを再度案内する", async () => {
    const page = await browser([row("target")]);
    page.open();
    page.el("note").value = "未保存";
    page.setIdentity(401);
    await page.submit();
    page.failList(401, 401);
    await page.loginAgain();
    assert.equal(page.el("login-again").textContent, "パスキーでログインし直す");
    assert.match(page.el("dialog-message").textContent, /ログインが失効/);
    assert.equal(page.el("operation-details").hidden, true);
    assert.equal(page.el("confirm").hidden, true);
    assert.equal(page.el("note").value, "未保存");
    assert.equal(page.count(), 0);
    assert.equal(page.calls.filter(c => c.endpoint === "/auth/login/verify").length, 1);
});

test("再ログイン後に対象を操作できない状態なら元の入力を破棄する", async () => {
    const page = await browser([row("target", "invited", "元のメモ")]);
    page.action("target", "取消");
    page.setIdentity(401); await page.submit();
    Object.assign(page.rows[0], row("target", "active", "元のメモ"));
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

for (const status of [503, 200]) test(`通常の一覧取得失敗の再試行は一覧GETのみ：${status}`, async () => {
    const page = await browser([row("target")]);
    page.failList(status);
    await page.reload();
    assert.equal(page.el("accounts").children.length, 0);
    assert.equal(page.el("invite").disabled, true);
    assert.equal(page.el("reload").textContent, "再試行");

    const before = page.calls.length;
    await page.reload();
    page.failList(0);
    await page.reload();
    assert.deepEqual(page.calls.slice(before).map(c => c.endpoint), ["/admin/accounts", "/admin/accounts"]);
    assert.equal(page.el("invite").disabled, false);
    assert.equal(page.el("reload").textContent, "再読み込み");

    const after = page.calls.length;
    await page.reload();
    assert.deepEqual(page.calls.slice(after).map(c => c.endpoint), ["/auth/me", "/admin/accounts"]);
});

for (const [label, account] of [["権限喪失", { isGlobalAdmin: false }], ["別本人",
    { authUserId: "22222222-2222-4222-8222-222222222222" }], ["同じAdmin", {}]])
    test(`一覧の403は本人確認に戻し、確定の結果で復帰先を決める：${label}`, async () => {
        const page = await browser([row("target")]);
        page.failList(503);
        await page.reload();
        const refused = page.calls.length;
        page.failList(403);
        await page.reload();
        assert.deepEqual(page.calls.slice(refused).map(c => c.endpoint), ["/admin/accounts"]);
        assert.deepEqual(page.navigations, []);
        const before = page.calls.length;
        page.failList(0);
        page.setIdentity(200, account);
        await page.reload();
        const same = label === "同じAdmin";
        assert.deepEqual(page.calls.slice(before).map(c => c.endpoint), same ? ["/auth/me", "/admin/accounts"] : ["/auth/me"]);
        assert.deepEqual(page.navigations, same ? [] : ["/auth/login?settings"]);
        assert.equal(page.el("invite").disabled, !same);
    });

test("本人情報の失敗を挟んでも旧本人を比較し、別Adminなら一覧を取得しない", async () => {
    const page = await browser([row("target")]);
    page.setIdentity(503);
    await page.reload();
    assert.equal(page.el("invite").disabled, true);
    assert.deepEqual(page.navigations, []);
    const before = page.calls.length;
    page.setIdentity(200, { authUserId: "22222222-2222-4222-8222-222222222222" });
    await page.reload();
    assert.deepEqual(page.calls.slice(before).map(c => c.endpoint), ["/auth/me"]);
    assert.deepEqual(page.navigations, ["/auth/login?settings"]);
});

test("一覧だけの再試行は書込前の本人確認を省略せず、別Adminへ旧操作を引き継がない", async () => {
    const page = await browser([row("target")]);
    page.failList(503);
    await page.reload();
    page.failList(0);
    page.setIdentity(200, { authUserId: "22222222-2222-4222-8222-222222222222" });
    await page.reload();
    page.open();
    page.el("note").value = "旧入力";
    const before = page.calls.length;
    await page.submit();
    assert.deepEqual(page.calls.slice(before).map(c => c.endpoint), ["/auth/me"]);
    assert.deepEqual(page.navigations, ["/auth/login?settings"]);
    assert.equal(page.el("note").value, "");
    assert.equal(page.el("operation").open, false);
    assert.equal(page.count(), 0);
});

for (const [header, expected] of [["11", /11秒/], [undefined, /時間をおいて/], ["1.5", /時間をおいて/]])
    test(`管理書込429は確定した待ち時間のみを示し、自動再送しない：${header}`, async () => {
        const page = await browser();
        page.open();
        page.el("note").value = "保持するメモ";
        page.failRate(header);
        await page.submit();
        assert.match(page.el("dialog-message").textContent, expected);
        assert.equal(page.el("note").value, "保持するメモ");
        assert.equal(page.calls.filter(c => c.method === "POST" && c.endpoint === "/admin/accounts").length, 1);
        assert.equal(page.count(), 0);
    });

test("別本人の確定は結果不明の招待の入力と離脱保護を破棄し、旧要求は再送しない", async () => {
    const page = await browser();
    page.open();
    page.el("note").value = "結果不明の入力";
    page.loseResponse();
    await page.submit();
    assert.equal(page.departureWarning(), true);
    page.setIdentity(200, { authUserId: "22222222-2222-4222-8222-222222222222" });
    const before = page.calls.length;
    await page.submit();
    assert.deepEqual(page.calls.slice(before).map(c => c.endpoint), ["/auth/me"]);
    assert.deepEqual(page.navigations, ["/auth/login?settings"]);
    assert.equal(page.departureWarning(), false);
    assert.equal(page.el("note").value, "");
    assert.equal(page.el("operation").open, false);
    assert.equal(page.el("invitation-url").value, "");
    assert.equal(page.count(), 1);
});

test("先行の招待結果不明と429の待ち時間を合わせて案内し、同じ要求を保持する", async () => {
    const page = await browser();
    page.open();
    page.el("note").value = "送付先";
    page.loseResponse();
    await page.submit();
    page.failRate("7");
    await page.submit();
    assert.match(page.el("dialog-message").textContent, /結果は未確定.*7秒/);
    assert.equal(page.departureWarning(), true);
    assert.equal(page.el("note").readOnly, true);
    const writes = page.calls.filter(c => c.method === "POST" && c.endpoint === "/admin/accounts");
    assert.equal(writes.length, 2);
    assert.equal(writes[0].key, writes[1].key);
    assert.equal(writes[0].rawBody, writes[1].rawBody);
});

for (const status of [401, 403]) test(`書込成功後の一覧再取得の拒否は成功表示を保ち設定への導線にフォーカスする：${status}`, async () => {
    const page = await browser([row("target", "active", "元のメモ")]);
    page.action("target", "メモ編集");
    page.el("note").value = "更新後のメモ";
    page.failList(status);
    await page.submit();
    assert.match(page.el("message").textContent, status === 401 ? /ログインが失効/ : /一覧を取得できません/);
    assert.equal(page.focused(), page.el("account-settings"));
    assert.equal(page.el("accounts").children.length, 0);
    assert.equal(page.el("invite").disabled, true);
    assert.match(page.el("message").textContent, /メモを保存しました/);
    assert.equal(page.el("operation").open, false);
    assert.equal(page.rows[0].adminNote, "更新後のメモ");
    assert.equal(page.calls.filter(c => c.method === "PATCH").length, 1);
});

test("取消成功後の一覧取得に失敗しても明示再試行では一覧だけを取得する", async () => {
    const page = await browser([row("target", "invited")]);
    page.action("target", "取消");
    page.failList(503);
    await page.submit();

    const listAndCancel = () => page.calls
        .filter(call => call.endpoint === "/admin/accounts" || call.endpoint === `/admin/accounts/${testId("target")}/enrollment-invitation`)
        .map(call => call.method);
    assert.deepEqual(listAndCancel(), ["GET", "DELETE", "GET"]);
    assert.match(page.el("message").textContent, /招待を取り消しました.*一覧を取得できません/);
    assert.equal(page.el("invite").disabled, true);
    assert.equal(page.el("operation").open, false);
    assert.equal(page.focused(), page.el("reload"));
    page.failList(0);
    const beforeRetry = page.calls.length;
    await page.reload();
    assert.deepEqual(page.calls.slice(beforeRetry).map(c => c.endpoint), ["/admin/accounts"]);
    assert.deepEqual(listAndCancel(), ["GET", "DELETE", "GET", "GET"]);
    assert.equal(page.el("invite").disabled, false);
});

for (const [action, next] of [["メモ編集", "メモ編集"], ["取消", "再発行"]]) test(`成功後の一覧で同じ対象にフォーカスを戻す：${action}`, async () => {
    const page = await browser([row("other", "invited"), row("target", "invited", "対象")]);
    const actions = () => page.displayedRow("target").children.at(-1).children;
    const before = actions().find(button => button.textContent === action);
    page.action("target", action);
    await page.submit();
    const after = actions().find(button => button.textContent === next);
    assert.notEqual(after, before);
    assert.equal(after.disabled, false);
    assert.equal(page.focused(), after);
});

test("書込後の一覧取得が遅くても、先に移したフォーカスを奪わない", async () => {
    let resolveList;
    const page = await browser([row("target", "invited")], { waitFor(endpoint, options) {
        if (endpoint === "/admin/accounts" && !options.method && resolveList !== undefined)
            return new Promise(resolve => { resolveList = resolve; });
    } });
    page.action("target", "メモ編集");
    resolveList = null;
    const save = page.submit();
    await flush();
    assert.equal(page.el("operation").open, false);
    page.el("account-settings").focus();
    resolveList({ status: 200, json: async () => page.rows });
    await save;
    assert.equal(page.focused(), page.el("account-settings"));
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
        const target = reissue ? `/admin/accounts/${testId("target")}/enrollment-invitation` : "/admin/accounts";
        assert.deepEqual(page.calls.slice(before).map(call => [call.method, call.endpoint]), [
            ["GET", "/auth/me"], ["GET", "/auth/csrf"], ["POST", target], ["GET", "/admin/accounts"]
        ]);
        assert.equal(page.rows.length, 1);
        assert.equal(page.el("accounts").children.length, 0);
        assert.equal(page.el("invite").disabled, true);
        assert.match(page.el("message").textContent, /操作は成功しました/);
        assert.equal(page.el("issued").hidden, denied);
        assert.equal(page.el("invitation-url").value, denied ? "" : url);
        assert.equal(page.el("invitation-expiration").textContent, denied ? "" : "有効期限：" + new Date(expiration).toLocaleString());

        const notice = page.el("dialog-message").textContent;
        await page.el("copy").listeners.click();
        assert.deepEqual(page.copies, denied ? [] : [url]);
        assert.match(notice, denied ? /招待は発行済み/ : /発行しました/);
    });
}

test("再発行と取消は対象確認後だけ実行し、取消でも一覧のアカウントは残す", async () => {
    const page = await browser([row("target", "invited", "招待先")]);
    page.action("target", "再発行"); assert.ok(page.el("target").textContent.includes(testId("target")));
    assert.equal(page.calls.filter(c => c.method === "POST").length, 0); page.close();
    page.action("target", "再発行"); await page.submit(); assert.equal(page.el("invitation-url").value, url); page.close();
    page.action("target", "取消"); await page.submit(); assert.equal(page.el("invitation-url").value, "");
    assert.equal(page.rows.length, 1); assert.equal(page.calls.filter(c => c.method === "DELETE").length, 1);
});

test("100文字超のメモは画面内に表示し送信しない", async () => {
    const page = await browser(); page.open(); page.el("note").value = "あ".repeat(101); await page.submit();
    assert.equal(page.count(), 0);
    assert.match(page.el("note-error").textContent, /100文字/);
    assert.equal(page.el("note").ariaInvalid, "true");
    assert.equal(page.el("note").focused, true);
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
    assert.equal(page.el("invitation-expiration").textContent, "");
    assert.deepEqual(page.el("accounts").children, []);
    await page.el("copy").listeners.click();
    assert.deepEqual(page.copies, []);
    page.setIdentity(200, { isGlobalAdmin: false });
    const length = page.calls.length;
    await page.pageshow(true);
    assert.deepEqual(page.calls.slice(length).map(c => c.endpoint), ["/auth/me"]);
    assert.deepEqual(page.navigations, ["/auth/login?settings"]);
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

for (const [label, bad] of [
    ["不正なUUID", { authUserId: "invalid" }],
    ["本人名欠落", { displayName: undefined }],
    ["登録前なのに本人名あり", { displayName: "表示名" }],
    ["誤った有効状態", { isEnabled: true }],
    ["メモの型不正", { adminNote: 123 }],
    ["権限の型不正", { isGlobalAdmin: "true" }],
    ["未知の登録状態", { registrationStatus: "__proto__" }],
    ["期限欠落", { invitationExpiresAtUtc: undefined }],
    ["存在しない暦日", { invitationExpiresAtUtc: "2026-02-30T00:00:00Z" }],
    ["UTCではない期限", { invitationExpiresAtUtc: "2026-12-15T09:00:00+09:00" }],
    ["重複ID", { authUserId: testId("other") }]
]) test(`管理一覧の異常を部分採用せず再取得を待つ：${label}`, async () => {
    const rows = [row("other"), row("target", "invited")];
    const page = await browser(rows);
    assert.equal(page.el("accounts").children.length, 2);
    Object.assign(rows[1], bad);
    await page.reload();
    assert.equal(page.el("accounts").children.length, 0);
    assert.equal(page.el("invite").disabled, true);
    assert.match(page.el("message").textContent, /一覧を取得できません/);
    Object.assign(rows[1], row("target", "invited"), { unknown: "ignored", invitationExpiresAtUtc: "2026-12-15T00:00:00.1+00:00" });
    await page.reload();
    assert.equal(page.el("accounts").children.length, 2);
    assert.equal(page.el("invite").disabled, false);
});

test("停止中の空白名は受理し、型不正と利用中の空白名は採用しない", async () => {
    const rows = [row("other"), row("target", "suspended", "対象", "　 ")];
    const page = await browser(rows);
    assert.equal(page.el("accounts").children.length, 2);
    assert.equal(page.displayedRow("target").children[3].textContent, "停止中");
    rows[1].displayName = null;
    await page.reload();
    assert.equal(page.el("accounts").children.length, 0);
    Object.assign(rows[1], { registrationStatus: "active", isEnabled: true, displayName: "　 " });
    await page.reload();
    assert.equal(page.el("accounts").children.length, 0);
});

for (const state of ["invited", "active", "missing", "read failed"]) test(`同一作成再送後は最新の対象だけ案内する：${state}`, async () => {
    const page = await browser();
    page.open();
    page.loseResponse();
    await page.submit();
    if (state === "active") Object.assign(page.rows[0], row(page.rows[0].authUserId, "active", null, "登録した本人"));
    if (state === "missing") page.rows.splice(0);
    if (state === "read failed") page.failList(503);
    await page.submit();
    assert.equal(page.count(), 1);
    assert.match(page.el("dialog-message").textContent, /作成済み/);
    assert.equal(page.el("issued").hidden, true);
    assert.equal(page.el("invitation-url").value, "");
    assert.equal(page.el("invitation-expiration").textContent, "");
    assert.equal(page.el("dialog-message").textContent.includes("［再発行］"), state === "invited");
    const badges = () => page.el("accounts").children.flatMap(tr => tr.children).filter(cell => cell.textContent.includes("（作成済み）"));
    assert.equal(badges().length, state === "invited" || state === "active" ? 1 : 0);
    if (state === "read failed") assert.match(page.el("message").textContent, /成功しました.*一覧を取得できません/);
    page.close();
    page.failList(0);
    await page.reload();
    assert.equal(badges().length, 0);
    assert.equal(page.calls.filter(call => call.endpoint === "/admin/accounts" && call.method === "POST").length, 2);
});

for (const [label, link] of [
    ["ルート相対", url.replace("https://monetail.example.test", "")],
    ["スキーム相対", url.replace("https:", "")],
    ["スラッシュ欠落", url.replace("https://", "https:/")],
    ["検索クエリ", url.replace("#token=", "?extra=1#token=")],
    ["別Origin", url.replace("monetail.example.test", "other.example.test")],
    ["認証情報付き", url.replace("https://", "https://user@")],
    ["空の認証情報付き", url.replace("https://", "https://@")],
    ["余分なパディング", url + "="],
    ["末尾の余分な改行", url + "\n"],
    ["31バイト", url.replace(dummyToken, Buffer.alloc(31, 19).toString("base64url"))],
    ["33バイト", url.replace(dummyToken, Buffer.alloc(33, 19).toString("base64url"))],
    // 固定ダミーの末尾MをNにすると、同じ32バイトに復元されるが未使用ビットが非ゼロになる。
    ["43文字の非正規表現", url.slice(0, -1) + "N"]
]) test(`新規招待と再発行は契約外のURLを表示しない：${label}`, async () => {
    const page = await browser([row("target", "invited")]);
    page.open();
    page.el("note").value = "送付先";
    page.invalidCreation(201, { authUserId: testId("created"), enrollmentUrl: link, expiresAtUtc: expiration });
    await page.submit();
    assert.equal(page.el("invitation-url").value, "");
    assert.equal(page.el("issued").hidden, true);
    const creates = () => page.calls.filter(c => c.method === "POST" && c.endpoint === "/admin/accounts");
    assert.equal(creates().length, 1);
    assert.equal(page.el("confirm").textContent, "同じ内容で再試行");
    await page.submit();
    assert.equal(creates().length, 2);
    assert.deepEqual(creates()[0], creates()[1]);

    // 不明な再発行は同一要求の自動再送も、一覧の自動取得も行わない。
    page.close();
    page.action("target", "再発行");
    page.invalidReissue({ authUserId: testId("target"), enrollmentUrl: link, expiresAtUtc: expiration });
    const before = page.calls.length;
    await page.submit();
    assert.equal(page.el("invitation-url").value, "");
    assert.equal(page.el("invitation-expiration").textContent, "");
    assert.equal(page.el("operation").open, false);
    assert.match(page.el("message").textContent, /結果を確認できません/);
    assert.equal(page.calls.slice(before).filter(c => c.method === "POST").length, 1);
    assert.equal(page.calls.slice(before).some(c => c.endpoint === "/admin/accounts"), false);
});

for (const bad of [
    { authUserId: testId("other") },
    { expiresAtUtc: "2026-12-15T09:00:00+09:00" },
    { expiresAtUtc: "2026-02-30T00:00:00Z" }
]) test(`再発行応答が不正なら発行結果を表示しない：${Object.keys(bad)[0]}`, async () => {
    const page = await browser([row("target", "invited")]);
    page.action("target", "再発行");
    page.invalidReissue({ authUserId: testId("target"), enrollmentUrl: url, expiresAtUtc: expiration, ...bad });
    await page.submit();
    assert.equal(page.el("operation").open, false);
    assert.equal(page.el("invitation-url").value, "");
    assert.equal(page.el("invitation-expiration").textContent, "");
    assert.match(page.el("message").textContent, /結果を確認できません/);
    assert.equal(page.calls.filter(call => call.endpoint === "/admin/accounts" && call.method === "GET").length, 1);
});

for (const [messages, field] of [[["invalid"], true], [["invalid", null], false]]) test(`招待先メモのサーバー400を欄別と共通に分ける：${field}`, async () => {
    const page = await browser([row("target", "active", "旧メモ")]);
    page.action("target", "メモ編集");
    const input = page.el("note");
    input.value = "変更案";
    input.focused = false;
    page.failNote(messages);
    await page.submit();
    assert.equal(page.rows[0].adminNote, "旧メモ");
    assert.equal(page.el("operation").open, true);
    assert.equal(input.value, "変更案");
    assert.equal(page.el("note-error").hidden, !field);
    assert.equal(input.ariaInvalid, field ? "true" : null);
    assert.equal(input.focused, field);
    assert.equal(page.el("dialog-message").textContent === "", field);
});

test("招待結果不明の確認を開いたまま離脱しても入力・要求ID・離脱確認を復元しない", async () => {
    const page = await browser();
    page.open();
    page.el("note").value = "離脱前の入力";
    page.loseResponse();
    await page.submit();
    const before = page.calls.length;
    page.close();
    assert.equal(page.el("discard-creation").open, true);
    assert.equal(page.departureWarning(), true);
    page.pagehide();
    assert.equal(page.el("discard-creation").open, false);
    assert.equal(page.el("operation").open, false);
    assert.equal(page.departureWarning(), false);
    await page.pageshow(true);
    assert.equal(page.el("note").value, "");
    assert.equal(page.calls.slice(before).some(call => call.method === "POST"), false);
});
