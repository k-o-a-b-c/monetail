"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const vm = require("node:vm");
const path = require("node:path");
const pages = path.resolve(__dirname, "../../src/Monetail.Api/Pages");
const script = name => fs.readFileSync(path.join(pages, name + ".js"), "utf8");
const ledgerId = "54662d83-c56d-453e-8dff-6abd15553c6d";
const receiptId = "01958598-708d-71cc-b736-aa616ad664bb";
const revision = "ce69cb11-4475-4fab-81aa-40a8e74ba237";
const second = "6b8bdd0d-91b9-40af-9873-32b930f89f14";
const flush = () => new Promise(resolve => setImmediate(resolve));
const prefix = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#";
const problem = (status, code, extensions = {}) => Response.json({ status, type: prefix + code, title: "拒否", detail: "拒否", ...extensions },
    { status, headers: { "Content-Type": "application/problem+json" } });

async function fixture(role = "Admin") {
    const world = { role, account: "original", members: true, owned: true, responses: [], reads: [], sends: [], moves: [] };
    const elements = new Map();
    const item = id => {
        if (!elements.has(id)) elements.set(id, { hidden: true, value: "", handlers: {},
            focus() {}, showModal() { this.open = true; }, close(v) { this.open = false; this.returnValue = v; this.click("close"); },
            addEventListener(key, fun) { this.handlers[key] = fun; },
            click(key = "click") { return this.handlers[key]?.({ preventDefault() {} }); } });
        return elements.get(id);
    };
    let hide, restore, change, snapshot, changeFlag, life = new AbortController();
    const lines = [{ groupId: second, categoryId: "cat", details: [{ detailId: receiptId, displayOrder: 10, personIds: [second] }] }];
    world.data = {receiptId, revision, paymentMethodId: "old", shopName: "保存済", transactionAt: "2027-01-04T11:11:12", totalAmount: 5, groups: lines};
    const actual = { AuthPasskeys: { isEmptyStoreFailure: async () => false } };
    vm.runInNewContext(script("BusinessHttp"), { window: actual, TextDecoder });
    const http = {
        sameId: (a,b) => !!a && a === b,
        isId: value => !!value,
        account: async () => ({ authUserId: world.account }),
        failure: actual.BusinessHttp.failure, json: res => res.json(),
        get: async name => {
            world.reads.push(name);
            if (world.deferredRead?.name === name) {
                const deferred = world.deferredRead;
                world.deferredRead = null;
                deferred.enter();
                await deferred.response;
            }
            if (name === world.failedRead) throw Object.assign(Error("合成した通信失敗"), { status: world.failedStatus });
            if (name.endsWith(ledgerId)) {
                const member = Array.isArray(world.members) ? world.members.shift() : world.members;
                if (member === false) throw Object.assign(Error(), { status: 404, code: "not_found" });
                if (member === "unknown") throw Error();
                return { ledgerId, role: world.role, myPersonId: world.person === undefined ? "me" : world.person };
            }
            if (name.endsWith(receiptId)) {
                if (world.missing) throw Object.assign(Error(), {status: 404, code: "not_found"});
                return structuredClone(world.data);
            }
            return {};
        },
        async send(url, body, opts) {
            if (opts.expectedAuthUserId !== world.account) throw Object.assign(Error(), {accountChanged:true});
            const res = world.responses.shift();
            if (!res) throw Error("unexpected send");
            opts.beforeSend?.();
            world.sends.push({url, body, key:opts.key, method:opts.method ?? "POST", actor:opts.expectedAuthUserId});
            return typeof res === "function" ? res() : res;
        }
    };
    const window = { addEventListener() {}, removeEventListener() {}, BusinessHttp: http,
        AuthPasskeys: { pageLifetime(h,r) { hide=h; restore=r; return () => life.signal; }, signIn: async () => {} },
        ReceiptFormFields: { detail: (r,id) => { assert.equal(r.receiptId,id); return r; },
            masters: ledger => ({ ledger, methods:[{paymentMethodId:"old", ownerPersonId:world.owned ? "me" : "other"}, ...(world.extraMethods ?? [])], categories:[{}]}),
            amount: n => n + " 円", buildFields(cb) { change=cb; return {
                load(_data, r) { if (r) { snapshot = { shopName:r.shopName, transactionAt:r.transactionAt, paymentMethodId:r.paymentMethodId, groups:r.groups };
                    item("paymentMethodId").value=r.paymentMethodId; changeFlag=false; } },
                snapshot: () => structuredClone(snapshot), modified: () => changeFlag,
                clearErrors(){}, showErrors: () => "", clear(){ snapshot=null; } }; } } };
    const timers = new Map();
    vm.runInNewContext(script("ReceiptNew"), {window, document:{getElementById:item}, location:{pathname:"/receipts/detail",
        search:"?ledgerId="+ledgerId+"&receiptId="+receiptId+"&month=2027-01", origin:"https://example.test", replace:u=>world.moves.push(u)},
        URL,URLSearchParams,AbortController,AbortSignal,crypto,setTimeout(fn) {const k={};timers.set(k,fn);return k;},clearTimeout:k=>timers.delete(k)});
    await flush();
    return Object.assign(world, {item, snapshot:()=>snapshot,
        edit() { item("editReceipt").click(); }, change(v) {snapshot.shopName=v;changeFlag=true;change();},
        async submit() {item("receiptForm").click("submit"); await flush();},
        async remove() {item("deleteReceipt").click();item("deleteDialog").close("delete");await flush();},
        async retry(){item("retrySave").click(); await flush();},
        async reload(){item("reloadConflict").click();await flush();},
        async tick(){for(const [k,f] of timers){timers.delete(k);await f();}await flush();},
        async restore(){life.abort();hide();life=new AbortController();await restore();} });
}
test("既存レシート：Viewerおよび他人の支払方法のEditorは詳細だけを閲覧し、書込も計算もしない", async () => {
    for (const role of ["Viewer","Editor"]) {
        const f=await fixture(role);
        if (role==="Editor") {f.owned=false;await f.restore();}
        assert.match(f.item("storedTotal").textContent,/5 円/);
        assert.equal(f.item("editReceipt").hidden,true);
        assert.equal(f.item("deleteReceipt").hidden,true);
        f.edit();await f.submit();await f.remove();await f.tick();
        assert.equal(f.sends.length,0);
    }
});
test("既存レシート：previewは新規計算形式、PUTは既存子IDと版付き。204空通過後は保存月へ", async () => {
    const f=await fixture();f.edit();f.change("修正");
    f.responses.push(Response.json({totalAmount:0}));await f.tick();
    const calc=f.sends[0];assert.equal(calc.url.endsWith("/preview"),true);assert.equal(calc.key,undefined);
    assert.equal("groupId" in calc.body.groups[0],false);assert.equal("detailId" in calc.body.groups[0].details[0],false);
    f.responses.push(new Response(null,{status:204}));await f.submit();
    const put=f.sends[1];assert.equal(put.method,"PUT");assert.equal(put.body.revision,revision);
    assert.equal(put.body.groups[0].groupId,second);assert.equal(put.body.groups[0].details[0].detailId,receiptId);
    assert.equal(put.actor,"original");assert.equal(f.moves.length,1);
});
test("既存レシート：競合では入力を保持し、確認ボタンでのみ詳細を読み直す", async () => {
    const f=await fixture();f.edit();f.change("旧操作");
    const reads=f.reads.length;f.responses.push(problem(409,"revision_conflict"));await f.submit();
    assert.equal(f.reads.length,reads);assert.equal(f.item("reloadConflict").hidden,false);assert.equal(f.item("saveReceipt").disabled,true);
    assert.equal(f.snapshot().shopName,"旧操作");f.data.revision=second;f.data.shopName="新しい結果";
    await f.reload();assert.equal(f.snapshot().shopName,"新しい結果");assert.equal(f.item("editReceipt").hidden,false);
    assert.equal(f.sends.length,1);
});
test("既存レシート：競合後に編集権限を失っても、入力破棄後は最新の詳細を閲覧する", async () => {
    for (const recovery of ["直接", "再確認", "再ログイン"]) {
        const f = await fixture("Editor");
        f.edit(); f.change("未保存の旧入力");
        f.responses.push(problem(409, "revision_conflict"));
        await f.submit();
        f.data.revision = second; f.data.shopName = "新しい店名"; f.data.totalAmount = 81;
        if (recovery !== "直接") {
            f.owned = false;
            f.failedRead = "/tax-rates";
            if (recovery === "再ログイン") f.failedStatus = 401;
        } else f.role = "Viewer";
        await f.reload();
        if (recovery !== "直接") {
            assert.equal(f.snapshot().shopName, "未保存の旧入力");
            assert.equal(f.item("receiptForm").hidden, true);
            f.failedRead = null;
            const button = f.item(recovery === "再ログイン" ? "login" : "reload");
            assert.equal(button.hidden, false);
            await button.click();
        }
        assert.equal(f.snapshot().shopName, "新しい店名");
        assert.match(f.item("storedTotal").textContent, /81 円/);
        assert.match(f.item("message").textContent, /閲覧のみ可能/);
        assert.equal(f.item("entry").disabled, true);
        for (const control of ["editReceipt", "saveReceipt", "deleteReceipt", "reloadConflict", "retrySave"])
            assert.equal(f.item(control).hidden, true, control);
        f.edit(); await f.submit(); await f.remove(); await f.tick();
        assert.deepEqual(f.sends.map(send => send.method), ["PUT"]);
    }
});
test("既存レシート：破棄後の編集可否と次回の手動更新は最新詳細の支払方法・版を使う", async () => {
    const f = await fixture("Editor");
    f.edit(); f.change("旧入力");
    f.responses.push(problem(409, "revision_conflict")); await f.submit();
    f.owned = false;
    f.extraMethods = [{ paymentMethodId: "new", ownerPersonId: "me" }];
    f.data.paymentMethodId = "new"; f.data.revision = second; f.data.shopName = "最新";
    await f.reload();
    assert.equal(f.snapshot().shopName, "最新");
    assert.equal(f.item("entry").disabled, true);
    assert.equal(f.item("editReceipt").hidden, false);
    assert.equal(f.item("deleteReceipt").hidden, false);
    assert.equal(f.sends.length, 1);
    f.edit(); f.change("新しい編集");
    f.responses.push(new Response(null, { status: 204 })); await f.submit();
    assert.equal(f.sends.length, 2);
    assert.equal(f.sends[1].body.paymentMethodId, "new");
    assert.equal(f.sends[1].body.revision, second);
});
test("既存レシート：競合明示再読込で404、参加確認失敗の再試行は一覧に戻るだけ", async () => {
    const f=await fixture();f.edit();f.change("破棄");f.responses.push(problem(409,"revision_conflict"));await f.submit();
    f.missing=true;f.members=[true,"unknown"];const before=f.reads.length;await f.reload();assert.equal(f.moves.length,0);
    assert.deepEqual(f.reads.slice(before),["/ledgers/"+ledgerId,"/ledgers/"+ledgerId+"/receipts/"+receiptId,"/ledgers/"+ledgerId]);
    f.members=true;await f.item("reload").click();assert.equal(f.moves.length,1);assert.equal(f.sends.length,1);
});
for (const method of ["PUT","DELETE"]) test("既存レシート："+method+"の結果不明は本人・同一内容と版を固定。再確認だけでは再送しない",async()=>{
    const f=await fixture();f.edit();f.change("確定入力");
    f.responses.push(()=>{throw Object.assign(Error(),{outcomeUnknown:true});});
    if(method==="PUT") await f.submit();else await f.remove();
    assert.equal(f.item("retrySave").hidden,false);
    f.role="Editor";f.person=null;f.owned=false;f.missing=true;await f.restore();
    assert.equal(f.sends.length,1);assert.equal(f.item("retrySave").hidden,false);
    f.responses.push(new Response(null,{status:204}));await f.retry();
    assert.deepEqual(f.sends[1],f.sends[0]);assert.equal(f.sends[0].method,method);assert.equal(f.moves.length,1);
});
test("既存レシート：別本人に変わった場合、削除も更新も送らず旧入力を解放",async()=>{
    for(const method of ["PUT","DELETE"]){
        const f=await fixture();f.edit();f.change("旧本人");f.account="new";
        if(method==="PUT") await f.submit();else await f.remove();
        assert.equal(f.sends.length,0);assert.equal(f.snapshot(),null);assert.equal(f.item("receiptForm").hidden,true);
    }
});

