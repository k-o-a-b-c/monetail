"use strict";
const test = require("node:test"), assert = require("node:assert/strict"), vm = require("node:vm"), fs = require("node:fs"), path = require("node:path");
const { PublicKeyCredential, assertionCredential } = require("./webauthn-fixture.js");
const pages = path.resolve(__dirname, "../../src/Monetail.Authentication/Pages");
function browser({ onlyOne = false, failRename = 0, cancelVerification = false, cancelCreation = false, stale = false, afterRefusal, failDelete = false, beforeWrite, waitFor,
    initialKeys, maximum = 20, afterAdd, addOptionsStatus = 200, nameErrors } = {}) {
    const all = [], elements = new Map(), calls = [];
    let gets = 0, meStatus = 200, listStatus = 200;
    const account = { authUserId: "11111111-1111-4111-8111-111111111111", displayName: "本人", isGlobalAdmin: false,
        expiresAtUtc: "2030-01-01T00:00:00Z", verifiedAtUtc: new Date(Date.now() - (stale ? 360000 : 0)).toISOString() };
    const keys = initialKeys ?? [{ id: "AQID", name: "Windows Hello", createdAtUtc: "2026-01-01T00:00:00Z" },
        { id: "BAUG", name: "パスキー", createdAtUtc: "2026-01-02T00:00:00Z" }].slice(0, onlyOne ? 1 : 2);
    const buttons = new Set(["login", "logout", "retry", "add-passkey", "passkey-name-cancel"]);
    function node(tag = "", id = "") {
        const n = { tag, id, hidden: false, disabled: false, value: "", textContent: "", dataset: {}, listeners: {}, children: [], open: false,
            focus() { this.focused = !this.disabled; }, addEventListener(event, action) { this.listeners[event] = action; },
            replaceChildren() { this.children = []; }, append(...items) { this.children.push(...items); },
            showModal() { this.open = true; }, close() { this.open = false; this.listeners.close?.(); } };
        all.push(n); return n;
    }
    function element(id) { if (!elements.has(id)) elements.set(id, node(buttons.has(id) ? "button" : "", id)); return elements.get(id); }
    element("passkeys").dataset.maximumPasskeys = String(maximum);
    const response = (status, value, headers) => ({ status, ok: status >= 200 && status < 300, headers, json: async () => value });
    const window = { isSecureContext: true, PublicKeyCredential, confirm: () => true,
        addEventListener(name, action) { this[name] = action; } };
    const context = vm.createContext({ window, document: { getElementById: element, createElement: node,
        querySelectorAll: () => all.filter(n => n.tag === "button") },
        location: { origin: "https://monetail.example.test", search: "", assign() {} }, URL, URLSearchParams, Uint8Array, atob, btoa, Intl, AbortController,
        navigator: { credentials: {
            async create({ publicKey }) {
                assert.deepEqual([...new Uint8Array(publicKey.challenge)], [251, 255]);
                assert.deepEqual([...new Uint8Array(publicKey.user.id)], [1, 2, 3]);
                assert.deepEqual([...new Uint8Array(publicKey.excludeCredentials[0].id)], [1, 2, 3]);
                if (cancelCreation) return null;
                return { toJSON: () => ({ id: "-_8", rawId: "-_8", type: "public-key",
                    response: { clientDataJSON: "AQID", attestationObject: "-_8", transports: [] },
                    clientExtensionResults: { credProps: { rk: true } } }) };
            },
            async get() {
                gets++;
                if (cancelVerification) throw { name: "NotAllowedError" };
                return assertionCredential();
            }
        } },
        async fetch(url, options) {
            calls.push({ url, ...options, body: options?.body && JSON.parse(options.body) });
            const deferred = waitFor?.(url, options.signal);
            if (deferred) return deferred;
            if (url === "/auth/me") {
                assert.equal(options?.headers?.Authorization, undefined);
                return response(meStatus, account);
            }
            if (url === "/auth/passkeys") return response(listStatus, keys.map(k => ({ ...k })));
            if (url === "/auth/passkeys/options") return response(addOptionsStatus, {
                challenge: "-_8", user: { id: "AQID" }, excludeCredentials: [{ id: "AQID", type: "public-key" }]
            });
            if (url === "/auth/passkeys/verify") {
                if (afterAdd) keys.push(afterAdd);
                return response(204, null);
            }
            if (url === "/auth/csrf") return response(200, { token: "synthetic-token" });
            if (url === "/auth/reauthentication/options") return response(200, { challenge: "AQID", allowCredentials: [] });
            if (url === "/auth/reauthentication/verify") {
                account.verifiedAtUtc = new Date().toISOString();
                return response(204);
            }
            if (options?.method === "DELETE" && failDelete) throw new TypeError("response lost");
            if (options?.method === "PATCH") {
                if (beforeWrite) await beforeWrite;
                assert.equal(options.headers["X-CSRF-TOKEN"], "synthetic-token");
                assert.equal(options.credentials, "same-origin");
                if (failRename) {
                    const status = failRename;
                    failRename = 0;
                    if (afterRefusal) { meStatus = afterRefusal.status; Object.assign(account, afterRefusal.account); }
                    if (nameErrors !== undefined) return response(status, { type: "about:blank", status, title: "Bad Request",
                        errors: { name: nameErrors } }, { get: () => "application/problem+json; charset=utf-8" });
                    return response(status, {});
                }
                keys.find(k => url.endsWith(k.id)).name = JSON.parse(options.body).name;
                return response(204, null);
            }
            throw new Error("Unexpected request: " + url);
        } });
    for (const file of ["PasskeyClient.js", "Login.js"]) vm.runInContext(fs.readFileSync(path.join(pages, file), "utf8"), context, { filename: file });
    return { element, keys, calls, gets: () => gets,
        pagehide: () => window.pagehide({ persisted: true }), pageshow: persisted => window.pageshow({ persisted }),
        setListStatus(status) { listStatus = status; },
        setAccount(fields) { Object.assign(account, fields); },
        remove: () => element("passkey-list").children[0].children.find(n => n.textContent.startsWith("削除して")).listeners.click(),
        rename: () => element("passkey-list").children[0].children.find(n => n.textContent === "名前変更").listeners.click(),
        save: () => element("passkey-name-form").listeners.submit({ preventDefault() {} }),
        settled: () => new Promise(setImmediate) };
}

