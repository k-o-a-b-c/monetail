"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const root = path.resolve(__dirname, "../../src");
const uuid = n => "00000000-0000-4000-8000-" + String(n).padStart(12, "0");
const from = uuid(21), to = uuid(22), other = uuid(23);
const mine = uuid(11), theirs = uuid(12);
const date = "2028-02-29";
const record = () => ({
    transferId: uuid(1), revision: uuid(2), transactionAt: date + "T03:04:15", name: "移動",
    fromPaymentMethodId: from, toPaymentMethodId: to, amount: 7, memo: null
});
function fixtures() {
    const row = { validFrom: null, validTo: null };
    return {
        people: [{ ...row, personId: theirs, name: "花子" }, { ...row, personId: mine, name: "太郎" }],
        paymentMethods: [
            { ...row, paymentMethodId: other, ownerPersonId: theirs, name: "現金" },
            { ...row, paymentMethodId: to, ownerPersonId: mine, name: "口座" },
            { ...row, paymentMethodId: from, ownerPersonId: mine, name: "現金" }
        ]
    };
}
// 通信・画面遷移を含まないフォーム状態を実製品JSで検証。実ブラウザーの制約検証を置き換えない。
function setup() {
    const fields = {};
    const ids = ["transferForm", "transactionAt", "name", "fromPaymentMethodId", "toPaymentMethodId", "amount", "memo", "transferPairError"];
    for (const id of ids) fields[id] = {
        id, value: "", options: [], validity: { badInput: false },
        get selectedOptions() { return this.options.filter(o => o.value === this.value); },
        get valueAsNumber() { return Number(this.value); },
        add(o) { this.options.push(o); },
        replaceChildren(...items) { this.options = items; this.value = items[0]?.value ?? ""; },
        setCustomValidity(message) { this.message = message; },
        addEventListener(_, fn) { this.input = fn; },
        checkValidity() { return ids.every(k => !fields[k].message); },
        reset() { for (const node of Object.values(fields)) node.value = ""; },
        querySelectorAll() { return []; }
    };
    const window = {};
    const ctx = { window, document: { getElementById: k => fields[k] }, Option: class {
        constructor(text, value) { this.textContent = text; this.value = value; }
    } };
    for (const script of ["Monetail.Authentication/Pages/PasskeyClient.js", "Monetail.Api/Pages/BusinessHttp.js",
        "Monetail.Api/Pages/TransferFormFields.js"])
        vm.runInNewContext(fs.readFileSync(path.join(root, script), "utf8"), ctx);
    const api = window.TransferFormFields;
    const master = (role = "Admin", source = fixtures(), myPersonId = mine) => api.masters({ role, myPersonId }, source, source);
    const editor = api.buildFields(() => {});
    function input(key, value) {
        fields[key].value = value;
        fields.transferForm.input({ target: fields[key] });
    }
    return { fields, api, master, editor, input };
}
test("Web振替フォーム：詳細のID・版・実日時・金額・元先・メモを検証する", () => {
    const { api } = setup();
    const row = record();
    assert.equal(api.detail(row, row.transferId), row);
    for (const v of [1, 2147483647]) assert.equal(api.validRow({ ...row, amount: v }), true);
    for (const v of [0, -1, 2147483648, 1.5, "7"]) assert.equal(api.validRow({ ...row, amount: v }), false);
    for (const patch of [{ transferId: null }, { transactionAt: "2027-02-29T23:00:01" }, { transactionAt: date + "T24:00:00" },
        { fromPaymentMethodId: to.replaceAll("-", "") }, { toPaymentMethodId: null }, { memo: undefined },
        { memo: "複数\n行" }, { name: "　" }, { name: "名".repeat(101) }]) assert.equal(api.validRow({ ...row, ...patch }), false);
    assert.throws(() => api.detail(row, uuid(99)));
    assert.throws(() => api.detail({ ...row, revision: uuid(2).replace("-4000-", "-7000-") }, row.transferId));
    assert.throws(() => api.detail({ ...row, revision: null }, row.transferId));
});
test("Web振替フォーム：人物・支払方法の照合、本人優先、両側の所有権を確認する", () => {
    const { api, master } = setup();
    const row = record();
    const data = master();
    assert.equal(api.methodLabel(data, other), "（花子）現金");
    assert.equal(api.methodLabel(data, from.replaceAll("-", "")), "現金");
    assert.equal(api.methodLabel(master("Admin", fixtures(), null), from), "（太郎）現金");
    assert.equal(api.methodLabel(data, uuid(80)), null);
    assert.equal(api.canWrite(master("Editor"), row), true);
    for (const edit of [{ fromPaymentMethodId: other }, { toPaymentMethodId: other }])
        assert.equal(api.canWrite(master("Editor"), { ...row, ...edit }), false);
    assert.equal(api.canWrite(master("Viewer"), row), false);
    assert.equal(api.canWrite(master("Editor", fixtures(), null), row), false);
    for (const mutate of [x => x.people.push({ ...x.people[0], personId: theirs.replaceAll("-", "") }),
        x => x.paymentMethods[1].ownerPersonId = uuid(99), x => x.people[0].validFrom = "2027-02-29",
        x => { x.paymentMethods[0].validFrom = "2028-03-01"; x.paymentMethods[0].validTo = date; }]) {
        const x = fixtures();
        mutate(x);
        assert.throws(() => master("Admin", x));
    }
});
test("Web振替フォーム：新規は両側未選択・当日0時。同じ元先を保持し、修正後は6項目のみ送信する", () => {
    const { master, fields, editor, input } = setup();
    editor.load(master());
    assert.match(fields.transactionAt.value, /^\d{4}-\d{2}-\d{2}T00:00/);
    assert.equal(fields.fromPaymentMethodId.value, "");
    assert.equal(fields.toPaymentMethodId.value, "");
    assert.equal(editor.modified(), false);
    assert.deepEqual(fields.toPaymentMethodId.options.map(o => o.textContent), ["選択してください", "口座", "現金", "（花子）現金"]);
    input("name", "　移動　");
    input("amount", "2147483647");
    input("memo", "　");
    input("transactionAt", date + "T12:45");
    input("fromPaymentMethodId", from);
    input("toPaymentMethodId", from);
    assert.equal(fields.transferPairError.hidden, false);
    assert.equal(editor.snapshot(), null);
    assert.equal(fields.toPaymentMethodId.value, from);
    input("toPaymentMethodId", to);
    assert.equal(fields.transferPairError.hidden, true);
    assert.deepEqual(JSON.parse(JSON.stringify(editor.snapshot())), {
        transactionAt: date + "T12:45:00", name: "移動", fromPaymentMethodId: from, toPaymentMethodId: to, amount: 2147483647, memo: null
    });
    for (const amount of ["0", "2.5", "2147483648"]) {
        input("amount", amount);
        assert.equal(editor.snapshot(), null);
    }
});
test("Web振替フォーム：適用日の両端・範囲外・日時入力途中・マスタ再取得でドラフトと選択を保持する", () => {
    const { master, editor, input, fields } = setup();
    const x = fixtures();
    x.people[1].validFrom = date;
    x.paymentMethods[1].validTo = date;
    const saved = record();
    editor.load(master("Editor", x), saved);
    assert.equal(editor.modified(), false);
    assert.equal(editor.snapshot().transactionAt, saved.transactionAt);
    input("name", "編集中");
    for (const time of ["", "2028-02-28T23:59:59", "2028-03-01T00:00:00"]) {
        input("transactionAt", time);
        assert.equal(editor.snapshot(), null);
        assert.equal(fields.fromPaymentMethodId.value, from);
        assert.equal(fields.toPaymentMethodId.value, to);
    }
    input("transactionAt", saved.transactionAt);
    assert.equal(editor.snapshot().name, "編集中");
    x.paymentMethods.splice(1, 1);
    editor.load(master("Editor", x));
    assert.equal(editor.snapshot(), null);
    assert.equal(fields.toPaymentMethodId.value, to);
    assert.equal(fields.name.value, "編集中");
    editor.load(master("Editor"));
    assert.equal(editor.snapshot().name, "編集中");
    editor.load(master("Viewer"), { ...saved, toPaymentMethodId: other });
    assert.equal(fields.toPaymentMethodId.selectedOptions[0].textContent, "（花子）現金");
    assert.equal(editor.snapshot(), null);
    assert.equal(editor.modified(), false);
    editor.clear();
    assert.equal(editor.modified(), false);
    assert.equal(editor.snapshot(), null);
});