test("既存レシート：409と問題種別の不一致は版競合にせず、結果不明の元の要求だけを維持", async () => {
    const f = await fixture(); f.edit(); f.change("元の入力");
    f.responses.push(problem(409, "request_conflict")); await f.submit();
    assert.equal(f.item("retrySave").hidden, false);
    assert.equal(f.item("reloadConflict").hidden, true);
    f.responses.push(problem(422, "request_conflict")); await f.retry();
    assert.deepEqual(f.sends[1], f.sends[0]);
    assert.match(f.item("message").textContent, /元の操作の結果は不明/);
    assert.equal(f.item("retrySave").hidden, true);
    await f.submit(); assert.equal(f.sends.length, 2);
});
test("既存レシート：編集中の失権で終了した操作は、同じ本人の権限が戻っても再開しない", async () => {
    const f = await fixture("Editor"); f.edit(); f.change("旧入力");
    f.owned = false; await f.restore();
    assert.equal(f.snapshot().shopName, "旧入力");
    assert.equal(f.item("entry").disabled, true);
    f.owned = true; await f.restore(); f.edit(); await f.submit(); await f.remove();
    assert.equal(f.item("entry").disabled, true);
    assert.equal(f.item("saveReceipt").hidden, true);
    assert.equal(f.sends.length, 0);
});

