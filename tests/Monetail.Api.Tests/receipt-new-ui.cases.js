"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const pages = path.resolve(__dirname, "../../src/Monetail.Api/Pages");
const ledger = "99aa46ac-3296-4cea-a914-b74bac22d13f";
const rid = "60cd5a26-9a51-73e6-b6a8-e165e3105fcb";
const accountId = "0c0e96c3-d984-47a9-a4de-7e9ec138a423";
const flush = () => new Promise(resolve => setImmediate(resolve));
function pending() {
    let resolve, reject;
    const promise = new Promise((yes, no) => { resolve = yes; reject = no; });
    return { promise, resolve, reject };
}

// エディタの入力値とHTTP境界を与え、製品の送信・画面寿命・応答判定を実行する。
async function setup() {
    const calls = [], moves = [], elements = new Map(), timers = new Map();
    let nextTimer = 0, onChange, snapshot, life = new AbortController(), hide, restore;
    const user = { id: accountId, checks: [], reads: 0 };
    function element(id) {
        if (!elements.has(id)) elements.set(id, {
            hidden: false, disabled: false, value: "", handlers: {},
            addEventListener(type, callback) { this.handlers[type] = callback; },
            fire(type) { return this.handlers[type]?.({ preventDefault() {} }); }
        });
        return elements.get(id);
    }
    const http = {
        isId: value => /^[a-f0-9-]{36}$/.test(value),
        sameId: (a, b) => a === b,
        account: async () => { user.reads++; return { authUserId: user.id }; },
        get: async p => p.endsWith(ledger) ? { ledgerId: ledger, role: "Admin", myPersonId: null } : {},
        send(p, body, options) {
            user.checks.push(options.expectedAuthUserId);
            if (user.problem) throw user.problem;
            options.beforeSend?.();
            const wait = pending();
            calls.push({ path: p, body, key: options.key, wait });
            return wait.promise;
        },
        json: r => r.json(),
        failure: async r => Object.assign(new Error("拒否"), { status: r.status, code: r.status === 400 ? "invalid_input" : r.status === 422 ? "request_conflict" : undefined, outcomeUnknown: false })
    };
    const window = {
        addEventListener() {}, removeEventListener() {},
        BusinessHttp: http,
        AuthPasskeys: {
            pageLifetime(h, r) { hide = h; restore = r; return () => life.signal; },
            signIn: async () => {}
        },
        ReceiptFormFields: {
            buildFields(changed) {
                onChange = changed;
                return { clearErrors() {}, showErrors: e => Object.values(e.errors || {}).flat().join(" ") || e.detail || e.message, modified: () => !!snapshot, snapshot: () => snapshot, clear() { snapshot = null; }, load() {} };
            },
            masters: () => ({ methods: [{ paymentMethodId: "pay" }], categories: [{}] }),
            amount: n => n + " 円"
        }
    };
    vm.runInNewContext(fs.readFileSync(path.join(pages, "ReceiptNew.js"), "utf8"), {
        window, document: { getElementById: element }, location: { search: "?ledgerId=" + ledger,
            origin: "https://monetail.example.test", replace: url => moves.push(url) }, crypto,
        URL, URLSearchParams, AbortSignal, AbortController,
        setTimeout(fn) { timers.set(++nextTimer, fn); return nextTimer; }, clearTimeout(n) { timers.delete(n); }
    });
    await flush();
    return {
        user, calls, moves, http, el: element,
        edit(name) { snapshot = name ? { shopName: name, transactionAt: "2027-01-02T00:00:00" } : null; onChange(); },
        runTimer() { for (const [n, fn] of timers) { timers.delete(n); fn(); } },
        async submit() { element("receiptForm").fire("submit"); await flush(); },
        response(total) { return Response.json({ totalAmount: total }); },
        saved: () => new Response(null, { status: 201, headers: { Location: "/ledgers/" + ledger + "/receipts/" + rid } }),
        hide() { life.abort(); hide(); },
        async restore() { life = new AbortController(); await restore(); }
    };
}