test("鍵追加は共通変換した資格情報を既存の形式で送信する", async () => {
    const page = browser();
    await page.settled();
    await page.element("add-passkey").listeners.click();
    const verify = page.calls.find(c => c.url === "/auth/passkeys/verify");
    assert.equal(verify.headers["X-CSRF-TOKEN"], "synthetic-token");
    assert.deepEqual(verify.body, { credential: {
        id: "-_8", rawId: "-_8", type: "public-key",
        response: { clientDataJSON: "AQID", attestationObject: "-_8", transports: [] },
        clientExtensionResults: { credProps: { rk: true } }
    } });
    assert.match(page.element("message").textContent, /パスキーを追加しました/);
    assert.equal(page.element("session-expiry").textContent, `ログイン期限: ${new Date("2030-01-01T00:00:00Z").toLocaleString()}`);
});

test("鍵追加を中止した場合は完了要求を送信しない", async () => {
    const page = browser({ cancelCreation: true });
    await page.settled();
    await page.element("add-passkey").listeners.click();
    assert.equal(page.calls.some(c => c.url === "/auth/passkeys/verify"), false);
    assert.match(page.element("message").textContent, /追加を中止/);
    assert.equal(page.element("add-passkey").disabled, false);
});

test("最後のパスキーも名前変更可能で、現在名を初期表示しTrim後PATCHする", async () => {
    const page = browser({ onlyOne: true }); await page.settled();
    const row = page.element("passkey-list").children[0];
    assert.equal(row.children.find(n => n.textContent === "名前変更").disabled, false);
    assert.equal(row.children.find(n => n.textContent.startsWith("削除して")).disabled, true);
    assert.equal(page.element("passkey-count").textContent, "登録済み：1 / 20");
    assert.equal(page.element("last-passkey-reason").hidden, false);
    page.rename(); assert.equal(page.element("passkey-name").value, "Windows Hello");
    page.element("passkey-name").value = "  自宅のキー  "; await page.save();
    assert.equal(page.keys[0].name, "自宅のキー");
    const call = page.calls.find(c => c.method === "PATCH"); assert.deepEqual(call.body, { name: "自宅のキー" });
    assert.equal(call.url, "/auth/passkeys/AQID"); assert.equal(page.element("passkey-name-dialog").open, false);
    assert.equal(page.gets(), 0);
});
for (const status of [401, 403]) test(`保存後の鍵一覧の拒否は追加の本人照会・再送をしない:${status}`, async () => {
    const page = browser();
    await page.settled();
    page.rename();
    page.element("passkey-name").value = "新しい名前";
    page.setListStatus(status);
    const before = page.calls.length;
    await page.save();
    const calls = page.calls.slice(before);
    assert.equal(calls.filter(call => call.url === "/auth/me").length, 1);
    assert.equal(calls.filter(call => call.method === "PATCH").length, 1);
    assert.equal(page.element("passkey-list").children.length, 0);
    assert.equal(page.element("retry").hidden, status === 401);
    assert.equal(page.element("session-expiry").textContent !== "", status !== 401);
    assert.equal(page.keys[0].name, "新しい名前");
});