test("既存レシート：保存済み参照先のマスタ変更は対象だけを取得し、版・入力を保持して訂正できる", async () => {
    const routes = [
        ["paymentMethodId", ["/ledgers/" + ledgerId + "/payment-methods", "/ledgers/" + ledgerId + "/people"]],
        ["groups[0].categoryId", ["/ledgers/" + ledgerId + "/categories"]],
        ["groups[0].details[0].expenseType", ["/ledgers/" + ledgerId + "/categories"]],
        ["groups[0].details[0].taxRate", ["/tax-rates"]],
        ["groups[0].details[0].personIds[0]", ["/ledgers/" + ledgerId + "/people"]]
    ];
    for (const [field, expected] of routes) {
        const f = await fixture();
        f.edit();
        f.change("保持する入力");
        const before = f.reads.length;
        f.responses.push(problem(400, "master_changed", { field }));
        await f.submit();
        assert.deepEqual(f.reads.slice(before), expected);
        assert.equal(f.snapshot().shopName, "保持する入力");
        assert.equal(f.item("entry").disabled, false);
        assert.equal(f.item("saveReceipt").disabled, true);
        assert.equal(f.item("retrySave").hidden, true);
        assert.match(f.item("message").textContent, /確認・修正/);
        f.change("訂正後");
        f.responses.push(new Response(null, { status: 204 }));
        await f.submit();
        assert.equal(f.sends.length, 2);
        assert.notEqual(f.sends[1].key, f.sends[0].key);
        assert.equal(f.sends[1].body.revision, revision);
        assert.equal(f.sends[1].body.shopName, "訂正後");
    }
});
test("既存レシート：マスタ再取得失敗後は本人と参加資格を再確認し、必要なGETだけを再試行する", async () => {
    const f = await fixture();
    f.edit();
    f.change("そのまま");
    f.failedRead = "/tax-rates";
    f.responses.push(problem(400, "master_changed", { field: "groups[0].details[0].taxRate" }));
    await f.submit();
    assert.equal(f.item("receiptForm").hidden, true);
    assert.equal(f.item("saveReceipt").disabled, true);
    const before = f.reads.length;
    f.failedRead = null;
    await f.item("reload").click();
    assert.deepEqual(f.reads.slice(before), ["/ledgers/" + ledgerId, "/tax-rates"]);
    assert.equal(f.snapshot().shopName, "そのまま");
    assert.equal(f.item("entry").disabled, false);
    assert.equal(f.sends.length, 1);
});
test("既存レシート：結果不明後の同一PUTへの正規master_changedは元の結果を確定させない", async () => {
    const f = await fixture();
    f.edit();
    f.change("固定した入力");
    f.responses.push(() => { throw Object.assign(Error(), { outcomeUnknown: true }); });
    await f.submit();
    f.responses.push(problem(400, "master_changed", { field: "paymentMethodId" }));
    const before = f.reads.length;
    await f.retry();
    assert.deepEqual(f.sends[0], f.sends[1]);
    assert.equal(f.reads.length, before);
    assert.equal(f.item("entry").disabled, true);
    assert.equal(f.item("retrySave").hidden, false);
    assert.match(f.item("message").textContent, /元の更新結果は不明/);
});