test("Webレシート：入力途中・IME・重複入力は計算せず、現在の成功と本当の0円だけを採用", async () => {
    const f = await setup();
    f.edit(null);
    f.runTimer();
    assert.equal(f.calls.length, 0);
    f.el("receiptForm").fire("compositionstart");
    f.edit("途中");
    f.runTimer();
    assert.equal(f.calls.length, 0);
    f.el("receiptForm").fire("compositionend");
    f.edit("途中");
    f.runTimer();
    assert.equal(f.calls.length, 1);
    f.edit("確定");
    assert.equal(f.el("previewTotal").textContent, "未計算");
    f.runTimer();
    assert.equal(f.calls.length, 2);
    f.calls[1].wait.resolve(f.response(0));
    await flush();
    assert.equal(f.el("previewTotal").textContent, "0 円");
    f.calls[0].wait.reject(new Error("遅い旧応答"));
    await flush();
    assert.equal(f.el("previewTotal").textContent, "0 円");
    assert.equal(f.calls.every(c => c.path.endsWith("/preview") && !c.key), true);
});
test("Webレシート：計算通信失敗は自動再試行せず、登録ボタンだけが現在の入力を保存", async () => {
    const f = await setup();
    f.edit("新しい店");
    f.runTimer();
    f.calls[0].wait.reject(new Error("タイムアウト"));
    await flush();
    f.runTimer();
    assert.equal(f.calls.length, 1);
    assert.match(f.el("previewTotal").textContent, /合計未確認/);
    assert.equal(!!f.el("saveReceipt").disabled, false);
    await f.submit();
    assert.equal(f.calls.length, 2);
    assert.match(f.calls[1].path, /\/receipts$/);
    assert.equal(f.calls[1].body.shopName, "新しい店");
    assert.ok(f.calls[1].key);
    await f.submit();
    assert.equal(f.calls.length, 2);
    f.calls[1].wait.resolve(f.saved());
    await flush();
    assert.deepEqual(f.moves, ["/records?ledgerId=" + ledger + "&month=2027-01"]);
});
test("Webレシート：入力不正と401では登録せず、本人の認証復帰だけでも自動送信しない", async () => {
    const f = await setup();
    f.edit("入力1");
    f.runTimer();
    f.calls[0].wait.resolve(new Response(null, { status: 400 }));
    await flush();
    await f.submit();
    assert.equal(f.calls.length, 1);
    f.edit("入力2");
    f.runTimer();
    f.calls[1].wait.resolve(new Response(null, { status: 401 }));
    await flush();
    assert.equal(f.el("receiptForm").hidden, true);
    await f.submit();
    assert.equal(f.calls.length, 2);
    await f.el("login").fire("click");
    f.runTimer();
    assert.equal(f.el("receiptForm").hidden, false);
    assert.equal(f.calls.length, 2);
    await f.submit();
    assert.equal(f.calls[2].body.shopName, "入力2");
});
test("Webレシート：不正な作成Locationなら同一要求だけを再送し、その後の拒否でも元要求を維持", async () => {
    const f = await setup();
    f.edit("固定");
    await f.submit();
    const first = f.calls[0];
    first.wait.resolve(new Response(null, { status: 201, headers: { Location: "https://other.example/ledgers/" + ledger + "/receipts/" + rid } }));
    await flush();
    assert.equal(f.moves.length, 0);
    assert.equal(f.el("retrySave").hidden, false);
    f.el("retrySave").fire("click");
    await flush();
    assert.deepEqual([f.calls[1].key, f.calls[1].body], [first.key, first.body]);
    f.calls[1].wait.resolve(new Response(null, { status: 429 }));
    await flush();
    assert.equal(f.el("retrySave").hidden, false);
    f.el("retrySave").fire("click");
    await flush();
    assert.equal(f.calls[2].key, first.key);
    f.calls[2].wait.resolve(f.saved());
    await flush();
    assert.equal(f.moves.length, 1);
});
test("Webレシート：別の本人での復帰は旧入力を破棄し、遅着計算結果や登録を許可しない", async () => {
    const f = await setup();
    f.edit("旧本人");
    f.runTimer();
    f.hide();
    f.user.id = "another-account";
    await f.restore();
    f.calls[0].wait.resolve(f.response(100));
    await flush();
    assert.equal(f.el("receiptForm").hidden, true);
    assert.equal(f.el("previewTotal").textContent, "未計算");
    await f.submit();
    assert.equal(f.calls.length, 1);
});

test("Webレシート：結果不明の再送で要求不一致が確定したら新しい要求にも再送にも進まない", async () => {
    const f = await setup();
    f.edit("固定");
    await f.submit();
    f.calls[0].wait.reject(Object.assign(new Error("通信断"), { outcomeUnknown: true }));
    await flush();
    f.el("retrySave").fire("click");
    await flush();
    f.calls[1].wait.resolve(new Response(null, { status: 422 }));
    await flush();
    assert.match(f.el("message").textContent, /成否は不明/);
    assert.equal(f.el("retrySave").hidden, true);
    assert.equal(f.el("entry").disabled, true);
    await f.submit();
    f.el("retrySave").fire("click");
    await flush();
    assert.equal(f.calls.length, 2);
});

