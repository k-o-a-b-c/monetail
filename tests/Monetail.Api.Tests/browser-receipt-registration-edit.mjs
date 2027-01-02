import assert from "node:assert/strict";

// 一時DBの登録済みレシートに、画面から新規登録するだけでは生じない飛び番・同順位を用意する。
async function prepareOrderFixture(page, api) {
    return page.evaluate(async api => {
        async function read() {
            const response = await fetch(api, { cache: "no-store" });
            if (response.status !== 200) throw Error("レシートfixtureの取得失敗: " + response.status);
            return response.json();
        }
        const { receiptId, totalAmount, ...body } = await read();
        const [detail] = body.groups[0].details;
        detail.displayOrder = 7;
        const { detailId, ...values } = detail;
        for (const name of ["同順位A", "同順位B"]) {
            body.groups[0].details.push({ ...values, name, displayOrder: 19, quantity: 1, unitPrice: 1 });
        }
        const csrf = await (await fetch("/auth/csrf")).json();
        const updated = await fetch(api, {
            method: "PUT", headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": csrf.token,
                "Idempotency-Key": '"' + crypto.randomUUID() + '"' }, body: JSON.stringify(body)
        });
        if (updated.status !== 204) throw Error("レシートfixtureの準備失敗: " + updated.status);
        return read();
    }, api);
}

export async function verifyReceiptCorrections({ page, origin, ledgerId, month }) {
    const monthPage = origin + "/records?ledgerId=" + ledgerId + "&month=" + month;
    const collection = "/ledgers/" + ledgerId + "/receipts";
    const isMonth = url => url.pathname === collection && url.searchParams.get("month") === month;
    const name = "合計を確認して登録";
    const corrected = "訂正済みの店";
    const row = (tab, shop) => tab.locator("#rows tr").filter({ hasText: shop });
    const link = tab => row(tab, name).getByRole("link");
    await page.goto(monthPage);
    await link(page).waitFor();
    const target = new URL(await link(page).getAttribute("href"), origin);
    assert.equal(target.pathname, "/receipts/detail");
    const receiptId = target.searchParams.get("receiptId");
    assert.ok(receiptId);
    const api = collection + "/" + receiptId;
    const original = await prepareOrderFixture(page, api);
    const [group] = original.groups;
    assert.deepEqual(group.details.map(d => d.displayOrder), [7, 19, 19]);
    const keys = details => details.map(d => [d.detailId, d.displayOrder]);
    const writes = [], monthReads = [], staleReads = [];
    const stale = await page.context().newPage();
    stale.setDefaultTimeout(10_000);
    try {
        for (const tab of [page, stale]) {
            tab.on("request", req => {
                const url = new URL(req.url());
                if (url.pathname === api && ["PUT", "DELETE"].includes(req.method())) writes.push(req);
                if (isMonth(url) && req.method() === "GET" && tab === page) monthReads.push(req);
                if (url.pathname === api && req.method() === "GET" && tab === stale) staleReads.push(req);
            });
            if (tab === stale) await tab.goto(monthPage);
            await link(tab).click();
            await tab.waitForURL(url => url.pathname === target.pathname && url.searchParams.get("receiptId") === receiptId);
            await tab.locator("#editReceipt").click();
        }
        const response = (tab, method) => tab.waitForResponse(res =>
            new URL(res.url()).pathname === api && res.request().method() === method);
        await page.locator("#shopName").fill(corrected);
        await page.locator("[name=unitPrice]").first().fill("123");
        await page.locator("#previewTotal").filter({ hasText: /248\s*円/ }).waitFor();
        await page.route(isMonth, route => route.abort(), { times: 1 });
        const saved = response(page, "PUT");
        await page.locator("#saveReceipt").click();
        const put = await saved;
        assert.equal(put.status(), 204);
        const update = put.request().postDataJSON();
        assert.equal(update.revision, original.revision);
        assert.equal(update.groups[0].groupId, group.groupId);
        assert.deepEqual(keys(update.groups[0].details), keys(group.details));
        await page.locator("#retry").click();
        await row(page, corrected).filter({ hasText: /248\s*円/ }).waitFor();
        assert.equal(new URL(page.url()).searchParams.get("month"), month);
        assert.equal(monthReads.length, 2, "一覧取得失敗時はGETのみを再試行する");
        assert.equal(writes.length, 1);

        // 別タブは旧版のまま。新規明細はIDを持たず、競合後の再読込は利用者が選ぶ。
        await stale.locator("#shopName").fill("競合側の入力");
        await stale.locator('[data-action="add-detail"]').click();
        const added = stale.locator("fieldset.detail").last();
        await added.locator("[name=detailName]").fill("追加明細");
        await added.locator("[name=unitPrice]").fill("5");
        const conflict = response(stale, "PUT");
        await stale.locator("#saveReceipt").click();
        const rejected = await conflict;
        assert.equal(rejected.status(), 409);
        const old = rejected.request().postDataJSON();
        assert.equal(old.revision, original.revision);
        assert.deepEqual(old.groups[0].details.slice(0, 3).map(d => d.detailId), group.details.map(d => d.detailId));
        assert.deepEqual(old.groups[0].details.map(d => d.displayOrder), [0, 1, 2, 3]);
        assert.equal(old.groups[0].details.length, 4);
        assert.equal(Object.hasOwn(old.groups[0].details[3], "detailId"), false);
        await stale.locator("#reloadConflict").waitFor();
        assert.equal(await stale.locator("#shopName").inputValue(), "競合側の入力");
        assert.equal(await stale.locator("#saveReceipt").isDisabled(), true);
        assert.equal(await stale.locator("#duplicateReceipt:visible:enabled").count(), 0);
        assert.equal(staleReads.length, 1, "競合時は詳細を自動取得しない");
        const reloaded = response(stale, "GET");
        await stale.locator("#reloadConflict").click();
        const latest = await (await reloaded).json();
        assert.notEqual(latest.revision, original.revision);
        assert.equal(latest.shopName, corrected);
        assert.equal(latest.groups[0].groupId, group.groupId);
        assert.deepEqual(keys(latest.groups[0].details), keys(group.details));
        await stale.locator("#editReceipt").waitFor();
        assert.equal(staleReads.length, 2);

        const dialog = stale.locator("dialog[open]");
        await stale.locator("#deleteReceipt").click();
        await dialog.waitFor();
        await stale.keyboard.press("Escape");
        await dialog.waitFor({ state: "hidden" });
        assert.equal(writes.length, 2, "取消ではDELETEしない");
        await stale.locator("#deleteReceipt").click();
        const removed = response(stale, "DELETE");
        await dialog.locator("#confirmDelete").click();
        const deletion = await removed;
        assert.equal(deletion.status(), 204);
        assert.equal(new URL(deletion.url()).searchParams.get("revision"), latest.revision);
        await row(stale, "通信エラー後の登録").waitFor();
        assert.equal(new URL(stale.url()).searchParams.get("month"), month);
        assert.equal(await stale.locator("#rows tr").count(), 1);
        assert.deepEqual(writes.map(req => req.method()), ["PUT", "PUT", "DELETE"]);
    } finally {
        await stale.close();
    }
    console.log("実Chromium・実API：レシート訂正、ID・表示順維持、一覧再試行、版競合の明示再読込、削除取消・確定を確認");
}