for (const value of ["  ", "あ".repeat(101), "😀".repeat(51)]) test(`名前不正は送信せず入力保持:${value.length}`, async () => {
    const page = browser(); await page.settled(); page.rename(); page.element("passkey-name").value = value;
    const before = page.calls.length;
    await page.save();
    assert.match(page.element("passkey-name-error").textContent, /100文字/);
    assert.equal(page.element("passkey-name-error").hidden, false);
    assert.equal(page.element("passkey-name").ariaInvalid, "true");
    assert.equal(page.element("passkey-name").focused, true);
    assert.equal(page.element("passkey-name").value, value);
    assert.equal(page.calls.length, before);
});
test("本人確認期限切れは名前を保持し、同じダイアログで再確認後に明示保存できる", async () => {
    const page = browser({ failRename: 403, afterRefusal: { status: 200,
        account: { verifiedAtUtc: new Date(Date.now() - 360000).toISOString() } } });
    await page.settled(); page.rename(); page.element("passkey-name").value = "入力を保持";
    await page.save(); assert.ok(page.element("passkey-name-message").textContent.includes("本人確認"));
    assert.equal(page.element("passkey-name").value, "入力を保持"); assert.equal(page.gets(), 1);
    assert.equal(page.calls.filter(c => c.method === "PATCH").length, 1);
    await page.save(); assert.equal(page.keys[0].name, "入力を保持");
});
for (const [label, state, closes] of [
    ["ログインが失効", { status: 401 }, true],
    ["アカウントが変わった", { status: 200, account: { authUserId: "22222222-2222-4222-8222-222222222222" } }, true],
    ["現在の状態では", { status: 200 }, false],
    ["現在の認証状態を取得できません", { status: 503 }, true]
]) test(`鍵の名前保存で403の復帰を判定する:${label}`, async () => {
    const page = browser({ failRename: 403, afterRefusal: state });
    await page.settled();
    page.rename();
    page.element("passkey-name").value = "未保存";
    await page.save();
    assert.ok(page.element(closes ? "message" : "passkey-name-message").textContent.includes(label));
    assert.equal(page.element("passkey-name-dialog").open, !closes);
    assert.equal(page.element("passkey-name").value, closes ? "" : "未保存");
    assert.equal(page.calls.filter(c => c.method === "PATCH").length, 1);
    assert.equal(page.gets(), 0);
});

for (const status of [400, 401, 404, 500, 503]) test(`名前保存の拒否・結果不明からの復旧:${status}`, async () => {
    const page = browser({ failRename: status }); await page.settled(); page.rename(); page.element("passkey-name").value = "未保存";
    await page.save();
    assert.equal(page.element("passkey-name").value, status === 400 ? "未保存" : "");
    assert.equal(page.element("passkey-name-dialog").open, status === 400);
    assert.equal(page.calls.filter(c => c.method === "PATCH").length, 1);
    assert.equal(page.keys[0].name, "Windows Hello");
    assert.equal(page.calls.filter(c => c.url === "/auth/passkeys").length, 1);
    if (status === 404 || status === 500 || status === 503) {
        assert.equal(page.element("retry").hidden, false);
        const before = page.calls.length;
        await page.element("retry").listeners.click();
        assert.deepEqual(page.calls.slice(before).map(c => c.url), ["/auth/me", "/auth/passkeys"]);
        assert.equal(page.element("retry").hidden, true);
    }
});

