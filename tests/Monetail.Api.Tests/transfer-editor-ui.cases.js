"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const script = name => fs.readFileSync(path.join(__dirname, "../../src/Monetail.Api/Pages", name + ".js"), "utf8");
const ledger = "54662d83-c56d-453e-8dff-6abd15553c6d";
const transfer = "01958598-708d-71cc-b736-aa616ad664bb";
const revision = "ce69cb11-4475-4fab-81aa-40a8e74ba237";
const other = "6b8bdd0d-91b9-40af-9873-32b930f89f14";
const root = "/ledgers/" + ledger, list = root + "/transfers", target = list + "/" + transfer;
const tick = () => new Promise(resolve => setImmediate(resolve));
const prefix = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#";
const problem = (status, code, extra = {}) => Response.json({ type: prefix + code, title: code, detail: code, status, ...extra },
    {status, headers: {"Content-Type":"application/problem+json"}});
const ok = () => new Response(null, { status:204 });
const api = { AuthPasskeys: { isEmptyStoreFailure: async () => false } };
vm.runInNewContext(script("BusinessHttp"), { window:api, TextDecoder });

async function fixture(role = "Admin", existing = true) {
    const f = { role, account:"本人", person:"me", foreign:false, members:true, reads:[], sends:[], responses:[], moves:[] };
    const fixed = { transactionAt:"2027-01-12T12:30:00", name:"入金", fromPaymentMethodId:"a", toPaymentMethodId:"b", amount:100, memo:null };
    f.record = { ...fixed, revision, transferId:transfer };
    let draft, modified, cb, hide, restore, life = new AbortController();
    const elements = new Map();
    const item = id => {
        if (!elements.has(id)) elements.set(id, { hidden:true, value:"", handlers:{}, focus(){},
            addEventListener(k,h){ this.handlers[k]=h; }, fire(k="click"){return this.handlers[k]?.({preventDefault(){}});},
            showModal(){ this.open=true; }, close(k){this.open=false;this.returnValue=k;this.fire("close");} });
        return elements.get(id);
    };
    const http = {
        ...api.BusinessHttp, sameId:(a,b)=>!!a && a===b, isId:v=>typeof v==="string" && !!v,
        account:async()=>({authUserId:f.account}),
        async get(p) {
            f.reads.push(p);
            if (p===f.failPath) throw Object.assign(Error(),{status:f.failStatus});
            if (p===root) {
                const member=Array.isArray(f.members)?f.members.shift():f.members;
                if (member==="unconfirmed") throw Error();
                if (member===false) throw Object.assign(Error(),{status:404,code:"not_found"});
                return {ledgerId:ledger, role:f.role, myPersonId:f.person};
            }
            if (p===target) {
                if (f.missing) throw Object.assign(Error(),{status:404,code:"not_found"});
                return structuredClone(f.record);
            }
            return {};
        },
        async send(url,body,opts) {
            if (f.account!==opts.expectedAuthUserId) throw Object.assign(Error(),{accountChanged:true});
            opts.beforeSend(); f.sends.push({url,body:structuredClone(body),key:opts.key,method:opts.method,actor:opts.expectedAuthUserId});
            const res=f.responses.shift(); if (!res) throw Error("送信後の切断");
            return res;
        }
    };
    const window={addEventListener(){},removeEventListener(){},BusinessHttp:http,
        AuthPasskeys:{pageLifetime(h,r){hide=h; restore=r;return ()=>life.signal;},signIn:async()=>{}},
        TransferFormFields:{detail:d=>d,masters: m=>({ledger:m,methods:["a","b","c"].map(i=>({paymentMethodId:i,
            ownerPersonId:i==="c" || (i==="b" && f.foreign)?"other":"me"}))}),
            canWrite(data,row){return data.ledger.role==="Admin" || data.ledger.role==="Editor" && !!data.ledger.myPersonId &&
                [row.fromPaymentMethodId,row.toPaymentMethodId].every(i=>data.methods.find(m=>m.paymentMethodId===i)?.ownerPersonId===data.ledger.myPersonId);},
            buildFields(change){cb=change;return {
                load(_m,d){ if (d || !draft) {const {revision:_r, transferId:_id,...input}=d??fixed;draft={...input};modified=false;}
                    for(const k of ["fromPaymentMethodId","toPaymentMethodId"])item(k).value=draft[k];},
                modified:()=>modified,snapshot:()=>draft && structuredClone(draft),clearErrors(){},clear(){draft=null;},showErrors:e=>Object.keys(e.errors??{}).join()
            };}
        }};
    vm.runInNewContext(script("TransferEditor"), {window,document:{getElementById:item},crypto,URL,URLSearchParams,
        location:{origin:"https://example.test",pathname:existing?"/transfers/detail":"/transfers/new",
            search:"?ledgerId="+ledger+"&month=2027-01"+(existing?"&transferId="+transfer:""),replace:u=>f.moves.push(u)}});
    await tick();
    return Object.assign(f,{item, draft:()=>draft,edit:()=>item("editTransfer").fire(),
        change(v){Object.assign(draft,v); for (const k of ["fromPaymentMethodId","toPaymentMethodId"])item(k).value=draft[k];modified=true;cb();},
        submit:async()=>{item("transferForm").fire("submit");await tick();},
        retry:async()=>{await item("retrySave").fire();await tick();},
        reload:async()=>{await item("reloadConflict").fire();await tick();},
        restore:async()=>{life.abort();hide();life=new AbortController();await restore();},
        duplicate:async(confirm)=>{item("duplicateTransfer").fire();if(item("duplicateDialog").open)item("duplicateDialog").close(confirm?"duplicate":"cancel");await tick();},
        remove:async(confirm)=>{item("deleteTransfer").fire();if(item("deleteDialog").open)item("deleteDialog").close(confirm?"delete":"cancel");await tick();}});
}
test("振替：新規の201空・Location、同一本人、保存月と選択一覧を確認する",async()=>{
    const f=await fixture("Editor",false);f.change({transactionAt:"2027-05-01T00:00:00"});
    f.responses.push(new Response(null,{status:201,headers:{Location:target}}));await f.submit();
    assert.equal(f.sends[0].method,"POST");assert.equal(f.sends[0].actor,"本人");assert.ok(f.sends[0].key);
    assert.equal("revision" in f.sends[0].body,false);
    assert.match(f.moves[0],/month=2027-05&view=transfers/);
});
test("振替：別資源のLocationや本文付き201なら結果不明を保持し新しい要求を作らない",async()=>{
    for(const res of [new Response(null,{status:201,headers:{Location:target.replace("/transfers/","/receipts/")}}),
        new Response("{}",{status:201,headers:{Location:target}})]) {
        const f=await fixture("Admin",false);f.responses.push(res);await f.submit();
        assert.equal(f.item("retrySave").hidden,false);assert.equal(f.item("entry").disabled,true);assert.equal(f.moves.length,0);
        await f.submit();assert.equal(f.sends.length,1);
    }
});
test("振替：PUTは保存版、DELETEは元の版のクエリだけ。取消やGET失敗で再送しない",async()=>{
    const f=await fixture();f.edit();f.change({amount:132});f.responses.push(ok());await f.submit();
    assert.equal(f.sends[0].method,"PUT");assert.equal(f.sends[0].body.revision,revision);assert.equal(f.sends[0].body.amount,132);assert.equal(f.moves.length,1);
    const d=await fixture();d.edit();d.change({transactionAt:"2027-09-01T00:00:00"});await d.remove(false);assert.equal(d.sends.length,0);
    d.responses.push(ok());await d.remove(true);assert.equal(d.sends[0].method,"DELETE");
    assert.equal(d.sends[0].url,target+"?revision="+revision);assert.equal(d.sends[0].body,undefined);assert.match(d.moves[0],/month=2027-01/);
});
test("振替：Viewer・本人対応なしは閲覧のみ、Editorは旧両口座と更新後両口座の所有権が必要",async()=>{
    for(const [role,foreign,person] of [["Viewer",false,"me"],["Editor",true,"me"],["Editor",false,null]]) {
        const f=await fixture(role);f.foreign=foreign;f.person=person;await f.restore();
        assert.equal(f.item("editTransfer").hidden,true);assert.equal(f.item("deleteTransfer").hidden,true);
        f.edit();await f.remove(true);await f.submit();assert.equal(f.sends.length,0);
    }
    const f=await fixture("Editor");f.edit();f.change({toPaymentMethodId:"c"});assert.equal(f.item("saveTransfer").disabled,true);
    await f.submit();assert.equal(f.sends.length,0);assert.equal(f.item("deleteTransfer").hidden,false);
});
test("振替：409では旧入力を維持し、明示破棄後は降格しても最新詳細を閲覧できる",async()=>{
    for(const lost of ["role","owner"]) {
        const f=await fixture("Editor");f.edit();f.change({memo:"下書き"});
        const reads=f.reads.length;f.responses.push(problem(409,"revision_conflict"));await f.submit();
        assert.equal(f.draft().memo,"下書き");assert.equal(f.reads.length,reads);assert.equal(f.item("reloadConflict").hidden,false);
        if(lost==="role") f.role="Viewer";else f.foreign=true;
        f.record={...f.record,memo:"別の更新",revision:other};
        await f.reload();assert.equal(f.draft().memo,"別の更新");assert.equal(f.item("deleteTransfer").hidden,true);assert.equal(f.sends.length,1);
    }
});
test("振替：競合後の404で参加再確認が失敗しても、明示再確認後は元の月へ戻る",async()=>{
    const f=await fixture();f.edit();f.responses.push(problem(409,"revision_conflict"));await f.submit();
    f.missing=true;f.members=[true,"unconfirmed",true];await f.reload();assert.equal(f.moves.length,0);
    await f.item("reload").fire();assert.match(f.moves[0],/month=2027-01&view=transfers/);assert.equal(f.sends.length,1);
});
test("振替：結果不明時の復帰で改変・自動書込せず、同じ版・内容・要求IDを明示再送",async()=>{
    const f=await fixture("Editor");f.edit();f.change({memo:"固定"});await f.submit();
    assert.equal(f.item("retrySave").hidden,false);f.person=null;await f.restore();assert.equal(f.sends.length,1);
    assert.equal(f.item("retrySave").hidden,false);
    f.responses.push(ok());await f.retry();assert.deepEqual(f.sends[1],f.sends[0]);assert.equal(f.moves.length,1);
});
test("振替：本人変更では送信前に破棄、参加喪失では復帰後も古い要求を再送しない",async()=>{
    const f=await fixture();f.edit();f.account="別人";await f.submit();assert.equal(f.sends.length,0);assert.equal(f.draft(),null);
    const d=await fixture();d.edit();await d.submit();d.members=false;await d.restore();await d.retry();
    assert.equal(d.sends.length,1);assert.equal(d.item("transferForm").hidden,true);assert.equal(d.draft(),null);
});
test("振替：PUTのマスタ変更は元・先だけを受理、入力と版を保ち人物・支払方法のみ再取得",async()=>{
    for(const field of ["fromPaymentMethodId","toPaymentMethodId"]){
        const f=await fixture();f.edit();f.change({memo:"維持"});const n=f.reads.length;
        f.responses.push(problem(400,"master_changed",{field}));await f.submit();
        assert.deepEqual(f.reads.slice(n),[root+"/people",root+"/payment-methods"]);assert.equal(f.draft().memo,"維持");
        assert.equal(f.item("saveTransfer").disabled,true);assert.equal(f.item("retrySave").hidden,true);
        f.change({memo:"変更"});assert.equal(f.item("saveTransfer").disabled,false);f.responses.push(ok());await f.submit();
        assert.equal(f.sends[1].body.revision,revision);
    }
    for(const [method,field] of [["POST","fromPaymentMethodId"],["DELETE","toPaymentMethodId"],["PUT","paymentMethodId"],["PUT",undefined]]) {
        assert.equal((await api.BusinessHttp.transferFailure(problem(400,"master_changed",{field}),method)).outcomeUnknown,true);
    }
});
test("振替：結果不明後の後続拒否は初回結果を断定せず、要求競合の後も新規送信しない",async()=>{
    const f=await fixture();f.edit();await f.submit();const n=f.reads.length;
    f.responses.push(problem(400,"master_changed",{field:"fromPaymentMethodId"}));await f.retry();
    assert.equal(f.reads.length,n);assert.match(f.item("message").textContent,/不明/);assert.equal(f.item("retrySave").hidden,false);
    f.responses.push(problem(422,"request_conflict"));await f.retry();assert.match(f.item("message").textContent,/不明/);
    assert.equal(f.item("retrySave").hidden,true);await f.submit();assert.equal(f.sends.length,3);
});
test("振替：正規拒否の再取得が失敗しても、復帰後に拒否済みPUTを結果不明や自動送信にしない",async()=>{
    const f=await fixture("Editor");f.edit();f.change({name:"継続"});
    f.failPath=root+"/people";f.failStatus=401;f.responses.push(problem(400,"master_changed",{field:"fromPaymentMethodId"}));
    await f.submit();assert.equal(f.item("login").hidden,false);f.failPath=null;await f.restore();assert.equal(f.sends.length,1);
    assert.equal(f.item("retrySave").hidden,true);assert.equal(f.draft().name,"継続");
    f.foreign=true;await f.restore();f.foreign=false;await f.restore();assert.equal(f.item("entry").disabled,true);assert.equal(f.item("editTransfer").hidden,true);
});