function holdNextRead(f, name) {
    let enter, release;
    const entered = new Promise(resolve => { enter = resolve; });
    const response = new Promise(resolve => { release = resolve; });
    f.deferredRead = { name, enter, response };
    return { entered, release };
}

test("既存レシート：確定した拒否の確認GET中に離脱・復帰しても書込を結果不明に戻さない", async () => {
    for (const [status, code, field, waitFor] of [
        [400, "master_changed", "groups[0].details[0].taxRate", "/tax-rates"],
        [403, "forbidden", null, "/ledgers/" + ledgerId],
        [404, "not_found", null, "/ledgers/" + ledgerId]
    ]) {
        const f = await fixture();
        f.edit();
        f.change("入力を保持");
        const gate = holdNextRead(f, waitFor);
        f.responses.push(problem(status, code, field ? { field } : {}));
        await f.submit();
        await gate.entered;
        await f.restore();
        gate.release();
        await flush();
        assert.equal(f.snapshot().shopName, "入力を保持");
        assert.equal(f.item("retrySave").hidden, true);
        assert.equal(f.item("entry").disabled, status === 404);
        assert.equal(f.sends.length, 1);
        if (field) assert.match(f.item("message").textContent, /確認・修正/);
    }
});

test("既存レシート：不明だった同一要求の再送が403となり、参加確認中に離脱しても元の不明は維持", async () => {
    const f = await fixture();
    f.edit();
    f.change("元の入力");
    f.responses.push(() => { throw Object.assign(Error(), { outcomeUnknown: true }); });
    await f.submit();
    const gate = holdNextRead(f, "/ledgers/" + ledgerId);
    f.responses.push(problem(403, "forbidden"));
    const retry = f.retry();
    await gate.entered;
    await f.restore();
    gate.release();
    await retry;
    assert.deepEqual(f.sends[0], f.sends[1]);
    assert.equal(f.item("entry").disabled, true);
    assert.equal(f.item("retrySave").hidden, false);
    assert.equal(f.sends.length, 2);
});

