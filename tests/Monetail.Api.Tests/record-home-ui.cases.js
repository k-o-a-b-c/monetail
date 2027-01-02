"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const homeScript = fs.readFileSync(path.join(__dirname, "../../src/Monetail.Api/Pages/RecordHome.js"), "utf8");
const transferFields = fs.readFileSync(path.join(__dirname, "../../src/Monetail.Api/Pages/TransferFormFields.js"), "utf8");
const ledgerId = "f8888888-8888-4888-8888-888888888888";
const self = "11111111-1111-4111-8111-111111111111";
const receipt = { receiptId: self, transactionAt: "2027-01-02T12:00:00", shopName: "<店>", shopLocation: null,
    paymentMethodId: self, totalAmount: 0, memo: null, isProvisional: true };
const other = "22222222-2222-4222-8222-222222222222";
const transfer = {transferId: self, transactionAt: receipt.transactionAt, name: "<預け入れ>",
    fromPaymentMethodId: self, toPaymentMethodId: other, amount: 2147483647, memo: null};
const period = {validFrom: null, validTo: null};
const people = [{...period, personId: self, name: "太郎"}, {...period, personId: other, name: "花子"}];
const paymentMethods = [{...period, paymentMethodId: self, ownerPersonId: self, name: "現金"},
    {...period, paymentMethodId: other, ownerPersonId: other, name: "現金"}];
const flush = () => new Promise(setImmediate);
async function home({ start = "/records", role = "Admin", last = true, count = 1, failList = false, individual = {}, opened = {}, sendCreate, memberships, guardCreate, guardOpen,
    readTransfer = () => ({transfers: [transfer], nextCursor: null}) } = {}) {
    const calls = [], moves = [], handlers = {}, elements = new Map();
    const row = { ledgerId, revision: self, role, name: "家計簿", myPersonId: null };
    const account = { authUserId: self };
    const location = { assign: dest => moves.push(dest), replace: dest => moves.push(dest) };
    const setPath = p => Object.assign(location, { pathname: new URL(p, "https://example.test").pathname, search: new URL(p, "https://example.test").search });
    setPath(start);
    const node = () => ({ hidden: false, children: [], append(...items) { this.children.push(...items); },
        replaceChildren(...items) { this.children = items; }, addEventListener(event, action) { this[event] = action; } });
    const el = key => { if (!elements.has(key)) elements.set(key, node()); return elements.get(key); };
    const transportWindow = { AuthPasskeys: { isEmptyStoreFailure: async () => false } };
    vm.runInNewContext(fs.readFileSync(path.join(__dirname, "../../src/Monetail.Api/Pages/BusinessHttp.js"), "utf8"),
        { window: transportWindow, TextDecoder });
    const http = { async account() { calls.push("account"); return account; }, isId: transportWindow.BusinessHttp.isId,
        sameId: transportWindow.BusinessHttp.sameId, canonicalUuid: transportWindow.BusinessHttp.canonicalUuid, json: response => response.json(), failure: transportWindow.BusinessHttp.failure,
        async send(p, body, options) {
            if (p === "/ledgers") guardCreate?.(options.expectedAuthUserId);
            else guardOpen?.(options.expectedAuthUserId);
            calls.push("POST " + p);
            if (p === "/ledgers") {
                options.beforeSend();
                return sendCreate(body, options.key);
            }
            return Response.json(p === "/ledgers/open-last" ? { ledger: last ? row : null } : {...row, ...opened});
        },
        async get(p) {
            calls.push("GET " + p);
            if (p === "/ledgers" && memberships) return memberships();
            if (p === "/ledgers") return { orderRevision: self, ledgers: count ? [row] : [] };
            if (p.endsWith("/people")) return {people};
            if (p.endsWith("/payment-methods")) return {paymentMethods};
            if (p.includes("transfers?month=")) return readTransfer();
            if (p.includes("receipts?month=")) {
                if (failList) { failList = false; throw Error("一時失敗"); }
                return { receipts: p.endsWith("2027-01") ? [receipt] : [], nextCursor: null };
            }
            return {...row, ...individual};
        } };
    const lifetime = new AbortController();
    const context = vm.createContext({ window: { BusinessHttp: http, AuthPasskeys: { normalizeSavedText: value => value.trim(), signIn: async () => {},
        pageLifetime(hide, restore) {
        Object.assign(handlers, { hide, restore }); return () => lifetime.signal;
    } } }, document: { getElementById: el, createElement: node, createDocumentFragment: node }, location, URLSearchParams, URL, crypto,
        history: { replaceState(_a, _b, p) { setPath(p); } } });
    vm.runInContext(transferFields, context);
    vm.runInContext(homeScript, context);
    await flush();
    return { calls, moves, el, location, handlers };
}

