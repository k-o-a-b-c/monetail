import assert from "node:assert/strict";
import { once } from "node:events";

async function read(tab, path) {
    // Chromeが検証したlocalhost接続と同じ本人で、画面のGETとは独立に保存内容を照合する。
    return tab.evaluate(async path => {
        const res = await fetch(path, { cache: "no-store" });
        if (res.status !== 200) throw Error("保存内容の照合失敗: " + res.status);
        return res.json();
    }, path);
}

export async function verifyDuplicate({ page, origin, ledgerId, month, transfer }) {
    const tab = await page.context().newPage();
    tab.setDefaultTimeout(10_000);
    const resource = transfer ? "transfers" : "receipts";
    const collection = "/ledgers/" + ledgerId + "/" + resource;
    const savedName = transfer ? "口座へ入金" : "通信エラー後の登録";
    const copyMonth = transfer ? "2026-06" : month;
    const edit = tab.locator(transfer ? "#editTransfer" : "#editReceipt");
    const duplicate = tab.locator(transfer ? "#duplicateTransfer" : "#duplicateReceipt");
    const dialog = tab.locator("#duplicateDialog[open]");
    const confirm = dialog.locator("#confirmDuplicate");
    const listPage = "/records?" + new URLSearchParams({ ledgerId, month }) + (transfer ? "&view=transfers" : "");
    const posts = [];
    let otherWrites = 0;
    tab.on("request", req => {
        const url = new URL(req.url());
        if (url.pathname === collection && req.method() === "POST") posts.push(req);
        if (url.pathname.startsWith(collection + "/") && ["PUT", "DELETE"].includes(req.method())) otherWrites++;
    });
    try {
        await tab.goto(origin + listPage);
        const link = tab.locator("#rows tr").filter({ hasText: savedName }).getByRole("link");
        await link.click();
        await edit.waitFor();
        const idKey = transfer ? "transferId" : "receiptId";
        const originalId = new URL(tab.url()).searchParams.get(idKey);
        assert.ok(originalId);
        const source = collection + "/" + originalId;
        const before = await read(tab, source);
        assert.equal(await duplicate.isVisible(), false, "詳細を開いただけでは流用しない");
        await edit.click();
        if (transfer) {
            await tab.locator("#transactionAt").fill(copyMonth + "-22T14:13:12");
            await tab.locator("#amount").fill("789");
            await tab.locator("#memo").fill("流用した入力");
        }
        await duplicate.click();
        await dialog.waitFor();
        await tab.keyboard.press("Escape");
        await dialog.waitFor({ state: "hidden" });
        assert.equal(posts.length, 0);
        assert.equal(otherWrites, 0, "確認を取り消しても更新・削除しない");

        await duplicate.click();
        if (!transfer) {
            // 一時DBへの最初のPOSTを実際に成功させてから、その応答だけをChromeに届けない。
            // CDPの捕捉範囲はこのタブ・このコレクションの応答だけ。認証情報を参照・保存しない。
            const cdp = await tab.context().newCDPSession(tab);
            try {
                await cdp.send("Fetch.enable", { patterns: [{ urlPattern: origin + collection, requestStage: "Response" }] });
                const [[event]] = await Promise.all([
                    once(cdp, "Fetch.requestPaused", { signal: AbortSignal.timeout(10_000) }),
                    confirm.click()
                ]);
                assert.equal(event.request.method, "POST");
                assert.equal(event.responseStatusCode, 201);
                assert.equal(await tab.locator("#entry").evaluate(fieldset => fieldset.disabled), true);
                assert.equal(await tab.locator("#shopName").isDisabled(), true);
                assert.equal(await tab.locator("#duplicateReceipt:visible:enabled").count(), 0, "送信中の再操作を禁止する");
                assert.equal(posts.length, 1);
                await cdp.send("Fetch.failRequest", { requestId: event.requestId, errorReason: "Failed" });
            } finally {
                await cdp.detach();
            }
            await tab.locator("#retrySave").waitFor();
            assert.equal(await tab.locator("#entry").evaluate(fieldset => fieldset.disabled), true);
            assert.equal(await tab.locator("#shopName").isDisabled(), true);
            assert.equal(await tab.locator("#duplicateReceipt:visible:enabled").count(), 0, "結果不明中は新しい流用を始めない");
            assert.equal(posts.length, 1, "結果不明では自動再送しない");
        }
        const isMonth = url => url.pathname === collection && url.searchParams.get("month") === copyMonth;
        await tab.route(isMonth, route => route.abort(), { times: 1 });
        const success = tab.waitForResponse(res => new URL(res.url()).pathname === collection && res.request().method() === "POST");
        if (transfer) await confirm.click();
        else await tab.locator("#retrySave").click();
        const res = await success;
        assert.equal(res.status(), 201);
        const location = new URL(res.headers().location, origin);
        assert.equal(location.origin, origin);
        assert.ok(location.pathname.startsWith(collection + "/"));
        const copyId = location.pathname.slice(collection.length + 1);
        assert.match(copyId, /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i);
        assert.notEqual(copyId, originalId);
        assert.equal(posts.length, transfer ? 1 : 2);
        if (!transfer) {
            assert.ok(posts[0].headers()["idempotency-key"]);
            assert.equal(posts[0].headers()["idempotency-key"], posts[1].headers()["idempotency-key"]);
            assert.equal(posts[0].postData(), posts[1].postData(), "再送内容と順序を固定する");
        }
        const body = posts[0].postDataJSON();
        assert.equal(Object.hasOwn(body, "revision"), false);
        assert.equal(Object.hasOwn(body, idKey), false);
        if (!transfer) {
            for (const group of body.groups) {
                assert.equal(Object.hasOwn(group, "groupId"), false);
                for (const detail of group.details) assert.equal(Object.hasOwn(detail, "detailId"), false);
            }
        }
        await tab.waitForURL(url => url.pathname === "/records" && url.searchParams.get("ledgerId") === ledgerId &&
            url.searchParams.get("month") === copyMonth && (url.searchParams.get("view") === "transfers") === transfer);
        const listRead = tab.waitForResponse(res => isMonth(new URL(res.url())) && res.request().method() === "GET");
        await tab.locator("#retry").click();
        assert.equal((await listRead).status(), 200);
        await tab.locator('#rows a[href*="' + copyId + '"]').waitFor();
        const after = await read(tab, source);
        const copy = await read(tab, location.pathname);
        assert.deepEqual(after, before, "流用元の保存内容と版をどちらも変更しない");
        if (transfer) {
            assert.deepEqual(body, { transactionAt: copyMonth + "-22T14:13:12", name: before.name,
                fromPaymentMethodId: before.fromPaymentMethodId, toPaymentMethodId: before.toPaymentMethodId, amount: 789, memo: "流用した入力" });
            assert.deepEqual(copy, { ...body, transferId: copyId, revision: copy.revision });
        } else {
            const clean = ({ receiptId, revision, groups, ...rest }) => ({ ...rest, groups: groups.map(({ groupId, details, ...group }) =>
                ({ ...group, details: details.map(({ detailId, ...detail }) => detail) })) });
            assert.deepEqual(clean(copy), clean(before), "変更なしでも現在の全入力を保持した独立レシートを作る");
            assert.notEqual(copy.groups[0].groupId, before.groups[0].groupId);
            assert.notEqual(copy.groups[0].details[0].detailId, before.groups[0].details[0].detailId);
            assert.equal(await tab.locator("#rows tr").filter({ hasText: savedName }).count(), 2, "再送でも1件のみ追加する");
        }
        assert.equal(posts.length, transfer ? 1 : 2, "一覧GETを再試行しても作成し直さない");
        assert.equal(otherWrites, 0);
    } finally {
        await tab.close();
    }
    console.log((transfer ? "振替" : "レシート") + "の流用：確認取消、元の版・内容の維持、独立した新規登録、一覧GETのみ再試行を確認");
}