test("キャンセルと本人確認中止は保存しない", async () => {
    const page = browser({ cancelVerification: true, stale: true }); await page.settled(); page.rename(); page.element("passkey-name").value = "残す";
    await page.save(); assert.equal(page.element("passkey-name").value, "残す");
    await page.element("passkey-name-cancel").listeners.click(); assert.equal(page.element("passkey-name-dialog").open, false);
    assert.equal(page.calls.filter(c => c.method === "PATCH").length, 0);
});


test("削除結果不明はログアウトを停止し、明示再試行だけで本人と一覧を取得する", async () => {
    const page = browser({ failDelete: true });
    await page.settled(); page.remove(); await page.save();
    assert.equal(page.element("passkey-name-dialog").open, false);
    assert.equal(page.element("logout").hidden, true);
    assert.equal(page.element("account-management").hidden, true);
    const before = page.calls.length;
    await page.element("logout").listeners.click();
    assert.equal(page.calls.length, before);
    await page.element("retry").listeners.click();
    assert.deepEqual(page.calls.slice(before).map(c => c.url), ["/auth/me", "/auth/passkeys"]);
    assert.equal(page.calls.filter(c => c.method === "DELETE").length, 1);
});

test("遅延した書込中は後続の保存・ログアウトを開始しない", async () => {
    let finish;
    const page = browser({ beforeWrite: new Promise(resolve => { finish = resolve; }) });
    await page.settled(); page.rename(); page.element("passkey-name").value = "先行の名前";
    const first = page.save();
    await page.settled();
    page.element("passkey-name").value = "後続の名前";
    await page.save();
    await page.element("logout").listeners.click();
    finish();
    await first;
    assert.equal(page.keys[0].name, "先行の名前");
    assert.equal(page.calls.filter(c => c.method === "PATCH").length, 1);
    assert.equal(page.calls.some(c => c.url === "/auth/logout"), false);
});

for (const listFailed of [false, true]) test(`鍵一覧の再試行で別本人の表示と鍵を揃える:${listFailed}`, async () => {
    const page = browser({ failRename: listFailed ? 0 : 404 });
    await page.settled();
    page.rename(); page.element("passkey-name").value = "旧本人の入力";
    if (listFailed) page.setListStatus(503);
    await page.save();
    assert.equal(page.element("retry").hidden, false);
    page.setAccount({ authUserId: "22222222-2222-4222-8222-222222222222", displayName: "新しい本人", isGlobalAdmin: true });
    page.keys.splice(0, page.keys.length, { id: "Bw", name: "新しい鍵", createdAtUtc: "2026-01-01T00:00:00Z" });
    page.setListStatus(200);
    const before = page.calls.length;
    await page.element("retry").listeners.click();
    assert.match(page.element("person").textContent, /新しい本人/);
    assert.equal(page.element("account-management").hidden, false);
    assert.equal(page.element("passkey-name-dialog").open, false);
    assert.equal(page.element("passkey-name").value, "");
    assert.match(page.element("passkey-list").children[0].children[0].textContent, /新しい鍵/);
    assert.deepEqual(page.calls.slice(before).map(c => c.url), ["/auth/me", "/auth/passkeys"]);
});

