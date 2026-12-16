import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { setTimeout as delay } from "node:timers/promises";

const origin = "https://localhost:7443";
const displayName = "ブラウザー検証";
const work = process.argv[2];

// 初期化結果からテスト用リンクだけを取得し、成功・失敗時とも出力しない。
const initial = await readFile(work + "/initialize.log", "utf8");
const invitation = initial.match(/^https:\/\/localhost:7443\/auth\/enroll#token=[A-Za-z0-9_-]{43}$/m)?.[0];
assert.ok(invitation, "The isolated sample did not issue an invitation.");

async function until(label, check) {
    const end = Date.now() + 10_000;
    do {
        const result = await check();
        if (result) return result;
        await delay(100);
    } while (Date.now() < end);
    throw new Error("Timed out: " + label);
}

const target = await until("Chromium DevTools target", async () => {
    try {
        const [port] = (await readFile(work + "/chromium/DevToolsActivePort", "utf8")).split("\n");
        const response = await fetch("http://127.0.0.1:" + port + "/json/list", { signal: AbortSignal.timeout(1_000) });
        return (await response.json()).find(tab => tab.type === "page")?.webSocketDebuggerUrl;
    } catch {
        return null;
    }
});
const socket = new WebSocket(target);
try {
    await until("DevTools connection", () => socket.readyState === WebSocket.OPEN);
    let nextId = 0;
    // 1コマンドずつ実行し、失敗時は資格情報やURLを含まない操作名だけを表示する。
    function command(method, params = {}) {
        const id = ++nextId;
        return new Promise((resolve, reject) => {
            const timeout = setTimeout(() => {
                socket.removeEventListener("message", receive);
                reject(new Error("DevTools timeout: " + method));
            }, 5_000);
            function receive(event) {
                const response = JSON.parse(event.data);
                if (response.id !== id) return;
                clearTimeout(timeout);
                socket.removeEventListener("message", receive);
                if (response.error) reject(new Error("DevTools command failed: " + method));
                else resolve(response.result);
            }
            socket.addEventListener("message", receive);
            socket.send(JSON.stringify({ id, method, params }));
        });
    }
    async function evaluate(expression) {
        const reply = await command("Runtime.evaluate", { expression, awaitPromise: true, returnByValue: true });
        assert.ok(!reply.exceptionDetails, "Browser-side check failed.");
        return reply.result.value;
    }

    await command("WebAuthn.enable");
    await command("WebAuthn.addVirtualAuthenticator", { options: {
        protocol: "ctap2", transport: "internal", hasResidentKey: true, hasUserVerification: true,
        isUserVerified: true, automaticPresenceSimulation: true
    } });

    async function openPage(url, pathname, ready) {
        const navigation = await command("Page.navigate", { url });
        assert.ok(!navigation.errorText, "Could not navigate to the sample page.");
        await command("Page.bringToFront");
        await until(pathname + " loaded", () => evaluate(
            "location.pathname === " + JSON.stringify(pathname) +
            " && document.readyState === 'complete' && !!window.AuthPasskeys && (" + ready + ")"));
    }
    const click = id => evaluate("document.getElementById(" + JSON.stringify(id) + ").click()");
    const whoami = () => evaluate("(async () => {" +
        "const response = await fetch('/sample/whoami', { cache: 'no-store' });" +
        "return { status: response.status, user: response.ok ? await response.json() : null };" +
        "})()");

    await openPage(invitation, "/auth/enroll", "!document.getElementById('enrollment-form').hidden");
    await evaluate("document.getElementById('display-name').value = " + JSON.stringify(displayName));
    await click("register");
    await until("new passkey registered", () => evaluate("document.getElementById('heading').textContent === '登録完了'"));

    await openPage(origin + "/auth/login", "/auth/login", "!document.getElementById('login').hidden");
    assert.equal((await whoami()).status, 401, "The protected API must refuse the signed-out browser.");
    await click("login");
    await until("signed-in UI", () => evaluate("!document.getElementById('logout').hidden && !document.getElementById('logout').disabled"));
    const authenticated = await whoami();
    assert.equal(authenticated.status, 200, "The protected API must accept the signed-in browser.");
    assert.equal(authenticated.user?.displayName, displayName);
    assert.ok(/^[0-9a-f-]{36}$/i.test(authenticated.user?.authUserId), "Expected the authenticated account ID.");

    await click("logout");
    await until("signed-out UI", () => evaluate("document.getElementById('message').textContent === 'ログアウトしました。'"));
    assert.equal((await whoami()).status, 401, "The protected API must refuse the browser again after logout.");
    console.log("Browser authentication: new passkey registered; protected API returned 401 → 200 → 401.");
} finally {
    socket.close();
}