test("有効な最終選択を開き、記録一覧から対象のレシート新規登録へ進める", async () => {
    const p = await home();
    assert.ok(p.calls.includes("POST /ledgers/open-last"));
    assert.ok(p.calls.some(c => c.startsWith("GET /ledgers/" + ledgerId + "/receipts?month=")));
    assert.equal(p.el("receipt-new").hidden, false);
    assert.equal(p.el("receipt-new").href, "/receipts/new?ledgerId=" + ledgerId);
});
test("最終選択がなければ所属一覧、所属なしなら作成画面へ進む", async () => {
    const p = await home({ last: false });
    assert.deepEqual(p.calls, ["account", "POST /ledgers/open-last", "GET /ledgers"]);
    assert.equal(p.el("ledgers").hidden, false);
    await p.el("ledger-list").children[0].children[0].click();
    assert.equal(p.calls.at(-1), "POST /ledgers/" + ledgerId + "/open");
    assert.ok(p.moves[0].startsWith("/records?ledgerId=" + ledgerId));
    const none = await home({ last: false, count: 0 });
    assert.deepEqual(none.moves, ["/records/ledgers/new"]);
});
test("明示選択と最終選択：別本人または確認失敗時はPOSTせず、旧選択で再開しない", async () => {
    for (const last of [false, true]) for (const changed of [false, true]) {
        const ids = [];
        const p = await home({ start: last ? "/records" : "/records/ledgers", guardOpen(id) {
            ids.push(id);
            throw Object.assign(Error(), changed ? {accountChanged: true} : {accountUnconfirmed: true});
        }});
        if (!last) await p.el("ledger-list").children[0].children[0].click();
        assert.deepEqual(ids, [self]);
        assert.equal(p.el("ledger-list").children.length, 0);
        assert.equal(p.el("ledgers").hidden, true);
        if (!changed) {
            assert.deepEqual(p.moves, []);
            assert.equal(p.el("retry").hidden, false);
            await p.el("retry").click();
            await flush();
        }
        assert.deepEqual(p.moves, ["/records/ledgers"]);
        assert.deepEqual(p.calls, last ? ["account"] : ["account", "GET /ledgers"]);
    }
});
test("別の家計簿の返答を個別取得・明示選択の結果には採用しない", async () => {
    const record = await home({start: "/records?ledgerId=" + ledgerId, individual: {ledgerId: self}});
    assert.ok(!record.calls.some(c => c.includes("receipts?")));
    const choose = await home({start: "/records/ledgers", opened: {ledgerId: self}});
    await choose.el("ledger-list").children[0].children[0].click();
    assert.deepEqual(choose.moves, []);
    assert.equal(choose.el("retry").hidden, false);
});
test("保存後の月一覧失敗はGETだけを再試行。0円を欠測とせずViewerには登録入口を出さない", async () => {
    const p = await home({ start: "/records?ledgerId=" + ledgerId + "&month=2027-01", role: "Viewer", failList: true });
    assert.equal(p.el("retry").hidden, false);
    assert.equal(p.el("receipt-new").hidden, true);
    const before = p.calls.length;
    await p.el("retry").click();
    await flush();
    assert.deepEqual(p.calls.slice(before), ["GET /ledgers/" + ledgerId + "/receipts?month=2027-01"]);
    const cells = p.el("rows").children[0].children[0].children;
    const link = cells[0].children[0];
    assert.equal(link.textContent, "2027-01-02 12:00:00");
    assert.equal(link.href, "/receipts/detail?" + new URLSearchParams({ledgerId, receiptId: self, month: "2027-01"}));
    assert.deepEqual(cells.slice(1).map(c => c.textContent), ["<店>", "", "0円", "", "仮登録"]);
});