test("戻ったアカウント設定は履歴に残る一覧と編集を破棄し、遅い旧応答を新しい本人に表示しない", async () => {
    let staleSignal, release;
    const stale = new Promise(resolve => { release = resolve; });
    let listReads = 0;
    const page = browser({ waitFor(url, signal) {
        if (url !== "/auth/passkeys" || ++listReads !== 2) return;
        staleSignal = signal;
        return stale;
    } });
    await page.settled();
    page.rename();
    page.element("passkey-name").value = "前のアカウントの入力";
    const old = page.save();
    await page.settled();
    assert.equal(listReads, 2);
    page.pagehide();
    assert.equal(page.element("session-expiry").textContent, "");
    assert.equal(page.element("passkey-name-dialog").open, false);
    assert.equal(page.element("passkey-name").value, "");
    assert.deepEqual(page.element("passkey-list").children, []);
    assert.equal(page.element("add-passkey").disabled, true);
    assert.ok(staleSignal.aborted);
    page.setAccount({ authUserId: "22222222-2222-4222-8222-222222222222", displayName: "新しい本人", expiresAtUtc: "2031-01-01T00:00:00Z" });
    page.keys.splice(0, page.keys.length, { id: "Bw", name: "新しい鍵", createdAtUtc: "2026-01-01T00:00:00+00:00" });
    await page.pageshow(true);
    assert.match(page.element("person").textContent, /新しい本人/);
    assert.equal(page.element("session-expiry").textContent, `ログイン期限: ${new Date("2031-01-01T00:00:00Z").toLocaleString()}`);
    const fresh = page.element("passkey-list").children[0];
    assert.match(fresh.children[0].textContent, /新しい鍵/);
    assert.equal(page.element("passkey-count").textContent, "登録済み：1 / 20");
    release({ status: 200, json: async () => [{ id: "Cw", name: "以前の鍵", createdAtUtc: "2026-01-01T00:00:00Z" }] });
    await old;
    assert.equal(page.element("passkey-list").children[0], fresh);
    assert.equal(page.element("passkey-count").textContent, "登録済み：1 / 20");
    assert.equal(page.calls.filter(c => c.method === "PATCH").length, 1);
});

const testKey = index => ({
    id: Buffer.from([index + 1]).toString("base64url"), name: `鍵 ${index + 1}`, createdAtUtc: "2026-01-01T00:00:00Z"
});

test("上限はHTMLの値を使い、上限でも改名・削除は有効", async () => {
    const page = browser({ maximum: 2 });
    await page.settled();
    assert.equal(page.element("passkey-count").textContent, "登録済み：2 / 2");
    assert.equal(page.element("last-passkey-reason").hidden, true);
    assert.equal(page.element("add-passkey").disabled, true);
    assert.equal(page.element("passkey-list").children[0].children[1].disabled, false);
    assert.equal(page.element("passkey-list").children[0].children[2].disabled, false);
    const before = page.calls.length;
    await page.element("add-passkey").listeners.click();
    assert.equal(page.calls.length, before);
});

test("19本から追加成功後の最新一覧が20本なら追加だけを無効にする", async () => {
    const page = browser({ initialKeys: Array.from({ length: 19 }, (_, index) => testKey(index)), afterAdd: testKey(19) });
    await page.settled();
    assert.equal(page.element("passkey-count").textContent, "登録済み：19 / 20");
    assert.equal(page.element("add-passkey").disabled, false);
    await page.element("add-passkey").listeners.click();
    assert.equal(page.element("passkey-count").textContent, "登録済み：20 / 20");
    assert.equal(page.element("add-passkey").disabled, true);
    assert.equal(page.element("passkey-list").children[19].children[1].disabled, false);
    assert.equal(page.element("passkey-list").children[19].children[2].disabled, false);
});

test("表示後に別タブが上限へ達した場合は拒否を維持し、一覧は明示再試行だけで更新する", async () => {
    const page = browser({ initialKeys: Array.from({ length: 19 }, (_, index) => testKey(index)), addOptionsStatus: 409 });
    await page.settled();
    page.keys.push(testKey(19));
    const before = page.calls.length;
    await page.element("add-passkey").listeners.click();
    assert.deepEqual(page.calls.slice(before).map(c => c.url), ["/auth/me", "/auth/csrf", "/auth/passkeys/options"]);
    assert.equal(page.element("passkey-count").hidden, true);
    assert.equal(page.element("retry").hidden, false);
    await page.element("retry").listeners.click();
    assert.equal(page.element("passkey-count").textContent, "登録済み：20 / 20");
    assert.equal(page.element("add-passkey").disabled, true);
});