test("振替：最新詳細の元・先を解決できないときはIDを代わりに表示せず、読取だけを再試行する",async()=>{
    const f=await fixture();
    f.record.toPaymentMethodId="未確認";await f.restore();
    assert.equal(f.item("transferForm").hidden,true);assert.equal(f.item("reload").hidden,false);
    f.record.toPaymentMethodId="b";await f.item("reload").fire();
    assert.equal(f.draft().toPaymentMethodId,"b");assert.equal(f.item("transferForm").hidden,false);assert.equal(f.sends.length,0);
});
test("振替流用：現在の6入力を確認して新規POSTし、元版・元IDを送らず入力月へ戻る", async () => {
    const f = await fixture("Editor");
    const original = structuredClone(f.record);
    assert.equal(f.item("duplicateTransfer").hidden, true);
    f.edit();
    const input = { transactionAt: "2027-05-02T04:23:01", name: "振替を流用", fromPaymentMethodId: "b",
        toPaymentMethodId: "a", amount: 312, memo: "新規側だけ" };
    f.change(input);
    f.item("duplicateTransfer").fire();
    assert.equal(f.item("duplicateDialog").open, true);
    assert.match(f.item("duplicateSummary").textContent, /振替を流用/);
    assert.equal(f.sends.length, 0);
    f.item("duplicateDialog").close("cancel");
    await tick();
    assert.deepEqual(f.draft(), input);
    assert.equal(f.sends.length, 0);
    f.responses.push(new Response(null, {status: 201, headers: {Location: list + "/" + other}}));
    await f.duplicate(true);
    assert.deepEqual(f.sends.map(s => [s.url, s.method, s.body, s.actor]), [[list, "POST", input, "本人"]]);
    assert.deepEqual(f.record, original);
    assert.match(f.moves[0], /month=2027-05&view=transfers/);
    await f.duplicate(true);
    await f.submit();
    assert.equal(f.sends.length, 1);
});
test("振替流用：未通知の降格は新しい両口座で作成を判定し、拒否後に判明した失権では停止", async () => {
    for (const mine of [true, false]) {
        const f = await fixture();
        f.record.fromPaymentMethodId = "c"; // 元振替は他人の口座から本人の口座への振替。
        await f.restore();
        f.edit();
        const from = mine ? "a" : "c";
        f.change({ fromPaymentMethodId: from, toPaymentMethodId: "b" });
        const reads = f.reads.length;
        f.item("duplicateTransfer").fire();
        assert.equal(f.item("duplicateDialog").open, true);
        f.role = "Editor";
        f.responses.push(mine ? new Response(null, {status: 201, headers: {Location: list + "/" + other}}) :
            problem(403, "forbidden"));
        f.item("duplicateDialog").close("duplicate");
        await tick();
        assert.deepEqual(f.sends.map(s => [s.method, s.url, s.body.fromPaymentMethodId, s.body.toPaymentMethodId]),
            [["POST", list, from, "b"]]);
        assert.equal(f.moves.length, mine ? 1 : 0);
        if (mine) assert.deepEqual(f.reads.slice(reads), []);
        else {
            assert.equal(f.reads[reads], root);
            assert.equal(f.item("duplicateTransfer").hidden, true);
            await f.duplicate(true);
            assert.equal(f.sends.length, 1);
        }
    }
});
test("振替流用：新規・閲覧・失権・競合・入力不備では流用を開始しない", async () => {
    for (const role of ["Admin", "Editor", "Viewer"]) {
        const f = await fixture(role, false);
        await f.duplicate(true);
        assert.equal(f.sends.length, 0);
    }
    const viewer = await fixture("Viewer");
    viewer.edit();
    await viewer.duplicate(true);
    assert.equal(viewer.sends.length, 0);
    const old = await fixture("Editor");
    old.foreign = true;
    await old.restore();
    old.edit();
    await old.duplicate(true);
    assert.equal(old.sends.length, 0);
    const f = await fixture("Editor");
    f.edit();
    f.change({toPaymentMethodId: "c"});
    await f.duplicate(true);
    assert.equal(f.sends.length, 0);
    f.change({toPaymentMethodId: "b"});
    f.responses.push(problem(409, "revision_conflict"));
    await f.submit();
    await f.duplicate(true);
    assert.equal(f.sends.length, 1);
});
test("振替流用：元振替を指すLocationは採用せず、復帰後も固定POSTだけを明示再送する", async () => {
    const f = await fixture();
    f.edit();
    f.change({name: "もう一件"});
    f.responses.push(new Response(null, {status: 201, headers: {Location: target}}));
    await f.duplicate(true);
    assert.equal(f.moves.length, 0);
    assert.equal(f.item("retrySave").hidden, false);
    await f.restore();
    await f.duplicate(true);
    await f.submit();
    assert.equal(f.sends.length, 1);
    f.responses.push(new Response(null, {status: 201, headers: {Location: list + "/" + other}}));
    await f.retry();
    assert.equal(f.sends[1].method, "POST");
    assert.equal(f.sends[1].url, list);
    assert.deepEqual(f.sends[1], f.sends[0]);
    assert.equal(f.moves.length, 1);
});
test("振替流用：POSTの404は元振替の消失ではなく参加確認。確認中に離脱した操作は再開しない", async () => {
    const f = await fixture("Editor");
    f.edit();
    f.change({name: "維持"});
    f.responses.push(problem(404, "not_found"));
    await f.duplicate(true);
    assert.equal(f.draft().name, "維持");
    assert.equal(f.item("duplicateTransfer").hidden, false);
    assert.equal(f.item("saveTransfer").disabled, false);
    f.item("duplicateTransfer").fire();
    await f.restore();
    assert.equal(f.item("duplicateDialog").open, false);
    assert.equal(f.sends.length, 1);
});