const ledgerList = (member = true) => ({ orderRevision: self, ledgers: member
    ? [{ ledgerId, revision: self, role: "Admin", name: "家計簿", myPersonId: null }] : [] });
const denyCreate = (status, code, problemStatus = status) => Response.json({
    type: "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#" + code,
    title: "作成要求を拒否", status: problemStatus, detail: "作成要求を確認してください。"
}, {status, headers: {"Content-Type": "application/problem+json"}});
const unreachable = () => { throw Error("応答喪失"); };
async function creation(steps, memberships, guardCreate) {
    const writes = [];
    const p = await home({start: "/records/ledgers/new", memberships, guardCreate, sendCreate(body, key) {
        writes.push({ body: JSON.stringify(body), key });
        return steps.shift()();
    }});
    p.el("ledger-name").value = "家計簿";
    const submit = async () => { p.el("create-form").submit({preventDefault() {}}); await flush(); };
    const resend = async () => { p.el("resend").click(); await flush(); };
    return { ...p, writes, submit, resend };
}
test("家計簿作成：初回404・不正な再送404/422・空の再送200は元の要求を固定し、正しい非空一覧だけで完了", async () => {
    const p = await creation([() => denyCreate(404, "not_found"), () => denyCreate(404, "not_found", 403),
        () => denyCreate(422, "invalid_input"), () => Response.json(ledgerList(false)), () => Response.json(ledgerList())]);
    await p.submit();
    for (let i = 1; i <= 4; i++) {
        assert.equal(p.el("resend").hidden, false);
        assert.equal(p.el("ledger-name").disabled, true);
        assert.deepEqual(p.moves, []);
        await p.submit();
        assert.equal(p.writes.length, i);
        await p.resend();
    }
    assert.deepEqual(p.moves, ["/records/ledgers"]);
    assert.ok(p.writes.every(r => r.key && r.key === p.writes[0].key && r.body === p.writes[0].body));
});
test("家計簿作成：正規の再送404・初回/再送422は読取専用で終了し、所属に応じた明示操作だけを提示", async () => {
    for (const [resend, status, count] of [[true, 404, 1], [false, 422, 0], [true, 422, 0]]) {
        const response = () => denyCreate(status, status === 404 ? "not_found" : "request_conflict");
        const p = await creation(resend ? [unreachable, response] : [response], () => ledgerList(count));
        await p.submit();
        if (resend) await p.resend();
        assert.equal(p.calls.at(-1), "GET /ledgers");
        assert.equal(p.el("ledger-name").value, "家計簿");
        assert.equal(p.el("ledger-name").disabled, true);
        assert.equal(p.el("new-create").hidden, !!count);
        assert.equal(p.el("choose").hidden, !count);
        assert.equal(p.el("resend").hidden, true);
        assert.equal(p.el("notice").textContent.includes("結果は不明"), resend);
        await p.submit();
        await p.resend();
        assert.equal(p.writes.length, resend ? 2 : 1);
        assert.deepEqual(p.moves, []);
    }
});
test("家計簿作成：終端の所属確認が401なら同一本人の復帰後にGETだけをやり直し、元の成否を断定しない", async () => {
    let reads = 0;
    const p = await creation([unreachable, () => denyCreate(404, "not_found")], () => {
        if (++reads === 1) throw Object.assign(Error(), {status: 401});
        return ledgerList(false);
    });
    await p.submit();
    await p.resend();
    assert.equal(p.el("sign-in").hidden, false);
    assert.match(p.el("notice").textContent, /元の家計簿作成の結果は不明/);
    p.el("sign-in").click();
    await flush();
    assert.equal(reads, 2);
    assert.equal(p.el("ledger-name").disabled, true);
    assert.equal(p.el("new-create").hidden, false);
    assert.equal(p.writes.length, 2);
    assert.deepEqual(p.moves, []);
});

