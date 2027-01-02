"use strict";
const test = require("node:test");
const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const pages = path.resolve(__dirname, "../../src/Monetail.Api/Pages");
const window = {};
for (const name of ["BusinessHttp.js", "ReceiptFormFields.js"])
    vm.runInNewContext(readFileSync(path.join(pages, name), "utf8"), { window, TextDecoder });
const id = n => "00000000-0000-4000-a000-" + String(n).padStart(12, "0");
function example() {
    return {
        receiptId: id(1), revision: id(2), paymentMethodId: id(3), transactionAt: "2028-02-29T23:59:59",
        totalAmount: 0, shopName: "店名", shopLocation: null, memo: null, isProvisional: false,
        taxInclusionMode: "Exclusive", taxRoundingMode: "Floor", recurrenceInterval: null, recurrenceUnit: null,
        groups: [{ groupId: id(4), categoryId: id(5), memo: null, details: [{
            detailId: id(6), displayOrder: 12, name: "品名", unitPrice: -2147483648, quantity: 1, discountAmount: 0,
            discountRate: "100.00", taxRate: "0.00", expenseType: "Fixed", occurrenceType: "Regular", memo: "メモ", personIds: [id(7)]
        }] }]
    };
}
const validate = value => window.ReceiptFormFields.detail(value, id(1));
test("Webレシート詳細：時刻・疎な同順位と明細IDをそのまま採用、未知の応答拡張も受け付ける", () => {
    const row = example();
    row.extra = { value: "拡張" };
    row.groups[0].details.push({ ...row.groups[0].details[0], detailId: id(8), taxRate: null });
    assert.equal(validate(row), row);
    for (const rate of ["0", "0.00", "1.0000000000000000000000000001", "79228162514264337593543950335"]) {
        row.groups[0].details[0].taxRate = rate;
        assert.equal(validate(row), row);
    }
});
test("Webレシート詳細：対象・版・既存子ID・人物の重複や欠落では編集を始めない", () => {
    for (const change of [
        r => r.receiptId = id(7), r => delete r.revision, r => r.paymentMethodId = "bad",
        r => r.groups.push({ ...r.groups[0], groupId: id(9) }),
        r => r.groups.push({ ...r.groups[0], categoryId: id(9) }),
        r => r.groups[0].details.push({ ...r.groups[0].details[0] }),
        r => delete r.groups[0].details[0].detailId,
        r => r.groups[0].details[0].personIds.push(id(7).toUpperCase()),
        r => r.groups[0].details[0].personIds = null
    ]) {
        const row = example();
        change(row);
        assert.throws(() => validate(row), /レシート詳細/);
    }
});
test("Webレシート詳細：必須キー・型・日時・保存値の桁数を丸めや既定値で補わない", () => {
    for (const change of [
        r => r.transactionAt = "2027-02-29T15:15:15", r => r.transactionAt = "2028-02-29T24:00:00",
        r => delete r.shopLocation, r => r.groups[0].memo = 12, r => r.isProvisional = 1,
        r => r.taxRoundingMode = "undefined", r => r.recurrenceUnit = "Week",
        r => r.groups[0].details[0].unitPrice = 2147483648, r => r.groups[0].details[0].displayOrder = -1,
        r => r.groups[0].details[0].quantity = 0, r => r.groups[0].details[0].taxRate = 0,
        r => r.groups[0].details[0].discountRate = "100.00000000000000000000000001",
        r => r.groups[0].details[0].taxRate = "79228162514264337593543950336",
        r => r.groups[0].details[0].taxRate = "0.00000000000000000000000000001"
    ]) {
        const row = example();
        change(row);
        assert.throws(() => validate(row), /レシート詳細/);
    }
});
test("Webレシート詳細：保存済み合計は必須のInt32として受け取る", () => {
    for (const totalAmount of [-2147483648, 0, 2147483647]) {
        const row = { ...example(), totalAmount };
        assert.equal(validate(row).totalAmount, totalAmount);
    }
    const missing = example();
    delete missing.totalAmount;
    assert.throws(() => validate(missing), /レシート詳細/);
    for (const totalAmount of [null, "100", true, 1.5, -2147483649, 2147483648])
        assert.throws(() => validate({ ...example(), totalAmount }), /レシート詳細/);
});
test("WebレシートPUT：正規のmaster_changedだけを対象別マスタ再取得に使用する", async () => {
    const type = "https://github.com/k-o-a-b-c/monetail/blob/main/docs/specs/api/common/errors.md#master_changed";
    const problem = { type, status: 400, title: "参照しているマスタが変更されています。", detail: "取引日に有効なマスタを指定してください。" };
    const response = (body, status = 400, media = "application/problem+json; charset=utf-8") =>
        new Response(JSON.stringify(body), { status, headers: { "Content-Type": media } });
    const groups = [{ details: [{ personIds: [id(7)] }] },
        { details: [{ personIds: [] }, { personIds: [id(7), id(8)] }] }];
    const classify = r => window.BusinessHttp.failure(r, false, true, groups);
    for (const field of ["paymentMethodId", "groups[0].categoryId", "groups[0].details[0].expenseType",
        "groups[1].details[1].taxRate", "groups[1].details[1].personIds[1]"]) {
        const error = await classify(response({ ...problem, field, extra: "未知の拡張" }));
        assert.equal(error.outcomeUnknown, false);
        assert.equal(error.code, "master_changed");
        assert.equal(error.status, 400);
        assert.equal(error.field, field);
    }
    const body = { ...problem, field: "paymentMethodId" };
    for (const r of [response(problem), response({ ...body, status: 409 }), response(body, 409),
        response({ ...body, status: 409 }, 409), response(body, 400, "application/json"),
        ...[null, {}, 2, "fromPaymentMethodId", "groups[-1].categoryId", "groups[00].categoryId",
            "groups[2].categoryId", "groups[0].details[1].taxRate", "groups[1].details[0].personIds[0]",
            "groups[1].details[1].personIds[2]", "groups[999999999999999999999].categoryId",
            "groups[1].details[0].personIds", "groups[1].details[0].unitPrice"].map(field => response({ ...body, field })),
        ...["errors", "latest", "permissions"].map(key => response({ ...body, [key]: null })),
        response({ ...body, type: type.replace("master_changed", "invalid_input") })]) {
        const error = await classify(r);
        assert.equal(error.outcomeUnknown, true);
        assert.equal(error.field, undefined);
    }
    for (const flags of [[], [true], [false, true], [false, true, true], [false, true, {}]])
        assert.equal((await window.BusinessHttp.failure(response(body), ...flags)).outcomeUnknown, true);
});