for (const [label, payload] of [
    ["空一覧", []],
    ["配列以外", {}],
    ["上限外", Array.from({ length: 21 }, (_, index) => testKey(index))],
    ["null行", [testKey(0), null]],
    ["空ID", [testKey(0), { ...testKey(1), id: "" }]],
    ["パディング付きID", [testKey(0), { ...testKey(1), id: "Ag==" }]],
    ["非正規ID", [testKey(0), { ...testKey(1), id: "Ah" }]],
    ["1025バイトのID", [testKey(0), { ...testKey(1), id: Buffer.alloc(1025, 255).toString("base64url") }]],
    ["重複ID", [testKey(0), { ...testKey(1), id: testKey(0).id }]],
    ["名前欠落", [testKey(0), { ...testKey(1), name: undefined }]],
    ["空白名", [testKey(0), { ...testKey(1), name: "　" }]],
    ["日付欠落", [testKey(0), { ...testKey(1), createdAtUtc: undefined }]],
    ["存在しない日付", [testKey(0), { ...testKey(1), createdAtUtc: "2026-02-30T00:00:00Z" }]],
    ["UTC以外", [testKey(0), { ...testKey(1), createdAtUtc: "2026-01-01T09:00:00+09:00" }]]
]) test(`不正な一覧を部分採用せず、再取得まで操作不可：${label}`, async () => {
    let read = 0;
    const page = browser({ waitFor(path) {
        if (path === "/auth/passkeys" && ++read === 1) return { status: 200, json: async () => payload };
    } });
    await page.settled();
    assert.equal(page.element("passkey-list").children.length, 0);
    assert.equal(page.element("passkey-count").hidden, true);
    assert.equal(page.element("passkey-count").textContent, "");
    assert.equal(page.element("add-passkey").disabled, true);
    assert.equal(page.element("logout").disabled, false);
    assert.equal(page.element("retry").hidden, false);
    assert.match(page.element("message").textContent, /一覧を取得できません/);
    await page.element("retry").listeners.click();
    assert.equal(page.element("passkey-count").textContent, "登録済み：2 / 20");
    assert.equal(page.element("add-passkey").disabled, false);
});

test("有効なUTCオフセットと未知の応答キーを許容し、APIの順序を表示に保つ", async () => {
    const page = browser({ initialKeys: [
        { id: "AQ", name: "先", createdAtUtc: "2026-01-01T00:00:00.1234567+00:00", extra: "ignored" },
        { id: "Ag", name: "後", createdAtUtc: "2026-01-02T00:00:00Z" }
    ] });
    await page.settled();
    assert.equal(page.element("passkey-count").textContent, "登録済み：2 / 20");
    assert.match(page.element("passkey-list").children[0].children[0].textContent, /^先/);
    assert.match(page.element("passkey-list").children[1].children[0].textContent, /^後/);
});

test("1024バイトの正規な資格情報IDを一覧に採用する", async () => {
    const id = Buffer.alloc(1024, 255).toString("base64url");
    const page = browser({ initialKeys: [{ ...testKey(0), id }] });
    await page.settled();
    assert.equal(page.element("passkey-count").textContent, "登録済み：1 / 20");
    assert.equal(page.element("retry").hidden, true);
    page.rename();
    page.element("passkey-name").value = "入力を保持";
    await page.save();
    assert.equal(page.calls.find(call => call.method === "PATCH")?.url, "/auth/passkeys/" + id);
});

for (const [label, nameErrors, nameRejection] of [
    ["汎用400", undefined, false],
    ["有効な配列", ["invalid"], true],
    ["空配列", [], false],
    ["文字列とnullの混在", ["invalid", null], false],
    ["空文字列だけ", [""], false],
    ["空文字列と有効な説明", ["", "invalid"], true]
]) test(`改名のサーバー400を欄別と共通通知に分ける：${label}`, async () => {
    const page = browser({ failRename: 400, nameErrors });
    await page.settled();
    page.rename();
    const input = page.element("passkey-name");
    input.value = "入力を保持";
    input.focused = false;
    await page.save();
    assert.equal(page.calls.filter(call => call.method === "PATCH").length, 1);
    assert.equal(input.value, "入力を保持");
    assert.equal(page.element("passkey-name-dialog").open, true);
    assert.equal(page.element("passkey-name-error").hidden, !nameRejection);
    assert.equal(input.ariaInvalid, nameRejection ? "true" : null);
    assert.equal(input.focused, nameRejection);
    assert.equal(page.element("passkey-name-message").textContent === "", nameRejection);
    input.listeners.input();
    assert.equal(page.element("passkey-name-error").hidden, true);
    assert.equal(input.ariaInvalid, null);
});
