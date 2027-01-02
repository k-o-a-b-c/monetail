import assert from "node:assert/strict";
import { randomUUID } from "node:crypto";

// localhostの一時DBと仮想認証器に限定。本人不一致の画面試験は合成したCSRF応答を返し、
// 対象POSTをブラウザー境界で必ず遮断する。アカウント切替や認証情報の転用は行わない。
async function changedIdentity(page, target, operation) {
    const csrf = url => url.pathname === "/auth/csrf";
    const guarded = url => url.pathname === target;
    let identityReads = 0, attemptedPosts = 0;
    await page.route(guarded, async route => {
        if (route.request().method() !== "POST") return route.continue();
        attemptedPosts++;
        await route.abort();
    });
    await page.route(csrf, async route => {
        identityReads++;
        await route.fulfill({ json: { token: "not-a-server-token", authUserId: randomUUID() } });
    }, { times: 1 });
    try {
        await operation();
        assert.equal(identityReads, 1, "書込直前の本人を確認する");
        assert.equal(attemptedPosts, 0, "別本人と判定した入力を送信しない");
    } finally {
        await page.unroute(guarded);
        await page.unroute(csrf);
    }
}

export async function verifyAccountBoundForms({ browser, page, origin, ledgerId, month, paymentId, categoryId, attachAuthenticator }) {
    const collection = "/ledgers/" + ledgerId + "/receipts";
    const read = (tab, path) => tab.evaluate(async path => {
        const res = await fetch(path, { cache: "no-store" });
        if (!res.ok) throw Error("確認用GETに失敗: " + res.status);
        return res.json();
    }, path);
    const readMonth = () => read(page, collection + "?month=" + month);
    const beforeMonth = await readMonth();
    // 最終選択とは別の家計簿を用意し、送信抑止後の最終選択は通常の画面から確認する。
    const otherName = "選択の比較用";
    await page.goto(origin + "/records/ledgers/new");
    await page.locator("#ledger-name").fill(otherName);
    await page.locator("#create-ledger").click();
    await page.getByRole("button", { name: otherName, exact: true }).waitFor();
    const beforeLedgers = await read(page, "/ledgers");
    const otherId = beforeLedgers.ledgers.find(row => row.name === otherName).ledgerId;
    assert.notEqual(otherId, ledgerId);
    for (const last of [false, true]) {
        if (!last) {
            await page.goto(origin + "/records/ledgers");
            await page.getByRole("button", { name: otherName, exact: true }).waitFor();
        }
        await changedIdentity(page, last ? "/ledgers/open-last" : "/ledgers/" + otherId + "/open", async () => {
            // どちらも本人変更時は旧画面を終了する。同じURLでも新しい文書への遷移を待つ。
            const choosePage = page.waitForEvent("framenavigated", frame =>
                frame === page.mainFrame() && new URL(frame.url()).pathname === "/records/ledgers");
            if (last) await page.goto(origin + "/records", { waitUntil: "commit" });
            else await page.getByRole("button", { name: otherName, exact: true }).click();
            await choosePage;
            await page.getByRole("button", { name: otherName, exact: true }).waitFor();
        });
        await page.goto(origin + "/records");
        await page.locator("#receipt-new").waitFor();
        assert.equal(new URL(page.url()).searchParams.get("ledgerId"), ledgerId, "元の最終選択を維持する");
    }
    await page.goto(origin + "/records/ledgers/new");
    await page.locator("#ledger-name").fill("未送信の家計簿");
    await changedIdentity(page, "/ledgers", async () => {
        await page.locator("#create-ledger").click();
        await page.locator("#receipt-new").waitFor();
    });
    assert.deepEqual(await read(page, "/ledgers"), beforeLedgers);

    for (const preview of [true, false]) {
        await page.goto(origin + "/receipts/new?ledgerId=" + ledgerId);
        await page.locator("#receiptForm").waitFor();
        await page.locator("#transactionAt").fill(month + "-18T11:11:12");
        await page.locator("#shopName").fill("未送信のレシート");
        await page.locator("#paymentMethodId").selectOption(paymentId);
        await page.locator("[name=categoryId]").selectOption(categoryId);
        await page.locator("[name=detailName]").fill("明細");
        await page.locator("[name=quantity]").fill("1");
        const price = page.locator("[name=unitPrice]");
        if (!preview) {
            await price.fill("50");
            await page.locator("#previewTotal").filter({ hasText: /50\s*円/ }).waitFor();
        }
        await changedIdentity(page, preview ? collection + "/preview" : collection, async () => {
            if (preview) await price.fill("50");
            else await page.locator("#saveReceipt").click();
            await page.locator("#message").filter({hasText:"以前の入力を破棄"}).waitFor();
            assert.equal(await page.locator("#receiptForm").isVisible(), false);
            assert.equal(await page.locator("#shopName").inputValue(), "");
        });
    }
    assert.deepEqual(await readMonth(), beforeMonth);

    // 正規の管理画面で新しいテストアカウントを招待し、別ブラウザーコンテキストで登録する。
    await page.goto(origin + "/admin/account-management");
    await page.locator("#invite").click();
    await page.locator("#note").fill("参加確認用");
    await page.locator("#confirm").click();
    await page.locator("#issued").waitFor();
    const enrollment = await page.locator("#invitation-url").inputValue();
    const invite = await page.evaluate(async ledgerId => {
        const csrf = await (await fetch("/auth/csrf")).json();
        const res = await fetch("/ledgers/" + ledgerId + "/invitations", {
            method: "POST", headers: {"Content-Type":"application/json", "X-CSRF-TOKEN":csrf.token,
                "Idempotency-Key":'"' + crypto.randomUUID() + '"'}, body:"{}"
        });
        if (res.status !== 201) throw Error("テスト用の家計簿招待を発行できません: " + res.status);
        return (await res.json()).url;
    }, ledgerId);
    for (const link of [enrollment, invite]) assert.equal(new URL(link).origin, origin);
    const guest = await browser.newPage();
    guest.setDefaultTimeout(10_000);
    try {
        await attachAuthenticator(guest);
        await guest.goto(enrollment);
        await guest.locator("#display-name").fill("招待された試験利用者");
        await guest.locator("#register").click();
        await guest.getByRole("heading", { name: "登録完了" }).waitFor();
        await guest.goto(origin + "/auth/login");
        await guest.locator("#login").click();
        await guest.locator("#create-form").waitFor();
        const beforeJoin = await read(guest, "/ledgers");
        await guest.goto(invite);
        const accept = guest.locator("#accept");
        await accept.waitFor();
        await changedIdentity(guest, "/ledger-invitations/accept", async () => {
            const recheck = guest.waitForResponse(res => new URL(res.url()).pathname === "/ledger-invitations/preview" && res.status() === 200);
            await accept.click();
            await recheck;
            await accept.waitFor();
        });
        assert.deepEqual(await read(guest, "/ledgers"), beforeJoin);
        await accept.click();
        await guest.locator("#message").filter({hasText:"家計簿に参加しました"}).waitFor();
        assert.ok((await read(guest, "/ledgers")).ledgers.some(row => row.ledgerId === ledgerId && row.role === "Viewer"));
        // 正規の参加によってViewerとなった本人は月一覧から詳細を読めるが、計算・更新・削除は不要。
        const guestWrites = [];
        guest.on("request", req => {
            if (new URL(req.url()).pathname.startsWith(collection) && req.method() !== "GET") guestWrites.push(req.method());
        });
        await guest.goto(origin + "/records?" + new URLSearchParams({ ledgerId, month }));
        await guest.locator("#rows tr").first().getByRole("link").click();
        await guest.locator("#message").filter({ hasText: "閲覧のみ可能です" }).waitFor();
        assert.match(await guest.locator("#storedTotal").innerText(), /240\s*円/);
        assert.equal(await guest.locator("#entry").evaluate(fieldset => fieldset.disabled), true);
        assert.equal(await guest.locator("#shopName").isDisabled(), true);
        assert.equal(await guest.locator("#addGroup").isDisabled(), true);
        assert.equal(await guest.locator("#editReceipt").isVisible(), false);
        assert.equal(await guest.locator("#deleteReceipt").isVisible(), false);
        assert.equal(await guest.locator("#duplicateReceipt").isVisible(), false);
        assert.deepEqual(guestWrites, []);
    } finally { await guest.close(); }
    console.log("本人固定：家計簿の選択・最終選択・作成・レシート計算/登録・招待参加の未送信とデータ維持、同一アカウントの招待参加を確認");
}