test("家計簿作成：作成と結果不明後の再送は本人を渡し、識別不能・本人変更を業務拒否と区別", async () => {
    for (const replay of [false, true]) for (const changed of [false, true]) {
        const ids = [];
        let failure;
        const p = await creation([unreachable, () => Response.json(ledgerList())], undefined, id => {
            ids.push(id);
            if (failure) throw failure;
        });
        if (replay) await p.submit();
        failure = Object.assign(Error(), changed ? {accountChanged: true} : {accountUnconfirmed: true, status: 401});
        if (replay) await p.resend(); else await p.submit();
        assert.ok(ids.length === (replay ? 2 : 1) && ids.every(id => id === self));
        assert.equal(p.calls.filter(c => c === "account").length, 1);
        assert.equal(p.writes.length, replay ? 1 : 0);
        if (changed) {
            assert.deepEqual(p.moves, ["/records"]);
            assert.equal(p.el("ledger-name").value, "");
        } else {
            assert.equal(p.el("sign-in").hidden, false);
            failure = null;
            p.el("sign-in").click();
            await flush();
            assert.equal(p.el("ledger-name").value, "家計簿");
            assert.equal(p.el("resend").hidden, !replay);
            assert.equal(p.writes.length, replay ? 1 : 0);
            if (replay) {
                await p.resend();
                assert.deepEqual(p.writes[0], p.writes[1]);
            }
        }
    }
});

test("業務の入力エラーは検証済みの明細別理由を返し、異常な拒否は確定結果にしない", async () => {
    const window = { AuthPasskeys: {} };
    vm.runInNewContext(fs.readFileSync(path.join(__dirname, "../../src/Monetail.Api/Pages/BusinessHttp.js"), "utf8"),
        { window, TextDecoder });
    const failure = window.BusinessHttp.failure;
    const base = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#";
    const response = (status, code, extra) => Response.json({type: base + code, title: "入力不備", status, detail: "計算の上限を超えています。", ...extra},
        {status, headers: { "Content-Type": "application/problem+json" }});
    const key = "groups[0].details[1].quantity";
    const error = await failure(response(400, "invalid_input", {errors: {[key]: ["明細金額の上限を超えています。"]}}));
    assert.equal(error.outcomeUnknown, false);
    assert.equal(error.detail, "計算の上限を超えています。");
    assert.equal(error.errors[key][0], "明細金額の上限を超えています。");
    for (const [status, code, extra] of [[403, "invalid_input", {}], [400, "invalid_input", {errors: {[key]: []}}],
            [400, "master_changed", {field: "paymentMethodId"}], [422, "request_conflict", {}]]) {
        const invalid = await failure(response(status, code, extra));
        assert.equal(invalid.outcomeUnknown, true);
        assert.equal(invalid.status, undefined);
        assert.equal(invalid.responseStatus, status);
        assert.equal(invalid.errors, undefined);
    }
    assert.equal((await failure(response(422, "request_conflict", {}), true)).code, "request_conflict");
});

test("本人・権限を確認できない計算応答と通常の通信失敗を区別する", async () => {
    const window = {};
    const auth = fs.readFileSync(path.join(__dirname, "../../src/Monetail.Authentication/Pages/PasskeyClient.js"), "utf8");
    const transport = fs.readFileSync(path.join(__dirname, "../../src/Monetail.Api/Pages/BusinessHttp.js"), "utf8");
    let denyCsrf = false;
    const ctx = vm.createContext({window, AbortSignal, Response, Uint8Array, TextDecoder,
        async fetch(path) {
            if (path === "/auth/csrf") return denyCsrf ? new Response(null, {status: 403}) : Response.json({token: "local-test-csrf"});
            return new Response(new ReadableStream({start(controller) {controller.error(Error("切断"));}}), {status: 403});
        }});
    vm.runInContext(auth, ctx);
    vm.runInContext(transport, ctx);
    for (const before of [false, true]) {
        denyCsrf = before;
        let sent = false;
        await assert.rejects(window.BusinessHttp.send("/ledgers/local/receipts/preview", {}, {
            signal: new AbortController().signal, beforeSend() {sent = true;}
        }), error => error.responseStatus === 403 && !error.status && (before || error.outcomeUnknown === true));
        assert.equal(sent, !before);
    }
});

