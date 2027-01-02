"use strict";
(() => {
const http = window.BusinessHttp;
const id = key => document.getElementById(key);
const form = id("receiptForm");
const ledgerId = new URLSearchParams(location.search).get("ledgerId");
const ledgerPath = "/ledgers/" + encodeURIComponent(ledgerId ?? "");
const path = ledgerPath + "/receipts";
const fields = window.ReceiptFormFields.buildFields(changed);
let owner, ready = false, busy = false, composing = false, ended = false;
let attempted, unknown, rejected, timer, preview, generation = 0;
let draft, fingerprint, dirty = false, conflict = false;
function warnOnLeave(event) {
    event.preventDefault();
    event.returnValue = true;
}
function protectDraft(value) {
    if (value === dirty) return;
    dirty = value;
    if (value) window.addEventListener("beforeunload", warnOnLeave);
    else window.removeEventListener("beforeunload", warnOnLeave);
}

// 未確定の書込はこのページ・本人・接続先から持ち出さない。
const signal = window.AuthPasskeys.pageLifetime(() => {
    ready = false;
    busy = false;
    composing = false;
    stopPreview();
    if (attempted?.sent) unknown = attempted;
    attempted = null;
    form.hidden = true;
    lock();
}, () => start());

function status(text) { id("message").textContent = text; }
function stopPreview() {
    generation++;
    clearTimeout(timer);
    preview?.abort();
    preview = null;
    id("retryPreview").hidden = true;
    id("previewTotal").textContent = "未計算";
    fingerprint = undefined;
    draft = null;
}
function lock() {
    id("checkFields").hidden = !ready || busy || !!unknown || conflict || !!draft;
    id("entry").disabled = !ready || busy || !!unknown || conflict;
    id("saveReceipt").disabled = !ready || busy || !!unknown || !draft || rejected || conflict || composing;
    id("retrySave").hidden = !unknown || !ready || conflict;
    id("retrySave").disabled = busy;
}
function end(text) {
    ended = true;
    protectDraft(false);
    ready = false;
    unknown = null;
    stopPreview();
    fields.clear();
    form.hidden = true;
    id("reload").hidden = id("login").hidden = true;
    status(text);
    lock();
}
function pause(error) {
    stopPreview();
    ready = false;
    lock();
    form.hidden = true;
    id("login").hidden = error?.status !== 401;
    id("reload").hidden = error?.status === 401;
    status(error?.status === 401 ? "ログインが失効しました。同じアカウントでログインし直してください。" :
        "本人・家計簿・マスタを確認できません。入力は保持しています。再確認してください。");
}

async function start(signIn = false) {
    if (ended || busy) return;
    const life = signal();
    if (life.aborted) return;
    if (!http.isId(ledgerId) || new URLSearchParams(location.search).getAll("ledgerId").length !== 1) {
        end("家計簿を特定できません。記録一覧から開き直してください。");
        return;
    }
    id("back").href = "/records?ledgerId=" + encodeURIComponent(ledgerId);
    busy = true;
    ready = false;
    form.hidden = true;
    id("reload").hidden = id("login").hidden = true;
    stopPreview();
    lock();
    try {
        if (signIn) await window.AuthPasskeys.signIn(life);
        const account = await http.account(life);
        if (life.aborted) return;
        if (owner && owner !== account.authUserId) {
            end("ログイン中のアカウントが変わったため、以前の入力を破棄しました。");
            return;
        }
        owner = account.authUserId;
        let ledger;
        try { ledger = await http.get(ledgerPath, life); }
        catch (error) {
            if (!life.aborted && error.status === 404 && error.code === "not_found") {
                end("家計簿に参加していないため、登録を終了しました。");
                return;
            }
            throw error;
        }
        if (life.aborted) return;
        if (!http.sameId(ledger.ledgerId, ledgerId) || !["Admin", "Editor", "Viewer"].includes(ledger.role) ||
            !(ledger.myPersonId === null || http.isId(ledger.myPersonId))) throw new Error();
        if (ledger.role === "Viewer" || ledger.role === "Editor" && ledger.myPersonId === null) {
            end("この家計簿に登録する権限がないため、入力を終了しました。");
            return;
        }
        const [people, payments, categories, rates] = await Promise.all(
            [ledgerPath + "/people", ledgerPath + "/payment-methods", ledgerPath + "/categories", "/tax-rates"].map(p => http.get(p, life)));
        if (life.aborted) return;
        const data = window.ReceiptFormFields.masters(ledger, people, payments, categories, rates);
        const selected = unknown?.body.paymentMethodId || id("paymentMethodId").value;
        const method = selected && data.methods.find(m => http.sameId(m.paymentMethodId, selected));
        if (ledger.role === "Editor" && method && !http.sameId(method.ownerPersonId, ledger.myPersonId)) {
            end("選択中の支払方法への登録権限がなくなったため、入力を終了しました。");
            return;
        }
        fields.load(data);
        ready = true;
        form.hidden = false;
        const eligibleMethods = data.methods.filter(m => ledger.role === "Admin" || http.sameId(m.ownerPersonId, ledger.myPersonId));
        status(conflict ? "要求の内容が一致しないため登録を終了しました。一覧を確認してください。" :
            unknown ? "登録結果が不明です。元の要求だけを再送できます。" :
            !eligibleMethods.length || !data.categories.length ? "登録には支払方法と科目が必要です。Windows版でマスタを準備してください。" :
            "必要な項目が揃うと、保存前に合計を自動計算します。");
    } catch (error) {
        if (!life.aborted) pause(error);
    } finally {
        if (!life.aborted) {
            busy = false;
            lock();
            if (ready && !unknown && !conflict) changed(false);
        }
    }
}
function changed(schedule = true) {
    if (!ready || busy || unknown || conflict) return;
    if (schedule && !composing) protectDraft(fields.modified());
    const next = composing ? null : fields.snapshot();
    const key = next ? JSON.stringify(next) : null;
    if (fingerprint === key) return;
    stopPreview();
    fields.clearErrors();
    if (rejected) status("入力が変わりました。必要な項目が揃うと合計を自動計算します。");
    draft = next;
    fingerprint = key;
    rejected = false;
    lock();
    if (next && schedule) {
        const run = generation;
        timer = setTimeout(() => calculate(next, run), 650);
    } else if (next) id("retryPreview").hidden = false;
}
function inputRejection(error) {
    return error.status === 413 || error.status === 415 || error.code === "invalid_input";
}
function needsAccessCheck(error) {
    return [401, 403, 404].includes(error.responseStatus ?? error.status);
}
function describe(error) {
    return error?.message || "通信を完了できませんでした。";
}
async function calculate(input, run) {
    if (!ready || busy || !input || run !== generation) return;
    const controller = new AbortController();
    preview = controller;
    const active = AbortSignal.any([signal(), controller.signal]);
    id("retryPreview").hidden = true;
    id("previewTotal").textContent = "計算中…";
    try {
        const response = await http.send(path + "/preview", input, { signal: active });
        if (response.status !== 200) throw await http.failure(response);
        const result = await http.json(response);
        if (!Number.isInteger(result.totalAmount) || result.totalAmount < -2147483648 || result.totalAmount > 2147483647)
            throw new Error("計算結果を確認できません。");
        if (!active.aborted && run === generation) {
            id("previewTotal").textContent = window.ReceiptFormFields.amount(result.totalAmount);
            status("合計を確認しました。登録する場合は［登録］を押してください。");
        }
    } catch (error) {
        if (active.aborted || run !== generation) return;
        if (error.status === 401) { pause(error); return; }
        if (needsAccessCheck(error)) { await start(); return; }
        rejected = inputRejection(error);
        id("previewTotal").textContent = rejected ? "計算できません。" + fields.showErrors(error) :
            "合計未確認。再計算するか、そのまま登録できます。";
        status(describe(error));
        id("retryPreview").hidden = rejected;
        lock();
    }
}
function validLocation(response) {
    const raw = response.headers.get("Location");
    if (!raw || raw.includes(",") || /[\s\\?#]/.test(raw)) return false;
    const url = new URL(raw, location.origin);
    const parts = url.pathname.split("/");
    return url.origin === location.origin && !url.username && !url.password && parts.length === 5 &&
        parts[1] === "ledgers" && http.sameId(parts[2], ledgerId) && parts[3] === "receipts" && http.isId(parts[4]);
}
async function save(retry) {
    if (busy || !ready || composing || conflict || retry !== !!unknown || !retry && id("saveReceipt").disabled) return;
    const input = retry ? unknown.body : fields.snapshot();
    if (!input) return;
    const life = signal();
    let invalid;
    const packet = retry ? unknown : { body: input, key: crypto.randomUUID(), sent: false };
    attempted = packet;
    busy = true;
    stopPreview();
    lock();
    status(retry ? "同じ内容で確認しています…" : "登録しています…");
    try {
        // 開いたまま別タブでログインを切り替えた場合、元の本人の入力を送らない。
        let current;
        try { current = await http.account(life); }
        catch (error) {
            if (!life.aborted) pause(error);
            return;
        }
        if (life.aborted) return;
        if (current.authUserId !== owner) {
            end("ログイン中のアカウントが変わったため、以前の入力を破棄しました。");
            return;
        }
        const response = await http.send(path, input, { signal: life, key: packet.key, beforeSend: () => { packet.sent = true; } });
        if (response.status !== 201) throw await http.failure(response, true);
        if (!validLocation(response) || (await response.arrayBuffer()).byteLength !== 0) throw new Error();
        if (life.aborted) return;
        attempted = unknown = null;
        ready = false;
        ended = true;
        protectDraft(false);
        fields.clear();
        lock();
        status("登録しました。保存月の一覧へ移動します。");
        location.replace("/records?ledgerId=" + encodeURIComponent(ledgerId) + "&month=" + input.transactionAt.slice(0, 7));
    } catch (error) {
        if (life.aborted) return;
        if (packet.sent && (error.outcomeUnknown !== false && !error.status || error.status === 409))
            unknown = packet;
        if (error.code === "request_conflict") {
            conflict = true;
            status(unknown ? "元の登録の成否は不明です。要求の内容が一致しないため再送を終了します。一覧を確認してください。" :
                "保存要求の内容が一致しません。この登録を終了し、一覧からやり直してください。");
        } else if (error.status === 401) pause(error);
        else if (needsAccessCheck(error)) {
            busy = false;
            await start();
        } else {
            rejected = inputRejection(error);
            if (rejected && !unknown) invalid = error;
            status(unknown ? "登録結果が不明です。入力を変更せず、同じ内容で再送してください。" : describe(error));
        }
    } finally {
        if (!life.aborted) {
            attempted = null;
            busy = false;
            lock();
            if (ready && !unknown && !conflict) {
                const denied = rejected;
                changed(false);
                rejected = denied;
                if (invalid) status("登録できません。" + fields.showErrors(invalid));
                lock();
            }
        }
    }
}
form.addEventListener("submit", e => {
    e.preventDefault();
    void save(false);
});
form.addEventListener("compositionstart", () => { composing = true; changed(); });
form.addEventListener("compositionend", () => { composing = false; changed(); });
id("checkFields").addEventListener("click", () => {
    if (ready && !busy && !unknown && !draft && form.reportValidity())
        status("各科目に明細を1件以上入力してください。");
});
id("retrySave").addEventListener("click", () => save(true));
id("retryPreview").addEventListener("click", () => calculate(draft, generation));
id("login").addEventListener("click", () => start(true));
id("reload").addEventListener("click", () => start());
void start();
})();
