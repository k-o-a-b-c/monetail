import assert from "node:assert/strict";
import { checkLedgerInvitation } from "./browser-authentication-sample-ledger-invitation.mjs";
import { readFile } from "node:fs/promises";
import { setTimeout as delay } from "node:timers/promises";

const origin = "https://localhost:7443";
const displayName = "A".repeat(100);
const work = process.argv[2];
const browserPid = Number(process.argv[3]);

// 初期化結果からテスト用リンクだけを取得し、成功・失敗時とも出力しない。
const initial = await readFile(work + "/initialize.log", "utf8");
const invitation = initial.match(/^https:\/\/localhost:7443\/auth\/enroll#token=[A-Za-z0-9_-]{43}$/m)?.[0];
assert.ok(invitation, "The isolated sample did not issue an invitation.");

async function until(label, check, timeout = 10_000) {
    const end = Date.now() + timeout;
    do {
        const result = await check();
        if (result) return result;
        await delay(100);
    } while (Date.now() < end);
    throw new Error("Timed out: " + (typeof label === "function" ? label() : label));
}

// URL・ポート・ログ原文は出さず、起動時に到達した段階だけを伝える。
const startupBegan = performance.now();
let startupStage = "Chromium DevTools port file creation";
const target = await until(() => startupStage, async () => {
    // Git BashのPIDはWindows版NodeのPIDと同じとは限らないため、Windowsではポートファイルを待つ。
    if (process.platform !== "win32") {
        try { process.kill(browserPid, 0); }
        catch (error) {
            if (error.code === "ESRCH") throw new Error("Chromium exited before DevTools was ready.");
            throw new Error("Could not check Chromium process status.");
        }
    }
    let port;
    try {
        [port] = (await readFile(work + "/chromium/DevToolsActivePort", "utf8")).split("\n");
    } catch (error) {
        // Windowsではブラウザーがファイルを書き終えるまで共有違反になることがある。
        if (error.code === "EBUSY") {
            startupStage = "Chromium DevTools port file availability";
            return null;
        }
        if (error.code !== "ENOENT") throw new Error("Chromium DevTools port file could not be read.");
        startupStage = "Chromium DevTools port file creation";
        return null;
    }
    if (!/^\d{1,5}$/.test(port) || Number(port) < 1 || Number(port) > 65535) {
        startupStage = "Chromium DevTools valid port";
        return null;
    }
    startupStage = "Chromium DevTools HTTP response";
    try {
        const response = await fetch("http://127.0.0.1:" + port + "/json/list", { signal: AbortSignal.timeout(1_000) });
        if (!response.ok) return null;
        const tabs = await response.json();
        if (!Array.isArray(tabs)) return null;
        // 起動スクリプトで指定した空タブだけを使用し、Edge等の別の起動時ページを選ばない。
        startupStage = "Chromium initial blank page target";
        return tabs.find(tab => tab?.type === "page" && tab.url === "about:blank")?.webSocketDebuggerUrl;
    } catch {
        return null;
    }
}, 30_000);
console.log(`Chromium DevTools page target ready after ${Math.round(performance.now() - startupBegan)} ms.`);
let socket;
try { socket = new WebSocket(target); }
catch { throw new Error("Chromium DevTools WebSocket connection failed."); }
try {
    await until("Chromium DevTools WebSocket connection", () => {
        if (socket.readyState >= WebSocket.CLOSING) throw new Error("Chromium DevTools WebSocket connection failed.");
        return socket.readyState === WebSocket.OPEN;
    });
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
    const addAuthenticator = () => command("WebAuthn.addVirtualAuthenticator", { options: {
        protocol: "ctap2", transport: "internal", hasResidentKey: true, hasUserVerification: true,
        isUserVerified: true, automaticPresenceSimulation: true
    } });
    const { authenticatorId } = await addAuthenticator();

    async function openPage(url, pathname, ready) {
        const navigation = await command("Page.navigate", { url });
        if (navigation.errorText) {
            // 招待URLやブラウザーの任意文言は出力せず、既知のネットワークエラーだけを報告する。
            const known = ["net::ERR_ABORTED", "net::ERR_FAILED", "net::ERR_TIMED_OUT",
                "net::ERR_CONNECTION_REFUSED", "net::ERR_CONNECTION_RESET", "net::ERR_CONNECTION_CLOSED",
                "net::ERR_NAME_NOT_RESOLVED", "net::ERR_CERT_AUTHORITY_INVALID", "net::ERR_CERT_COMMON_NAME_INVALID",
                "net::ERR_CERT_DATE_INVALID", "net::ERR_SSL_PROTOCOL_ERROR"];
            const code = known.includes(navigation.errorText) ? navigation.errorText : "unclassified";
            throw new Error("Could not navigate to the sample page: " + code);
        }
        await command("Page.bringToFront");
        await until(pathname + " loaded", () => evaluate(
            "location.pathname === " + JSON.stringify(pathname) +
            " && document.readyState === 'complete' && !!window.AuthPasskeys && (" + ready + ")"));
    }
    // OSの設定を変えず、ブラウザーの利用する配色と実際の要素色の切替を確認する。
    async function checkColorSchemes(textSelector, surfaceSelector) {
        const colors = [];
        for (const scheme of ["light", "dark"]) {
            await command("Emulation.setEmulatedMedia", {
                features: [{ name: "prefers-color-scheme", value: scheme }]
            });
            const pair = await evaluate(`(() => {
                const text = document.querySelector(${JSON.stringify(textSelector)});
                let surface = document.querySelector(${JSON.stringify(surfaceSelector)});
                // 透明なセルでは、背後に見える最も近い祖先の背景を比較する。
                let background = getComputedStyle(surface).backgroundColor;
                while (background === "rgba(0, 0, 0, 0)" && surface.parentElement) {
                    surface = surface.parentElement;
                    background = getComputedStyle(surface).backgroundColor;
                }
                return [getComputedStyle(text).color, background];
            })()`);
            colors.push(pair);
        }
        await command("Emulation.setEmulatedMedia", { features: [] });
        assert.notEqual(colors[0][0], colors[1][0], textSelector + " text must follow the browser theme.");
        assert.notEqual(colors[0][1], colors[1][1], surfaceSelector + " background must follow the browser theme.");
    }
    const click = id => evaluate("document.getElementById(" + JSON.stringify(id) + ").click()");
    const readAccount = path => evaluate("(async () => {" +
        "const response = await fetch(" + JSON.stringify(path) + ", { cache: 'no-store' });" +
        "return { status: response.status, user: response.ok ? await response.json() : null };" +
        "})()");
    const whoami = () => readAccount("/sample/whoami");
    const passkeyCount = () => evaluate("document.getElementById('passkey-list').children.length");

    async function signIn(label) {
        await click("login");
        await until(label, () => evaluate("!document.getElementById('logout').hidden && !document.getElementById('logout').disabled"));
        return whoami();
    }

    async function signOut() {
        await click("logout");
        await until("signed-out UI", () => evaluate(
            "document.getElementById('message').textContent === 'ログアウトしました。' && !document.getElementById('login').disabled"));
        assert.equal((await whoami()).status, 401, "The protected API must refuse the browser again after logout.");
    }

    // 専用ページを実ブラウザーで開くが、復旧操作はしない。発行・保存はCLI統合テストが検証する。
    const recoveryPage = new URL(invitation);
    recoveryPage.pathname = "/auth/recover";
    await openPage(recoveryPage.href, "/auth/recover", "!document.getElementById('enrollment-form').hidden");
    assert.equal(await evaluate("document.getElementById('heading').textContent"), "パスキーの再登録");
    assert.equal(await evaluate("document.getElementById('display-name') === null && location.hash === ''"), true);

    await openPage(invitation, "/auth/enroll", "!document.getElementById('enrollment-form').hidden && !document.getElementById('register').disabled");
    await evaluate("document.getElementById('display-name').value = '　'");
    await click("register");
    assert.equal(await evaluate(
        "document.getElementById('display-name').getAttribute('aria-invalid') === 'true' && document.activeElement.id === 'display-name'"), true);
    await checkColorSchemes("#name-error", "#display-name");
    await evaluate(`(() => {
        const fetch = window.fetch;
        window.fetch = function (...args) {
            if (args[0] !== "/auth/enrollment/options") return fetch.apply(window, args);
            window.fetch = fetch;
            return new Promise(resolve => { window.releaseEnrollmentOptions = resolve; }).then(() => fetch.apply(window, args));
        };
    })()`);
    await evaluate("document.getElementById('display-name').value = " + JSON.stringify(displayName));
    await click("register");
    await until("real form locks display name while registration options are pending", () => evaluate(
        "typeof window.releaseEnrollmentOptions === 'function' && document.getElementById('display-name').disabled && " +
        "document.getElementById('register').disabled && document.getElementById('message').textContent.includes('登録中')"));
    await evaluate("window.releaseEnrollmentOptions()");
    await until("new passkey registered", () => evaluate("document.getElementById('heading').textContent === '登録完了'"));

    await openPage(origin + "/auth/login", "/auth/login", "!document.getElementById('login').hidden");
    assert.equal((await whoami()).status, 401, "The protected API must refuse the signed-out browser.");
    await checkColorSchemes("h1", "#login");
    const authenticated = await signIn("signed in with the first passkey");
    assert.equal(authenticated.status, 200, "The protected API must accept the signed-in browser.");
    assert.equal(authenticated.user?.displayName, displayName);
    assert.ok(/^[0-9a-f-]{36}$/i.test(authenticated.user?.authUserId), "Expected the authenticated account ID.");

    assert.equal(await passkeyCount(), 1, "Expected exactly one passkey before adding another.");
    assert.equal(await evaluate("document.getElementById('passkey-count').textContent"), "登録済み：1 / 20");
    assert.equal(await evaluate(`(() => {
        const [rename, remove] = document.querySelectorAll("#passkey-list button");
        const reason = document.getElementById("last-passkey-reason");
        return !rename.disabled && remove.disabled && !reason.hidden && reason.textContent.includes("ログイン手段");
    })()`), true, "Only deleting the last passkey must be disabled.");
    await evaluate("document.querySelector('#passkey-list button').click()");
    await evaluate("document.getElementById('passkey-name').value = '　'");
    await click("passkey-name-save");
    assert.equal(await evaluate(`(() => {
        const input = document.getElementById("passkey-name");
        const error = document.getElementById("passkey-name-error");
        return input.value === "　" && input.getAttribute("aria-invalid") === "true" &&
            input.getAttribute("aria-describedby") === error.id && !error.hidden &&
            error.textContent.includes("100文字") && document.activeElement === input;
    })()`), true, "An invalid name must remain focused with its field error.");
    await click("passkey-name-cancel");
    await until("passkey name dialog closed", () => evaluate("!document.getElementById('passkey-name-dialog').open"));
    await command("Emulation.setDeviceMetricsOverride", { width: 320, height: 720, deviceScaleFactor: 1, mobile: false });
    const longKeyName = "K".repeat(100);
    await evaluate("document.querySelector('#passkey-list button').click()");
    await evaluate("document.getElementById('passkey-name').value = " + JSON.stringify(longKeyName));
    await click("passkey-name-save");
    await until("renamed passkey is shown", () => evaluate("document.querySelector('#passkey-list span')?.textContent.startsWith(" + JSON.stringify(longKeyName) + ")"));
    assert.equal(await evaluate(`(() => {
        const root = document.documentElement;
        return innerWidth === 320 && root.scrollWidth <= root.clientWidth &&
            document.getElementById("person").textContent.includes(${JSON.stringify(displayName)}) &&
            document.getElementById("session-expiry").textContent.startsWith("ログイン期限:") &&
            document.getElementById("message").textContent.includes("パスキー名を変更しました");
    })()`), true, "At 320 CSS px the full names must fit, and the save notice must not replace session expiry.");
    await command("Emulation.clearDeviceMetricsOverride");
    const beforeVerification = await readAccount("/auth/me");
    assert.equal(beforeVerification.status, 200);
    const verifiedAt = Date.parse(beforeVerification.user.verifiedAtUtc);
    assert.ok(Number.isFinite(verifiedAt), "Expected the initial verification time.");
    await until("clock advanced beyond the initial verification", () => Date.now() > verifiedAt);

    await evaluate("globalThis.realNow = Date.now; Date.now = () => realNow() + 360000");
    try {
        await click("add-passkey");
        await until("reauthentication returned to the original operation", async () => {
            if (!await evaluate("!document.getElementById('add-passkey').disabled && " +
                "document.getElementById('message').textContent.includes('本人確認が完了')")) return false;
            const current = await readAccount("/auth/me");
            return current.status === 200 && Date.parse(current.user.verifiedAtUtc) > verifiedAt;
        });
        assert.equal(await passkeyCount(), 1, "Reauthentication must wait for an explicit second operation.");
    } finally {
        await evaluate("Date.now = realNow; delete globalThis.realNow");
    }
    const afterVerification = await readAccount("/auth/me");
    assert.equal(afterVerification.user.authUserId, authenticated.user.authUserId);
    assert.equal(afterVerification.user.expiresAtUtc, beforeVerification.user.expiresAtUtc,
        "Reauthentication must not extend the session.");

    // 既存のパスキーはサーバーに残し、別の認証器に2本目を作る。
    await command("WebAuthn.removeVirtualAuthenticator", { authenticatorId });
    await addAuthenticator();
    await click("add-passkey");
    await until("second passkey added", async () => (await passkeyCount()) === 2 && await evaluate(
        "!document.getElementById('add-passkey').disabled && " +
        "document.getElementById('message').textContent.includes('パスキーを追加しました。')"));
    assert.equal(await evaluate("document.getElementById('passkey-count').textContent"), "登録済み：2 / 20");
    assert.equal(await evaluate("document.getElementById('last-passkey-reason').hidden"), true);
    assert.deepEqual(await whoami(), authenticated, "Adding a passkey must keep the same authenticated account.");

    await signOut();
    // 1本目の仮想認証器は外したままにし、追加した鍵だけで再ログインする。
    const signedInAgain = await signIn("signed in with only the second passkey");
    assert.deepEqual(signedInAgain, authenticated, "Only the second passkey must restore access as the same account.");

    await openPage(origin + "/admin/account-management", "/admin/account-management",
        "!document.getElementById('invite').disabled && document.getElementById('accounts').rows.length === 1");
    await checkColorSchemes("#accounts td", "#accounts td");
    // モバイル端末ではなく、同じブラウザーの表示幅と標準キーボード動作を確認する。
    await command("Emulation.setDeviceMetricsOverride", { width: 320, height: 720, deviceScaleFactor: 1, mobile: false });
    const pressKey = async (key, windowsVirtualKeyCode, text = "") => {
        const params = { key, code: key, windowsVirtualKeyCode };
        await command("Input.dispatchKeyEvent", { ...params, type: text ? "keyDown" : "rawKeyDown", text });
        await command("Input.dispatchKeyEvent", { ...params, type: "keyUp" });
    };
    assert.equal(await evaluate(`(() => {
        const root = document.documentElement;
        const list = document.querySelector(".table");
        return innerWidth === 320 && root.scrollWidth <= root.clientWidth &&
            list.scrollWidth > list.clientWidth && ["auto", "scroll"].includes(getComputedStyle(list).overflowX);
    })()`), true, "At 320 CSS px, horizontal scrolling must stay within the account list.");
    await evaluate("document.getElementById('reload').focus()");
    await pressKey("Tab", 9);
    assert.equal(await evaluate("document.activeElement.id"), "invite");
    await pressKey("Enter", 13, "\r");
    await until("keyboard opens the invitation dialog and focuses the note", () => evaluate(
        "document.getElementById('operation').open && document.activeElement.id === 'note'"));
    assert.equal(await evaluate(`(() => {
        const { left, right } = document.getElementById("operation").getBoundingClientRect();
        return left >= 0 && right <= innerWidth;
    })()`), true, "The invitation dialog must fit the narrow viewport.");
    await pressKey("Tab", 9);
    assert.equal(await evaluate("document.activeElement.id"), "confirm");
    await pressKey("Escape", 27);
    await until("Escape closes the dialog and restores focus to its trigger", () => evaluate(
        "!document.getElementById('operation').open && document.activeElement.id === 'invite'"));
    await command("Emulation.clearDeviceMetricsOverride");
    console.log("Admin at 320 CSS px: list scrolls locally; Tab, Enter and Escape kept the expected focus.");

    await click("invite");
    assert.equal(await evaluate("document.getElementById('operation').open"), true);
    const note = "ブラウザー検証用の招待メモ";
    await evaluate("document.getElementById('note').value = " + JSON.stringify(note));

    // 同じ管理画面を開いたまま通常のログアウトAPIで、現在のセッションを無効にする。
    await evaluate("window.AuthPasskeys.send('/auth/logout')");
    assert.equal((await whoami()).status, 401);
    await click("confirm");
    await until("admin operation waiting for sign-in", () => evaluate(
        "document.getElementById('operation').open && document.getElementById('confirm').hidden && " +
        "document.getElementById('operation-details').hidden && " +
        "!document.getElementById('login-again').hidden && !document.getElementById('login-again').disabled"));

    let invitationPosts = 0;
    await command("Network.enable");
    function countInvitationPosts(event) {
        const data = JSON.parse(event.data);
        const request = data.method === "Network.requestWillBeSent" ? data.params.request : null;
        if (request?.method === "POST" && request.url === origin + "/admin/accounts") invitationPosts++;
    }
    socket.addEventListener("message", countInvitationPosts);
    await evaluate(`(() => {
        const fetch = window.fetch;
        let failList = true;
        window.adminRecoveryRequests = [];
        window.fetch = function (path, ...args) {
            window.adminRecoveryRequests.push(path);
            if (path === "/auth/login/verify") {
                return fetch.call(window, path, ...args).then(response => {
                    if (response.status !== 204) return response;
                    window.adminLoginResultDropped = true;
                    throw new TypeError("synthetic lost login response");
                });
            }
            if (path === "/admin/accounts" && failList) {
                failList = false;
                return Promise.resolve(new Response(null, { status: 503 }));
            }
            return fetch.call(window, path, ...args);
        };
        window.restoreAdminRecoveryFetch = () => { window.fetch = fetch; };
    })()`);
    await click("login-again");
    await until("lost admin login result is checked and subsequent list failure is shown in the dialog", () => evaluate(
        "window.adminLoginResultDropped === true && document.getElementById('operation-details').hidden && " +
        "document.getElementById('confirm').hidden && " +
        "document.getElementById('login-again').textContent === '再試行' && !document.getElementById('login-again').disabled && " +
        "document.getElementById('dialog-message').textContent.includes('一覧を取得できません')"));
    assert.deepEqual(await whoami(), authenticated, "The first explicit sign-in succeeded.");
    await evaluate("window.adminRecoveryRequests.length = 0");
    await click("login-again");
    await until("admin operation restored after sign-in", () => evaluate(
        "location.pathname === '/admin/account-management' && document.getElementById('operation').open && " +
        "!document.getElementById('operation-details').hidden && document.getElementById('login-again').hidden && " +
        "!document.getElementById('confirm').hidden && !document.getElementById('confirm').disabled"));
    assert.deepEqual(await evaluate("window.adminRecoveryRequests"), ["/auth/me", "/admin/accounts"],
        "Retry after a successful sign-in must repeat only account and list reads.");
    await evaluate("window.restoreAdminRecoveryFetch()");
    assert.deepEqual(await whoami(), authenticated, "The same administrator must be signed in again.");
    assert.equal(await evaluate("document.getElementById('note').value"), note, "The invitation note must be restored.");
    assert.equal(await evaluate("document.getElementById('accounts').rows.length"), 1, "No invitation should be created.");
    await click("close");
    await until("admin dialog closed", () => evaluate("!document.getElementById('operation').open"));
    assert.equal(invitationPosts, 0, "Signing in again must not submit the invitation.");

    // Chromiumの利用者操作で新規招待を送信し、保存成功後の応答喪失を合成する。
    await command("Page.enable");
    await click("invite");
    await evaluate(`(() => {
        document.getElementById("note").value = "応答喪失のブラウザー検証";
        const originalFetch = window.fetch;
        window.fetch = async (path, options) => {
            const response = await originalFetch(path, options);
            if (path === "/admin/accounts" && options?.method === "POST" && response.status === 201) {
                window.fetch = originalFetch;
                throw new TypeError("Synthetic lost response after the real successful write");
            }
            return response;
        };
    })()`);
    const point = await evaluate(`(() => {
        const rect = document.getElementById("confirm").getBoundingClientRect();
        return { x: rect.left + rect.width / 2, y: rect.top + rect.height / 2 };
    })()`);
    await command("Input.dispatchMouseEvent", { type: "mousePressed", button: "left", clickCount: 1, ...point });
    await command("Input.dispatchMouseEvent", { type: "mouseReleased", button: "left", clickCount: 1, ...point });
    await until("unknown invitation result", () => evaluate(
        "document.getElementById('confirm').textContent === '同じ内容で再試行' && !document.getElementById('confirm').disabled"));
    await click("close");
    assert.equal(await evaluate("document.getElementById('discard-creation').open && document.getElementById('operation').open"), true);
    await command("Input.dispatchKeyEvent", { type: "keyDown", key: "Escape", code: "Escape", windowsVirtualKeyCode: 27 });
    await command("Input.dispatchKeyEvent", { type: "keyUp", key: "Escape", code: "Escape", windowsVirtualKeyCode: 27 });
    await until("native confirmation dismissed without discarding the invitation", () => evaluate(
        "!document.getElementById('discard-creation').open && document.getElementById('operation').open && " +
        "document.getElementById('note').value === '応答喪失のブラウザー検証'"));
    let pendingDialog;
    function seeDialog(event) {
        const data = JSON.parse(event.data);
        if (data.method === "Page.javascriptDialogOpening") pendingDialog = data.params.type;
    }
    socket.addEventListener("message", seeDialog);
    const departure = command("Page.navigate", { url: origin + "/auth/login" });
    try {
        await until("native departure warning", () => pendingDialog === "beforeunload");
        await command("Page.handleJavaScriptDialog", { accept: false });
    } finally {
        await departure;
        socket.removeEventListener("message", seeDialog);
    }
    assert.equal(await evaluate("location.pathname"), "/admin/account-management");
    assert.equal(await evaluate("document.getElementById('note').value"), "応答喪失のブラウザー検証");
    await click("confirm");
    await until("same invitation replayed", () => evaluate(
        "!document.getElementById('close').disabled && document.getElementById('accounts').rows.length === 2 && " +
        "document.getElementById('dialog-message').textContent.includes('作成済み')"));
    assert.equal(invitationPosts, 2, "Only the initial invitation and its explicit identical retry may be submitted.");
    assert.equal(await evaluate(`(() => {
        const table = document.querySelector("table");
        const rows = Array.from(document.getElementById("accounts").rows);
        return !table.tHead.textContent.includes("アカウントID") && rows.every(row => row.cells.length === 6) &&
            rows.filter(row => row.textContent.includes("（作成済み）")).length === 1 &&
            document.getElementById("invitation-url").value === "";
    })()`), true);
    await click("close");
    await until("completed invitation dialog closed", () => evaluate("!document.getElementById('operation').open"));

    await click("invite");
    await evaluate("document.getElementById('note').value = '期限表示のブラウザー検証'");
    await click("confirm");
    await until("new invitation result and expiry shown", () => evaluate(
        "!document.getElementById('issued').hidden && !document.getElementById('close').disabled && " +
        "document.getElementById('invitation-url').value.includes('/auth/enroll#token=') && " +
        "document.getElementById('invitation-expiration').textContent.startsWith('有効期限：')"));
    await click("close");
    await until("closed invitation clears URL and expiry", () => evaluate(
        "!document.getElementById('operation').open && document.getElementById('invitation-url').value === '' && " +
        "document.getElementById('invitation-expiration').textContent === ''"));

    const invitationRow = "Array.from(document.getElementById('accounts').rows).find(row => row.cells[1].textContent === " +
        "'期限表示のブラウザー検証')";
    const rowAction = (row, label) => "Array.from((" + row + ").querySelectorAll('button')).find(button => button.textContent === " +
        JSON.stringify(label) + ")";
    await evaluate("(() => { const button = " + rowAction(invitationRow, "取消") + "; button.focus(); button.click(); })()");
    await until("invitation cancellation dialog opened", () => evaluate(
        "document.getElementById('operation').open && document.getElementById('dialog-title').textContent.includes('取り消す')"));
    await evaluate("document.getElementById('confirm').focus()");
    await click("confirm");
    await until("cancelled invitation restores focus to the same account", () => evaluate(
        "!document.getElementById('operation').open && !document.getElementById('reload').disabled && " +
        "document.activeElement === " + rowAction(invitationRow, "再発行")));

    for (const type of ["rawKeyDown", "keyUp"])
        await command("Input.dispatchKeyEvent", { type, key: "Tab", code: "Tab", windowsVirtualKeyCode: 9 });
    await until("keyboard tab continues to the next action in the same account", () => evaluate(
        "document.activeElement === " + rowAction(invitationRow, "メモ編集")));
    await evaluate("document.activeElement.click()");
    await until("note dialog opened", () => evaluate(
        "document.getElementById('operation').open && document.getElementById('dialog-title').textContent.includes('メモを編集')"));
    await evaluate("document.getElementById('note').value = 'メモ編集後のフォーカス検証'; document.getElementById('confirm').focus()");
    await click("confirm");
    const editedRow = invitationRow.replace("期限表示のブラウザー検証", "メモ編集後のフォーカス検証");
    await until("saved note restores focus to the edited account", () => evaluate(
        "!document.getElementById('operation').open && !document.getElementById('reload').disabled && " +
        "document.activeElement === " + rowAction(editedRow, "メモ編集")));

    await click("invite");
    await evaluate(`(() => {
        document.getElementById("note").value = "履歴に引き継がない入力";
        window.oldAdminDocument = true;
        window.addEventListener("pageshow", event => { window.oldAdminPagePersisted = event.persisted; }, { once: true });
    })()`);
    const history = await command("Page.getNavigationHistory");
    const adminEntry = history.entries[history.currentIndex].id;
    await openPage(origin + "/auth/login", "/auth/login", "!document.getElementById('logout').disabled");
    await command("Page.navigateToHistoryEntry", { entryId: adminEntry });
    await until("admin history returned safely", () => evaluate(
        "location.pathname === '/admin/account-management' && document.readyState === 'complete' && " +
        "document.getElementById('accounts').rows.length === 3 && !document.getElementById('invite').disabled"));
    assert.equal(await evaluate(
        "!document.getElementById('operation').open && document.getElementById('note').value === '' && " +
        "document.getElementById('invitation-url').value === ''"), true);
    const sameDocument = await evaluate("window.oldAdminDocument === true");
    if (sameDocument)
        assert.equal(await evaluate("window.oldAdminPagePersisted"), true, "Expected a real persisted pageshow after cache restoration.");
    console.log("Browser history return: " + (sameDocument ? "same document (pageshow.persisted = true)" : "fresh document (no bfcache)") +
        "; dialog and unsaved note not restored; invitation URL not redisplayed.");
    assert.equal(invitationPosts, 3, "Returning from history must not submit an invitation.");
    socket.removeEventListener("message", countInvitationPosts);

    await evaluate(`(() => {
        const fetch = window.fetch;
        let failList = true;
        window.adminReloadRequests = [];
        window.fetch = function (path, ...args) {
            if (path === "/auth/me" || path === "/admin/accounts") window.adminReloadRequests.push(path);
            if (path === "/admin/accounts" && failList) {
                failList = false;
                return Promise.resolve(new Response(null, { status: 503 }));
            }
            return fetch.call(window, path, ...args);
        };
    })()`);
    await click("reload");
    await until("ordinary admin list failure clears old rows and stops writes", () => evaluate(
        "document.getElementById('reload').textContent === '再試行' && !document.getElementById('reload').disabled && " +
        "document.getElementById('accounts').rows.length === 0 && document.getElementById('invite').disabled"));
    await click("reload");
    await until("admin list retry gets actual HTTPS rows", () => evaluate(
        "document.getElementById('reload').textContent === '再読み込み' && !document.getElementById('invite').disabled && " +
        "document.getElementById('accounts').rows.length === 3"));
    assert.deepEqual(await evaluate("window.adminReloadRequests"), ["/auth/me", "/admin/accounts", "/admin/accounts"],
        "Retrying an ordinary admin list failure must not repeat the confirmed identity read.");

    await checkLedgerInvitation({ origin, displayName, command, socket, evaluate, until, openPage, click, checkColorSchemes });

    let registrationPosts = 0;
    function countRegistrationPosts(event) {
        const data = JSON.parse(event.data);
        const request = data.method === "Network.requestWillBeSent" ? data.params.request : null;
        if (request?.method === "POST" && (request.url === origin + "/auth/enrollment/options" ||
            request.url === origin + "/auth/enrollment/verify")) registrationPosts++;
    }
    socket.addEventListener("message", countRegistrationPosts);
    await openPage(invitation, "/auth/enroll",
        "!document.getElementById('enrollment-logout').hidden && !document.getElementById('enrollment-logout').disabled");
    assert.equal(await evaluate("document.getElementById('enrollment-form').hidden && location.hash === ''"), true);
    assert.deepEqual(await whoami(), authenticated, "Opening enrollment must not sign out the administrator.");
    await evaluate("window.enrollmentSameDocument = true");
    await click("enrollment-logout");
    await until("explicit logout returns to enrollment in the same document", () => evaluate(
        "window.enrollmentSameDocument === true && location.hash === '' && !document.getElementById('enrollment-form').hidden && " +
        "document.getElementById('enrollment-logout').hidden && !document.getElementById('register').disabled"));
    assert.equal((await whoami()).status, 401);
    assert.equal(registrationPosts, 0, "Opening enrollment and logging out must not send registration requests.");

    // 既に使ったサンプル招待の実HTTP 400でも、リンク不正と断定せず手動再試行を残す。
    await evaluate("document.getElementById('display-name').value = " + JSON.stringify(displayName));
    await click("register");
    await until("enrollment options 400 leaves the form available", () => evaluate(
        "!document.getElementById('enrollment-form').hidden && !document.getElementById('register').disabled && " +
        "document.getElementById('message').textContent.includes('入力や招待リンクを確認し')"));
    assert.equal(registrationPosts, 1);
    assert.equal(await evaluate("document.getElementById('display-name').value"), displayName);
    socket.removeEventListener("message", countRegistrationPosts);

    console.log("Browser authentication: registered, signed in, verified again, added a second passkey, signed out, signed in with only the second passkey, restored the admin invitation draft without sending it, and explicitly signed out on enrollment without auto-submitting registration.");
} finally {
    socket.close();
}