const copiedId = "01958598-708d-71cc-b736-aa616ad664bc";
const collection = "/ledgers/" + ledgerId + "/receipts";
const created = (id = copiedId) => new Response(null, {status:201, headers:{Location:collection + "/" + id}});
async function duplicate(f, choice = "duplicate") {
    f.item("duplicateReceipt").click();
    if (f.item("duplicateDialog").open) f.item("duplicateDialog").close(choice);
    await flush();
}
test("レシート全体の流用：変更なしでも可。取消では送らず、現在の全業務値だけを別件作成する", async () => {
    const f = await fixture();
    assert.equal(f.item("duplicateReceipt").hidden,true);
    f.edit();
    assert.equal(f.item("duplicateReceipt").disabled,false);
    await duplicate(f,"cancel");
    assert.equal(f.sends.length,0);
    const original = structuredClone(f.data);
    const input = f.snapshot();
    input.transactionAt = "2027-02-01T10:11:12"; input.isProvisional = true;
    input.memo = "新規のメモ"; input.groups[0].memo = "科目";
    f.change("現在入力中の店");
    f.responses.push(created());
    await duplicate(f);
    assert.equal(f.sends.length,1);
    const sent = f.sends[0];
    assert.equal(sent.url,collection); assert.equal(sent.method,"POST");
    assert.equal(sent.actor,"original"); assert.match(sent.key,/^[0-9a-f-]{36}$/);
    assert.deepEqual(JSON.parse(JSON.stringify(sent.body)), {shopName:"現在入力中の店", transactionAt:"2027-02-01T10:11:12",
        paymentMethodId:"old", isProvisional:true, memo:"新規のメモ",
        groups:[{categoryId:"cat",memo:"科目",details:[{displayOrder:10,personIds:[second]}]}]});
    assert.deepEqual(f.data,original);
    assert.match(f.moves[0],/month=2027-02/);
});
test("レシート流用：画面が把握していない降格を先読みせず、新しい支払方法の作成結果に従う", async () => {
    for (const mine of [true, false]) {
        const f = await fixture();
        f.owned = false;
        f.extraMethods = [{ paymentMethodId: "mine", ownerPersonId: "me" }];
        await f.restore(); // Adminとして他人の支払方法の元取引を開く。
        f.edit();
        const selected = mine ? "mine" : "old";
        f.snapshot().paymentMethodId = f.item("paymentMethodId").value = selected;
        f.change("別件");
        const reads = f.reads.length;
        f.item("duplicateReceipt").click();
        assert.equal(f.item("duplicateDialog").open, true);
        f.role = "Editor"; // 別端末で降格。画面にはまだ通知されていない。
        f.responses.push(mine ? created() : problem(403, "forbidden"));
        f.item("duplicateDialog").close("duplicate");
        await flush();
        assert.deepEqual(f.sends.map(s => [s.method, s.url, s.body.paymentMethodId]), [["POST", collection, selected]]);
        assert.equal(f.moves.length, mine ? 1 : 0);
        if (mine) assert.deepEqual(f.reads.slice(reads), []);
        else {
            assert.equal(f.reads[reads], "/ledgers/" + ledgerId);
            assert.equal(f.item("duplicateReceipt").hidden, true);
            await duplicate(f);
            assert.equal(f.sends.length, 1);
        }
    }
});
test("レシート全体の流用：元IDを指す201は確定しない。未編集でも別件POSTは同一要求だけを再送する", async () => {
    const f = await fixture(); f.edit();
    f.responses.push(created(receiptId)); await duplicate(f);
    const frozen=JSON.stringify(f.sends[0].body), key=f.sends[0].key;
    assert.equal(f.moves.length,0); assert.equal(f.item("retrySave").hidden,false);
    assert.equal(f.item("duplicateReceipt").hidden,true);
    await f.restore(); await duplicate(f); await f.submit();
    assert.equal(f.sends.length,1);
    f.responses.push(problem(403,"forbidden")); await f.retry();
    assert.equal(f.moves.length,0); assert.equal(f.item("retrySave").hidden,false);
    f.responses.push(created()); await f.retry();
    assert.deepEqual(f.sends.map(x=>[x.url,x.method,x.key,JSON.stringify(x.body)]),
        Array(3).fill([collection,"POST",key,frozen]));
    assert.equal(f.moves.length,1);
});
test("レシート全体の流用：競合・権限喪失・送信前の別本人では複製せず、POSTの404は元レシートの消失にしない", async () => {
    for (const state of ["Viewer","失権","競合","別本人"]) {
        const f = await fixture(state === "Viewer" ? state : "Editor"); f.edit();
        if (state === "失権") { f.owned=false; await f.restore(); }
        if (state === "競合") { f.responses.push(problem(409,"revision_conflict")); await f.submit(); }
        if (state === "別本人") f.account="changed";
        await duplicate(f);
        assert.equal(f.sends.filter(x=>x.method==="POST").length,0);
    }
    const f = await fixture(); f.edit();
    f.responses.push(problem(404,"not_found")); await duplicate(f);
    assert.equal(f.item("duplicateReceipt").hidden,false); assert.equal(f.item("duplicateReceipt").disabled,false);
    assert.equal(f.item("reloadConflict").hidden,true); assert.equal(f.moves.length,0);
    f.responses.push(created()); await duplicate(f);
    assert.notEqual(f.sends[0].key,f.sends[1].key); assert.equal(f.moves.length,1);
});