test("振替への切替は同月の振替だけを取得し、本人名省略・他者名付きの6列から詳細へ進む", async () => {
    const start = "/records?ledgerId=" + ledgerId + "&month=2027-01";
    const receipts = await home({start});
    assert.equal(receipts.el("transfer-list-link").href, start + "&view=transfers");
    assert.ok(!receipts.calls.some(c => /transfers|people|payment-methods/.test(c)));
    const p = await home({start: receipts.el("transfer-list-link").href, role: "Editor", individual: {myPersonId: self}});
    assert.deepEqual(p.calls, ["account", "GET /ledgers/" + ledgerId, ...["transfers?month=2027-01", "people", "payment-methods"]
        .map(path => "GET /ledgers/" + ledgerId + "/" + path)]);
    assert.equal(p.el("receipt-list-link").href, start);
    assert.equal(p.el("receipt-new").hidden, true);
    assert.equal(p.el("transfer-new").hidden, false);
    assert.equal(p.el("transfer-new").href, "/transfers/new?ledgerId=" + ledgerId + "&month=2027-01");
    const cells = p.el("rows").children[0].children[0].children;
    assert.equal(cells[0].children[0].href, "/transfers/detail?" + new URLSearchParams({ledgerId, transferId: self, month: "2027-01"}));
    assert.equal(cells[0].children[0].textContent, "2027-01-02 12:00:00");
    assert.deepEqual(cells.slice(1).map(c => c.textContent), ["<預け入れ>", "現金", "（花子）現金", "2,147,483,647円", ""]);
    p.el("month").value = "2027-02";
    p.el("month-form").submit({preventDefault() {}});
    assert.deepEqual(p.moves, ["/records?ledgerId=" + ledgerId + "&month=2027-02&view=transfers"]);
});

test("振替の月GETが失敗してもGETのみ再試行し、空月にはマスタ取得なしで権限別に登録入口を出す", async () => {
    for (const role of ["Admin", "Editor", "Viewer"]) {
        let attempts = 0;
        const p = await home({start: "/records?ledgerId=" + ledgerId + "&month=2027-01&view=transfers", role,
            readTransfer() {
                if (attempts++ === 0) throw Error("一時失敗");
                return {transfers: [], nextCursor: null};
            }});
        assert.equal(p.el("retry").hidden, false);
        const before = p.calls.length;
        p.el("retry").click();
        await flush();
        assert.deepEqual(p.calls.slice(before), ["GET /ledgers/" + ledgerId + "/transfers?month=2027-01"]);
        assert.equal(p.el("transfer-new").hidden, role !== "Admin");
        assert.equal(p.el("rows-container").hidden, true);
        assert.equal(p.el("notice").textContent, "この月の振替はありません。");
        assert.ok(!p.calls.some(c => /receipts|people|payment-methods|POST/.test(c)));
    }
});

test("振替の想定外の月・重複行・未解決の支払方法を含む応答で一部だけを掲載しない", async () => {
    for (const rows of [[transfer, transfer], [{...transfer, transactionAt: "2027-02-02T12:00:00"}],
            [{...transfer, toPaymentMethodId: ledgerId}]]) {
        const p = await home({start: "/records?ledgerId=" + ledgerId + "&month=2027-01&view=transfers",
            readTransfer: () => ({transfers: rows, nextCursor: null})});
        assert.equal(p.el("retry").hidden, false);
        assert.equal(p.el("rows-container").hidden, true);
        assert.equal(p.el("rows").children.length, 0);
    }
});
