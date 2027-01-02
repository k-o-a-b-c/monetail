import assert from "node:assert/strict";
import { verifyDuplicate } from "./browser-receipt-registration-duplicates.mjs";

// レシートで使った現金と同じ所有人物にもう一つ支払方法を作る。業務データは一時DB内だけ。
async function addDestination(page, ledgerId, sourceId) {
    return page.evaluate(async ({ ledgerId, sourceId }) => {
        const path = "/ledgers/" + ledgerId + "/payment-methods";
        const methods = await fetch(path);
        if (!methods.ok) throw Error("支払方法fixtureの取得失敗: " + methods.status);
        const { ownerPersonId } = (await methods.json()).paymentMethods.find(m => m.paymentMethodId === sourceId);
        const csrf = await (await fetch("/auth/csrf")).json();
        const name = "振替試験用の口座";
        const created = await fetch(path, {
            method: "POST", headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": csrf.token,
                "Idempotency-Key": '"' + crypto.randomUUID() + '"' },
            body: JSON.stringify({ name, ownerPersonId })
        });
        if (created.status !== 201) throw Error("支払方法fixtureの準備失敗: " + created.status);
        return (await created.json()).paymentMethods.find(m => m.name === name && m.ownerPersonId === ownerPersonId).paymentMethodId;
    }, { ledgerId, sourceId });
}

