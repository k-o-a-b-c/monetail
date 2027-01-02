import assert from "node:assert/strict";
import { verifyDuplicate } from "./browser-receipt-registration-duplicates.mjs";
import { verifyAccountBoundForms } from "./browser-receipt-registration-accounts.mjs";
import { verifyReceiptCorrections } from "./browser-receipt-registration-edit.mjs";
import { verifyTransfers } from "./browser-receipt-registration-transfers.mjs";
import { readFile } from "node:fs/promises";
import { createRequire } from "node:module";

const { chromium } = createRequire(import.meta.url)("playwright");
const [invitationFile, certificatePin, suite] = process.argv.slice(2);
const invitation = (await readFile(invitationFile, "utf8")).trim();
const origin = new URL(invitation).origin;
assert.match(origin, /^https:\/\/localhost:\d+$/);
assert.equal(new URL(invitation).pathname, "/auth/enroll");

const browser = await chromium.launch({
    executablePath: process.env.CHROMIUM_PATH || undefined,
    args: ["--ignore-certificate-errors-spki-list=" + certificatePin]
});
try {
    // 別タブも同じログインセッションから開き、実際の更新版競合を確認する。
    const context = await browser.newContext();
    const page = await context.newPage();
    page.setDefaultTimeout(10_000);
    async function attachAuthenticator(target) {
        const cdp = await target.context().newCDPSession(target);
        await cdp.send("WebAuthn.enable");
        await cdp.send("WebAuthn.addVirtualAuthenticator", { options: {
            protocol: "ctap2", transport: "internal", hasResidentKey: true,
            hasUserVerification: true, isUserVerified: true, automaticPresenceSimulation: true
        }});
    }
    await attachAuthenticator(page);
    await page.goto(invitation);
    await page.locator("#display-name").fill("ブラウザー試験");
    await page.locator("#register").click();
    await page.getByRole("heading", { name: "登録完了" }).waitFor();
    await page.goto(origin + "/auth/login");
    await page.locator("#login").click();
    await page.locator("#create-form").waitFor();
    await page.locator("#ledger-name").fill("試験用家計簿");
    await page.locator("#create-ledger").click();
    await page.locator("#ledger-list button").click();
    await page.locator("#receipt-new").waitFor();
    const ledgerId = new URL(page.url()).searchParams.get("ledgerId");
    assert.ok(ledgerId);
    // Windows版で準備されている人物・支払方法・科目に相当する独立したセットアップ。
    const { paymentId, categoryId } = await page.evaluate(async ledgerId => {
        async function create(resource, values) {
            const token = await (await fetch("/auth/csrf")).json();
            const result = await fetch("/ledgers/" + ledgerId + "/" + resource, {
                method: "POST", headers: {
                    "Content-Type": "application/json", "X-CSRF-TOKEN": token.token,
                    "Idempotency-Key": '"' + crypto.randomUUID() + '"'
                }, body: JSON.stringify(values)
            });
            if (result.status !== 201) throw new Error("Master fixture failed: " + resource + " " + result.status);
            return result.json();
        }
        const people = await create("people", { name: "本人" });
        const methods = await create("payment-methods", { name: "現金", ownerPersonId: people.people[0].personId });
        const cats = await create("categories", { name: "費用", incomeExpense: "Expense", taxCategoryCode: "Exempt" });
        return { paymentId: methods.paymentMethods[0].paymentMethodId, categoryId: cats.categories[0].categoryId };
    }, ledgerId);
    // 準備済み家計簿があるアカウントの通常ログインから開始する。
    await page.goto(origin + "/auth/login?settings");
    await page.locator("#logout").click();
    await page.getByText("ログアウトしました。", { exact: true }).waitFor();
    await page.goto(origin + "/auth/login");
    await page.locator("#login").click();
    await page.locator("#receipt-new").waitFor();
    assert.equal(new URL(page.url()).searchParams.get("ledgerId"), ledgerId);
    const collection = "/ledgers/" + ledgerId + "/receipts";
    const month = "2026-05";
    const writes = [];
    let previews = 0, listReads = 0;
    page.on("request", req => {
        const url = new URL(req.url());
        if (req.method() === "POST" && url.pathname === collection) writes.push(req.postDataJSON());
        if (req.method() === "POST" && url.pathname === collection + "/preview") previews++;
        if (req.method() === "GET" && url.pathname === collection && url.searchParams.get("month") === month) listReads++;
    });
    for (const disrupted of [false, true]) {
        const name = disrupted ? "通信エラー後の登録" : "合計を確認して登録";
        const previousWrites = writes.length;
        const previousPreviews = previews;
        await page.locator("#receipt-new").click();
        await page.locator("#receiptForm").waitFor();
        if (disrupted) {
            // この1要求だけを遮断し、保存は実APIへ送る。
            await page.route(url => url.pathname === collection + "/preview", route => route.abort(), { times: 1 });
        }
        await page.locator("#transactionAt").fill(month + "-18T10:11:12");
        await page.locator("#shopName").fill(name);
        await page.locator("#paymentMethodId").selectOption(paymentId);
        await page.locator("[name=categoryId]").selectOption(categoryId);
        await page.locator("[name=detailName]").fill("明細");
        await page.locator("[name=quantity]").fill("2");
        const unitPrice = page.locator("[name=unitPrice]");
        const overflowReason = "金額がInt32の範囲を超えています。";
        const detail = page.locator("#receiptForm fieldset.detail");
        if (!disrupted) {
            // 単価・数量はそれぞれ有効でも、明細額はInt32に収まらない。
            await unitPrice.fill("2147483647");
            await page.locator("#previewTotal").filter({ hasText: overflowReason }).waitFor();
            await detail.getByText(overflowReason, { exact: false }).waitFor();
            assert.equal(await page.locator("#saveReceipt").isDisabled(), true, "計算エラーでは登録できない");
            assert.equal(await unitPrice.inputValue(), "2147483647", "訂正するまで入力を保持する");
            assert.equal(writes.length, previousWrites, "計算エラーでも保存しない");
        }
        await unitPrice.fill("120");
        if (disrupted) await page.locator("#retryPreview").waitFor();
        else {
            await page.waitForFunction(() => document.querySelector("#previewTotal").textContent.replace(/\s/g, "") === "240円");
            assert.equal(await detail.getByText(overflowReason, { exact: false }).isVisible(), false, "訂正後は明細の古いエラーを消す");
        }
        assert.equal(previews, previousPreviews + (disrupted ? 1 : 2));
        assert.equal(writes.length, previousWrites, "計算では保存しない");
        assert.equal(await page.locator("#saveReceipt").isEnabled(), true);
        const previousLists = listReads;
        if (disrupted) {
            await page.route(url => url.pathname === collection && url.searchParams.get("month") === month,
                route => route.abort(), { times: 1 });
        }
        await page.locator("#saveReceipt").click();
        await page.waitForURL(url => url.pathname === "/records" && url.searchParams.get("month") === month);
        if (disrupted) {
            await page.locator("#retry").waitFor();
            assert.equal(listReads, previousLists + 1);
            await page.locator("#retry").click();
        }
        const row = page.locator("#rows tr").filter({ hasText: name });
        await row.waitFor();
        assert.match(await row.innerText(), /240\s*円/);
        assert.equal(writes.length, previousWrites + 1, "一覧の再試行では保存し直さない");
        assert.equal(listReads, previousLists + (disrupted ? 2 : 1));
        assert.equal(writes.at(-1).shopName, name);
    }
    assert.equal(await page.locator("#rows tr").count(), 2);
    if (suite === "duplicates") {
        await verifyTransfers({ page, origin, ledgerId, month, paymentId, duplicateOnly: true });
        await verifyDuplicate({ page, origin, ledgerId, month, transfer: false });
    } else {
        await verifyAccountBoundForms({ browser, page, origin, ledgerId, month, paymentId, categoryId, attachAuthenticator });
        await verifyReceiptCorrections({ page, origin, ledgerId, month });
        await verifyTransfers({ page, origin, ledgerId, month, paymentId });
        console.log("実Chromium・実API：ログイン、上限超過理由の表示と訂正、保存前合計、計算通信失敗後の明示登録、保存月一覧のGET再試行が成功");
    }
} finally {
    await browser.close();
}
