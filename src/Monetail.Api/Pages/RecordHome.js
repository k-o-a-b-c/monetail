"use strict";
(() => {
const http = window.BusinessHttp;
const el = id => document.getElementById(id);
const monthPattern = /^(?!0000)\d{4}-(?:0[1-9]|1[0-2])$/;
let month;
let busy = false, retry = null, actor, opened, pending, verifying = false;
const notice = text => { el("notice").textContent = text; };
const recordsUrl = (id, at) => "/records?" + new URLSearchParams({ ledgerId: id, month: at });
const visible = id => { for (const section of ["ledgers", "records", "create"]) el(section).hidden = section !== id; };
function ledger(row) {
    if (!http.isId(row?.ledgerId) || !http.isId(row.revision) || !["Admin", "Editor", "Viewer"].includes(row.role) ||
        !(row.myPersonId === null || http.isId(row.myPersonId)) || typeof row.name !== "string" || !row.name.trim()) throw Error();
    return row;
}
function list(data) {
    if (!http.isId(data?.orderRevision) || !Array.isArray(data.ledgers)) throw Error();
    const rows = data.ledgers.map(ledger);
    if (new Set(rows.map(r => http.canonicalUuid(r.ledgerId))).size !== rows.length) throw Error();
    return rows;
}
function release() {
    visible(null);
    el("ledger-list").replaceChildren();
    el("rows").replaceChildren();
    el("receipt-new").hidden = el("choose").hidden = true;
    el("ledger-name").value = "";
    el("resend").hidden = el("sign-in").hidden = el("retry").hidden = true;
    el("ledger-name").disabled = el("create-ledger").disabled = verifying = false;
    actor = opened = pending = retry = null;
    notice("確認しています…");
    busy = false;
}
async function run(action) {
    const signal = pageSignal();
    if (busy || signal.aborted) return;
    busy = true;
    el("retry").hidden = true;
    retry = null;
    try { await action(signal); }
    catch (error) {
        if (signal.aborted) return;
        if (error.status === 401) { release(); location.replace("/auth/login"); return; }
        if (error.status === 403 || error.status === 404) {
            visible(null);
            el("rows").replaceChildren();
            el("choose").hidden = false;
            opened = null;
            action = initialize;
        }
        if (!pending) { retry = opened && action === initialize ? showMonth : action; el("retry").hidden = false; }
        notice(error.message || "取得できませんでした。再試行してください。");
    } finally { if (!signal.aborted) busy = false; }
}
async function readPost(path, signal) {
    const response = await http.send(path, undefined, { signal });
    if (response.status !== 200) throw await http.failure(response);
    return http.json(response);
}
async function initialize(signal) {
    const params = new URLSearchParams(location.search);
    const selected = params.get("ledgerId");
    const wantsList = location.pathname === "/records/ledgers";
    const wantsCreate = location.pathname === "/records/ledgers/new";
    const now = new Date();
    month = params.get("month") ?? String(now.getFullYear()).padStart(4, "0") + "-" + String(now.getMonth() + 1).padStart(2, "0");
    opened = null;
    if (!monthPattern.test(month) || params.getAll("month").length > 1 || params.getAll("ledgerId").length > 1 || selected !== null && !http.isId(selected)) {
        notice("家計簿または表示月を確認できません。");
        el("choose").hidden = false;
        return;
    }
    const account = await http.account(signal);
    signal.throwIfAborted();
    actor = account;
    if (wantsCreate) { visible("create"); notice(""); return; }
    if (wantsList) return choose(signal);
    if (selected === null) {
        const last = await readPost("/ledgers/open-last", signal);
        signal.throwIfAborted();
        if (last.ledger === null) return choose(signal);
        opened = ledger(last.ledger);
        history.replaceState(null, "", recordsUrl(opened.ledgerId, month));
    } else {
        const current = ledger(await http.get("/ledgers/" + selected, signal));
        signal.throwIfAborted();
        if (!http.sameId(current.ledgerId, selected)) throw Error();
        opened = current;
    }
    el("heading").textContent = "記録ホーム";
    el("ledger-title").textContent = opened.name + "のレシート";
    el("month").value = month;
    el("choose").hidden = false;
    el("receipt-new").hidden = !(opened.role === "Admin" || opened.role === "Editor" && opened.myPersonId);
    el("receipt-new").href = "/receipts/new?" + new URLSearchParams({ledgerId: opened.ledgerId});
    visible("records");
    await showMonth(signal);
}
async function choose(signal) {
    const rows = list(await http.get("/ledgers", signal));
    signal.throwIfAborted();
    if (!rows.length) { location.replace("/records/ledgers/new"); return; }
    history.replaceState(null, "", "/records/ledgers");
    visible("ledgers");
    el("heading").textContent = "家計簿一覧";
    el("ledger-list").replaceChildren();
    for (const row of rows) {
        const item = document.createElement("li");
        const button = document.createElement("button");
        button.type = "button";
        button.textContent = row.name;
        button.addEventListener("click", () => run(async scope => {
            const active = ledger(await readPost("/ledgers/" + row.ledgerId + "/open", scope));
            scope.throwIfAborted();
            if (!http.sameId(active.ledgerId, row.ledgerId)) throw Error();
            location.assign(recordsUrl(row.ledgerId, month));
        }));
        item.append(button);
        el("ledger-list").append(item);
    }
    notice("");
}
async function showMonth(signal) {
    el("rows").replaceChildren();
    el("rows-container").hidden = true;
    const data = await http.get("/ledgers/" + opened.ledgerId + "/receipts?month=" + month, signal);
    signal.throwIfAborted();
    if (!Array.isArray(data.receipts) || data.nextCursor !== null) throw Error();
    const nodes = document.createDocumentFragment();
    const ids = new Set();
    for (const row of data.receipts) {
        if (!http.isId(row?.receiptId) || ids.has(http.canonicalUuid(row.receiptId)) || !http.isId(row.paymentMethodId) ||
            typeof row.transactionAt !== "string" || !/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}$/.test(row.transactionAt) ||
            !row.transactionAt.startsWith(month + "-") || typeof row.shopName !== "string" || !row.shopName.trim() ||
            typeof row.isProvisional !== "boolean" || !Number.isInteger(row.totalAmount) || row.totalAmount < -2147483648 || row.totalAmount > 2147483647 ||
            ![row.shopLocation, row.memo].every(v => v === null || typeof v === "string")) throw Error();
        ids.add(http.canonicalUuid(row.receiptId));
        const tr = document.createElement("tr");
        for (const [index, value] of [row.transactionAt.replace("T", " "), row.shopName, row.shopLocation,
            row.totalAmount.toLocaleString("ja-JP") + "円", row.memo, row.isProvisional ? "仮登録" : ""].entries()) {
            const td = document.createElement("td");
            if (index === 3) td.className = "amount";
            td.textContent = value ?? "";
            tr.append(td);
        }
        nodes.append(tr);
    }
    el("rows").replaceChildren(nodes);
    el("rows-container").hidden = !data.receipts.length;
    notice(data.receipts.length ? "" : "この月のレシートはありません。");
}
async function create(signal, resend) {
    const name = window.AuthPasskeys.normalizeSavedText(el("ledger-name").value);
    if (!resend && (!name || name.length > 100)) { notice("家計簿名は1〜100文字で入力してください。"); return; }
    const op = pending ?? { key: crypto.randomUUID(), name };
    let sent = false, confirmingIdentity = true;
    el("ledger-name").disabled = el("create-ledger").disabled = true;
    try {
        const current = await http.account(signal);
        confirmingIdentity = false;
        signal.throwIfAborted();
        if (!http.sameId(current.authUserId, actor.authUserId)) {
            release(); location.replace("/records"); return;
        }
        const response = await http.send("/ledgers", { name: op.name }, { signal, key: op.key, beforeSend: () => { sent = true; } });
        if (response.status !== 201 && !(resend && response.status === 200)) throw await http.failure(response, true);
        const ledgers = list(await http.json(response));
        signal.throwIfAborted();
        if (response.status === 201) {
            const created = /^\/ledgers\/([^/?#]+)$/.exec(response.headers.get("Location") ?? "")?.[1];
            if (!http.isId(created) || !ledgers.some(row => http.sameId(row.ledgerId, created))) throw Error();
        }
        pending = null;
        location.replace("/records/ledgers");
    } catch (error) {
        if (signal.aborted) return;
        if (confirmingIdentity || error.status === 401 || error.status === 403) {
            verifying = true;
            el("resend").hidden = true;
            el("sign-in").hidden = error.status !== 401;
            notice(error.status === 401 ? "ログインが失効しました。同じアカウントでログインし直してください。" : "本人の状態を確認できません。再試行してください。");
            if (error.status !== 401) { retry = recover; el("retry").hidden = false; }
            return;
        }
        const unknown = pending || sent && error.outcomeUnknown !== false;
        if (unknown && ![404, 422].includes(error.status)) {
            pending = op;
            notice("家計簿の作成結果を確認できません。同じ内容で再試行してください。");
        } else {
            pending = null;
            notice(error.message || "家計簿を作成できませんでした。");
        }
        el("resend").hidden = !pending;
        el("ledger-name").disabled = el("create-ledger").disabled = !!pending;
    }
}
async function recover(signal, signIn = false) {
    try {
        if (signIn) await window.AuthPasskeys.signIn(signal);
        const current = await http.account(signal);
        signal.throwIfAborted();
        if (!http.sameId(current.authUserId, actor.authUserId)) {
            release();
            location.replace("/records");
            return;
        }
        verifying = false;
        el("sign-in").hidden = true;
        el("ledger-name").disabled = el("create-ledger").disabled = !!pending;
        el("resend").hidden = !pending;
        notice("本人を確認しました。内容を確認してから操作してください。");
    } catch (error) {
        if (signal.aborted) return;
        el("sign-in").hidden = error.status !== 401;
        if (error.status !== 401) { retry = recover; el("retry").hidden = false; }
        notice("本人確認が完了していません。");
    }
}
el("sign-in").addEventListener("click", () => { if (verifying) void run(s => recover(s, true)); });
el("month-form").addEventListener("submit", e => {
    e.preventDefault();
    if (!busy && opened && monthPattern.test(el("month").value))
        location.assign(recordsUrl(opened.ledgerId, el("month").value));
});
el("create-form").addEventListener("submit", e => { e.preventDefault(); if (!pending && !verifying) void run(s => create(s, false)); });
el("resend").addEventListener("click", () => { if (pending && !verifying) void run(s => create(s, true)); });
el("retry").addEventListener("click", () => { if (retry) void run(retry); });
const pageSignal = window.AuthPasskeys.pageLifetime(release, () => run(initialize));
void run(initialize);
})();