export async function verifyTransfers({ page, origin, ledgerId, month, paymentId, duplicateOnly = false }) {
    const receiptList = origin + "/records?ledgerId=" + ledgerId + "&month=" + month;
    const list = "/ledgers/" + ledgerId + "/transfers";
    const isMonth = url => url.pathname === list && url.searchParams.get("month") === month;
    const monthGet = res => res.request().method() === "GET" && isMonth(new URL(res.url()));
    const isList = url => url.pathname === "/records" && url.searchParams.get("ledgerId") === ledgerId &&
        url.searchParams.get("month") === month && url.searchParams.get("view") === "transfers";
    const reply = (tab, path, method) => tab.waitForResponse(res =>
        new URL(res.url()).pathname === path && res.request().method() === method);
    const name = "口座へ入金";
    const row = tab => tab.locator("#rows tr").filter({ hasText: name });
    await page.goto(receiptList);
    await page.locator("#rows tr").filter({ hasText: "通信エラー後の登録" }).waitFor();
    const destId = await addDestination(page, ledgerId, paymentId);
    const writes = [];
    const watch = req => {
        const path = new URL(req.url()).pathname;
        if ((path === list || path.startsWith(list + "/")) && ["POST", "PUT", "DELETE"].includes(req.method())) {
            writes.push(req.method());
        }
    };
    page.on("request", watch);
    const stale = await page.context().newPage();
    stale.setDefaultTimeout(10_000);
    stale.on("request", watch);
    try {
        const firstMonth = page.waitForResponse(monthGet);
        await page.locator("#transfer-list-link").click();
        await page.waitForURL(isList);
        assert.equal((await firstMonth).status(), 200);
        await page.locator("#notice").filter({ hasText: /^この月の振替はありません。$/ }).waitFor();
        assert.equal(await page.locator("#rows tr").count(), 0);
        const listPage = page.url();
        await page.locator("#transfer-new").click();
        await page.waitForURL(url => url.pathname === "/transfers/new");
        const at = month + "-21T09:10:11";
        await page.locator("#transactionAt").fill(at);
        await page.locator("#name").fill(name);
        await page.locator("#fromPaymentMethodId").selectOption(paymentId);
        await page.locator("#toPaymentMethodId").selectOption(destId);
        await page.locator("#amount").fill("1234");
        await page.locator("#memo").fill("店頭入金");
        const created = reply(page, list, "POST");
        await page.locator("#saveTransfer").click();
        const result = await created;
        assert.equal(result.status(), 201);
        assert.deepEqual(result.request().postDataJSON(), { transactionAt: at, name,
            fromPaymentMethodId: paymentId, toPaymentMethodId: destId, amount: 1234, memo: "店頭入金" });
        const api = new URL(result.headers().location, origin).pathname;
        const id = api.slice(list.length + 1);
        assert.ok(id && api.startsWith(list + "/"));
        await page.waitForURL(isList);
        await row(page).waitFor();
        assert.match(await row(page).innerText(), /1,234\s*円/);
        if (duplicateOnly) {
            await verifyDuplicate({ page, origin, ledgerId, month, transfer: true });
            return;
        }

        // UIのGETとは別に、同じ本人・元タブから保存済みの値と更新版を照合する。
        const readStored = () => page.evaluate(async path => {
            const res = await fetch(path, { cache: "no-store" });
            if (res.status !== 200) throw Error("確認用の振替GET失敗: " + res.status);
            return res.json();
        }, api);
        const original = await readStored();
        const revision = original.revision;
        assert.match(revision, /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i);
        assert.deepEqual(original, { transferId: id, transactionAt: at, name,
            fromPaymentMethodId: paymentId, toPaymentMethodId: destId, amount: 1234, memo: "店頭入金", revision });
        let staleReads = 0;
        stale.on("request", req => {
            if (req.method() === "GET" && new URL(req.url()).pathname === api) staleReads++;
        });
        for (const tab of [page, stale]) {
            if (tab === stale) await tab.goto(listPage);
            const detail = reply(tab, api, "GET");
            await row(tab).getByRole("link").click();
            await tab.waitForURL(url => url.pathname === "/transfers/detail" && url.searchParams.get("transferId") === id);
            assert.equal((await detail).status(), 200);
            await tab.locator("#editTransfer").waitFor();
            assert.equal(await tab.locator("#name").inputValue(), original.name);
            assert.equal(await tab.locator("#memo").inputValue(), original.memo);
            assert.equal(await tab.locator("#amount").isDisabled(), true, "詳細は閲覧から始める");
            assert.equal(await tab.locator("#amount").inputValue(), "1234");
            await tab.locator("#editTransfer").click();
        }
        await page.locator("#amount").fill("4321");
        const updated = reply(page, api, "PUT");
        await page.route(isMonth, route => route.abort(), { times: 1 });
        await page.locator("#saveTransfer").click();
        const update = await updated;
        assert.equal(update.status(), 204);
        assert.equal(update.request().postDataJSON().revision, revision);
        await page.waitForURL(isList);
        const retried = page.waitForResponse(monthGet);
        await page.locator("#retry").click();
        assert.equal((await retried).status(), 200);
        await row(page).filter({ hasText: /4,321\s*円/ }).waitFor();
        assert.deepEqual(writes, ["POST", "PUT"], "一覧の再取得では書き直さない");

        await stale.locator("#memo").fill("競合側の入力");
        const conflict = reply(stale, api, "PUT");
        await stale.locator("#saveTransfer").click();
        const rejected = await conflict;
        assert.equal(rejected.status(), 409);
        assert.equal(rejected.request().postDataJSON().revision, revision);
        await stale.locator("#reloadConflict").waitFor();
        assert.equal(await stale.locator("#saveTransfer").isDisabled(), true);
        assert.equal(await stale.locator("#duplicateTransfer:visible:enabled").count(), 0);
        assert.equal(await stale.locator("#memo").inputValue(), "競合側の入力");
        assert.equal(staleReads, 1, "競合時には自動再読込しない");
        const reloaded = reply(stale, api, "GET");
        await stale.locator("#reloadConflict").click();
        assert.equal((await reloaded).status(), 200);
        const latest = await readStored();
        assert.notEqual(latest.revision, revision);
        assert.deepEqual(latest, { ...original, amount: 4321, revision: latest.revision });
        await stale.locator("#editTransfer").waitFor();
        assert.equal(await stale.locator("#amount").inputValue(), "4321");
        assert.equal(await stale.locator("#memo").inputValue(), "店頭入金");
        assert.equal(staleReads, 2);

        const dialog = stale.locator("dialog[open]");
        await stale.locator("#deleteTransfer").click();
        await dialog.waitFor();
        await stale.keyboard.press("Escape");
        await dialog.waitFor({ state: "hidden" });
        assert.deepEqual(writes, ["POST", "PUT", "PUT"], "取消では削除しない");
        await stale.locator("#deleteTransfer").click();
        const deleted = reply(stale, api, "DELETE");
        const finalList = stale.waitForResponse(monthGet);
        await dialog.locator("#confirmDelete").click();
        const deletion = await deleted;
        assert.equal(deletion.status(), 204);
        assert.equal(new URL(deletion.url()).searchParams.get("revision"), latest.revision);
        await stale.waitForURL(isList);
        assert.equal((await finalList).status(), 200);
        await stale.locator("#notice").filter({ hasText: /^この月の振替はありません。$/ }).waitFor();
        assert.equal(await stale.locator("#rows tr").count(), 0);
        assert.deepEqual(writes, ["POST", "PUT", "PUT", "DELETE"]);
        await stale.locator("#receipt-list-link").click();
        await stale.locator("#rows tr").filter({ hasText: "通信エラー後の登録" }).waitFor();
        assert.equal(new URL(stale.url()).searchParams.get("month"), month);
    } finally {
        page.off("request", watch);
        await stale.close();
    }
    console.log("実Chromium・実API：振替月一覧の切替、登録・訂正、一覧のみ再試行、版競合と明示再読込、削除取消・確定を確認");
}
