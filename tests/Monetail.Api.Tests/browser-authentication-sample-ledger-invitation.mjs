import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";

// 認証・CSRFは既存サンプルの実HTTPSを使用。サンプルが持たない招待ページ・JSは製品ファイル、業務APIは固定応答を渡す。
export async function checkLedgerInvitation({ origin, displayName, command, socket, evaluate, until, openPage, click, checkColorSchemes }) {
    const resource = file => readFile(new URL("../../src/Monetail.Api/Pages/" + file, import.meta.url));
    const page = await resource("LedgerInvitation.html");
    const transport = await resource("BusinessHttp.js");
    const script = await resource("LedgerInvitation.js");
    const ledgerId = "e01651c7-576f-40ca-a2da-63459aab8110";
    const name = "家計簿" + "B".repeat(90);
    const ledger = { ledgerId, name, revision: ledgerId, myPersonId: null, role: "Viewer" };
    const token = "b".repeat(42) + "A";
    const stored = "sessionStorage.getItem('monetail.ledgerInvitation')";
    const enabled = id => `document.getElementById('${id}')?.hidden === false && !document.getElementById('${id}').disabled`;
    const requests = [];
    const stalledAuth = [];
    function intercept(stallPath) {
        // 製品ページ・業務固定応答と、期限確認中の1経路だけを止める。通常の認証は実HTTPSへ直接流す。
        const paths = ["/business-http.js", "/ledger-invitation", "/ledger-invitation.js", "/ledger-invitations/*", "/ledgers/*"];
        if (stallPath) paths.push(stallPath);
        return command("Fetch.enable", { patterns: paths.map(path => ({ urlPattern: origin + path })) });
    }
    async function serve(id, contentType, body) {
        await command("Fetch.fulfillRequest", { requestId: id, responseCode: 200, responseHeaders: [
            { name: "Content-Type", value: contentType + "; charset=utf-8" },
            { name: "Cache-Control", value: "no-store" }
        ], body: Buffer.from(body).toString("base64") });
    }
    const route = event => {
        const { method, params } = JSON.parse(event.data);
        if (method !== "Fetch.requestPaused") return;
        const { requestId, request } = params;
        const path = new URL(request.url).pathname;
        if (path === "/ledger-invitation") return serve(requestId, "text/html", page);
        if (path === "/business-http.js") return serve(requestId, "text/javascript", transport);
        if (path === "/ledger-invitation.js") return serve(requestId, "text/javascript", script);
        if (path === "/auth/me" || path === "/auth/csrf") {
            stalledAuth.push(path);
            return; // 対象の要求はヘッダー前で止め、本物のブラウザータイマーで期限切れにする。
        }
        requests.push({ id: requestId, path, method: request.method, body: request.postData });
    };
    socket.addEventListener("message", route);
    const expected = [];
    async function pending(path) {
        expected.push(path);
        await until("expected household request", () => requests.length >= expected.length);
        assert.deepEqual(requests.map(r => r.path), expected);
        const request = requests.at(-1);
        assert.equal(request.method, path.startsWith("/ledgers/") ? "GET" : "POST");
        if (request.method === "POST") assert.ok(JSON.parse(request.body).token === token, "Expected the synthetic invitation.");
        return value => serve(request.id, "application/json", JSON.stringify(value));
    }
    const preview = async () => {
        await openPage(origin + "/ledger-invitation#token=" + token, "/ledger-invitation", "location.hash === ''");
        const respond = await pending("/ledger-invitations/preview");
        assert.ok(await evaluate("!Array.from(document.querySelectorAll('button')).some(b => !b.hidden && !b.disabled)"));
        await respond({ ledgerId, ledgerName: name, expiresAtUtc: "2099-01-01T00:00:00Z", status: "valid" });
        await until("household participation confirmation", () => evaluate(enabled("accept")));
    };
    const accept = async () => {
        await click("accept");
        const respond = await pending("/ledger-invitations/accept");
        assert.ok(await evaluate("document.getElementById('message').textContent === '参加処理中…' && " +
            "Array.from(document.querySelectorAll('button')).every(b => b.disabled || b.hidden)"));
        await click("accept");
        assert.deepEqual(requests.map(r => r.path), expected);
        return respond;
    };
    const completed = async () => {
        await until("household participation completed", () => evaluate(
            "document.getElementById('message')?.textContent === '家計簿に参加しました。Windows版で家計簿を開いてください。' && " + enabled("back")));
        assert.equal(await evaluate(stored), null);
        assert.deepEqual(await evaluate("Array.from(document.querySelectorAll('button')).filter(b => !b.hidden).map(b => b.id)"), ["back"]);
        assert.equal(await evaluate("location.pathname"), "/ledger-invitation");
    };
    try {
        await intercept();
        await command("Emulation.setDeviceMetricsOverride", { width: 320, height: 720, deviceScaleFactor: 1, mobile: false });
        await preview();
        const text = await evaluate("document.body.innerText");
        for (const value of [name, displayName]) assert.equal(text.split(value).length - 1, 1);
        assert.ok(!text.includes(token) && !text.includes(ledgerId) && !text.includes("2099"));
        assert.ok(await evaluate("innerWidth === 320 && document.documentElement.scrollWidth <= document.documentElement.clientWidth"));
        await checkColorSchemes("#message", "#accept");
        // 実ブラウザーの10秒の期限後、本人確認はプレビュー、CSRFは参加から手動で再開する。
        for (const [path, retry] of [["/auth/me", "preview"], ["/auth/csrf", "accept"]]) {
            const before = stalledAuth.length;
            await intercept(path);
            await click("accept");
            await until("paused " + path, () => stalledAuth.length > before);
            assert.ok(await evaluate("document.getElementById('accept').disabled"));
            await until("retry available after " + path + " timeout", () => evaluate(enabled(retry)), 20_000);
            await intercept();
            assert.deepEqual(stalledAuth.slice(before), [path], "Exactly one request must time out before manual retry.");
            assert.deepEqual(await evaluate("JSON.parse(" + stored + ")"), { token });
            assert.deepEqual(requests.map(r => r.path), expected, "No join request may be sent before authentication succeeds.");
            if (retry === "preview") {
                await click("preview");
                const respond = await pending("/ledger-invitations/preview");
                await respond({ ledgerId, ledgerName: name, expiresAtUtc: "2099-01-01T00:00:00Z", status: "valid" });
                await until("renewed confirmation after identity timeout", () => evaluate(enabled("accept")));
            }
        }
        const joined = await accept();
        await joined({ status: "joined", ledger });
        await completed();
        await click("back");
        await until("returned to account settings", () => evaluate("location.pathname === '/auth/login' && location.search === '?settings' && !location.hash"));

        await preview();
        // 2回目はaccept応答を返さず、本物のブラウザー・タイマーで操作が復旧することを確認する。
        await accept();
        await until("timed-out join offers explicit retry", () => evaluate(enabled("check")), 20_000);
        assert.ok(await evaluate("!!JSON.parse(" + stored + ")?.pending"));
        assert.deepEqual(requests.map(r => r.path), expected);
        await evaluate("window.invitationDocument = true; window.addEventListener('pageshow', e => { window.invitationPersisted = e.persisted; }, { once: true })");
        const history = await command("Page.getNavigationHistory");
        const entry = history.entries[history.currentIndex].id;
        await openPage(origin + "/auth/login", "/auth/login", `document.getElementById('logout')?.hidden === false`);
        await command("Page.navigateToHistoryEntry", { entryId: entry });
        await until("recovery after real history traversal", () => evaluate("location.pathname === '/ledger-invitation' && " + enabled("check")));
        const restored = await evaluate("window.invitationDocument === true");
        if (restored) assert.equal(await evaluate("window.invitationPersisted"), true);
        assert.deepEqual(requests.map(r => r.path), expected, "History restoration must not preview, accept, or check membership automatically.");
        await click("check");
        const membership = await pending("/ledgers/" + ledgerId);
        await membership(ledger);
        await completed();
        assert.deepEqual(requests.map(r => r.path), expected);
        console.log("Household invitation: real controls, 320 CSS px, light/dark, confirmation, explicit join, identity/CSRF/join timeouts and recovery; history returned " +
            (restored ? "via BFCache (pageshow.persisted = true)." : "as a fresh document (no BFCache)."));
    } finally {
        socket.removeEventListener("message", route);
        await command("Fetch.disable");
        await command("Emulation.clearDeviceMetricsOverride");
    }
}