test("Webレシート：明細の個々の値が有効でも計算上限超過は理由を示し、修正するまで登録不可", async () => {
    for (const save of [false, true]) {
        const f = await setup();
        const reason = "金額がInt32の範囲を超えています。";
        f.edit("店");
        if (save) await f.submit(); else f.runTimer();
        f.calls[0].wait.reject(Object.assign(new Error("入力不正"), {
            code: "invalid_input", status: 400, errors: { "groups[0].details[0]": [reason] }, outcomeUnknown: false
        }));
        await flush();
        assert.ok(f.el(save ? "message" : "previewTotal").textContent.includes(reason));
        assert.equal(!!f.el("saveReceipt").disabled, true);
        await f.submit();
        assert.equal(f.calls.length, 1);
        f.edit("変更");
        assert.equal(!!f.el("saveReceipt").disabled, false);
        assert.doesNotMatch(f.el("message").textContent, /入力不正|金額がInt32/);
        f.runTimer();
        f.calls[1].wait.resolve(f.response(100));
        await flush();
        assert.match(f.el("message").textContent, /合計を確認しました/);
    }
});
test("Webレシート：未検証の401・403・404は参加を再確認し、書込は結果不明の元要求を保持", async () => {
    for (const responseStatus of [401, 403, 404]) for (const save of [false, true]) {
        const f = await setup();
        f.edit("保持");
        if (save) await f.submit(); else f.runTimer();
        const ledgerCheck = pending(), get = f.http.get;
        let checks = 0;
        f.http.get = async p => p.endsWith(ledger) ? (++checks, ledgerCheck.promise) : get(p);
        const first = f.calls[0];
        first.wait.reject(Object.assign(new Error("本文不正"), { responseStatus, outcomeUnknown: true }));
        await flush();
        assert.equal(checks, 1);
        assert.equal(f.el("receiptForm").hidden, true);
        await f.submit();
        assert.equal(f.calls.length, 1);
        ledgerCheck.resolve({ ledgerId: ledger, role: "Admin", myPersonId: null });
        await flush();
        assert.equal(f.el("receiptForm").hidden, false);
        assert.equal(!!f.el("saveReceipt").disabled, save);
        assert.equal(f.calls.length, 1);
        if (save) {
            f.el("retrySave").fire("click");
            await flush();
            assert.deepEqual([f.calls[1].key, f.calls[1].body], [first.key, first.body]);
        }
    }
});

test("Webレシート：本人を照合できない計算・登録は送信せず、別人だけ入力を破棄", async () => {
    for (const save of [false, true]) for (const accountChanged of [false, true]) {
        const f = await setup();
        f.edit("入力中");
        f.user.problem = Object.assign(Error(), accountChanged ? {accountChanged} : {accountUnconfirmed: true});
        if (save) await f.submit(); else f.runTimer();
        await flush();
        assert.deepEqual(f.user.checks, [accountId]);
        assert.equal(f.user.reads, 1);
        assert.equal(f.el("receiptForm").hidden, true);
        assert.equal(f.el("retrySave").hidden, true);
        await f.submit();
        assert.equal(f.calls.length, 0);
        if (accountChanged) {
            assert.match(f.el("message").textContent, /入力を破棄/);
            assert.equal(f.el("reload").hidden, true);
        } else {
            assert.equal(f.el("reload").hidden, false);
            f.user.problem = null;
            await f.el("reload").fire("click");
            assert.equal(f.calls.length, 0);
            assert.equal(f.el("saveReceipt").disabled, false);
            await f.submit();
            assert.equal(f.calls[0].body.shopName, "入力中");
        }
    }
});
test("Webレシート：結果不明の再送前に本人確認が失効しても、同一本人が明示再送するまで送らない", async () => {
    const f = await setup();
    f.edit("固定");
    await f.submit();
    const first = f.calls[0];
    first.wait.reject(Error("応答喪失"));
    await flush();
    f.user.problem = Object.assign(Error(), {accountUnconfirmed: true, status: 401});
    await f.el("retrySave").fire("click");
    assert.deepEqual(f.user.checks, [accountId, accountId]);
    assert.equal(f.calls.length, 1);
    assert.equal(f.el("login").hidden, false);
    f.user.problem = null;
    await f.el("login").fire("click");
    assert.equal(f.el("saveReceipt").disabled, true);
    assert.equal(f.el("retrySave").hidden, false);
    assert.equal(f.calls.length, 1);
    f.el("retrySave").fire("click");
    await flush();
    assert.deepEqual([f.calls[1].key, f.calls[1].body], [first.key, first.body]);
});
