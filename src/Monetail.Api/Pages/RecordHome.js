"use strict";
(() => {
const http = window.BusinessHttp;
const el = id => document.getElementById(id);
const monthPattern = /^(?!0000)\d{4}-(?:0[1-9]|1[0-2])$/;
let month, transfers, endNotice;
let busy = false, retry = null, actor, opened, pending, verifying = false;
const notice = text => { el("notice").textContent = text; };
const recordsUrl = (id, at, isTransfer = false) => "/records?" + new URLSearchParams({ ledgerId: id, month: at }) + (isTransfer ? "&view=transfers" : "");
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
    el("receipt-new").hidden = el("transfer-new").hidden = el("choose").hidden = true;
    el("ledger-name").value = "";
    el("resend").hidden = el("sign-in").hidden = el("retry").hidden = true;
    el("ledger-name").disabled = el("create-ledger").disabled = verifying = false;
    el("new-create").hidden = true;
    actor = opened = pending = retry = endNotice = null;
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
        if (error.accountChanged) {
            release();
            location.replace("/records/ledgers");
            return;
        }
        if (error.status === 401) { release(); location.replace("/auth/login"); return; }
        if (error.accountUnconfirmed) {
            release();
            retry = () => location.replace("/records/ledgers");
            el("retry").hidden = false;
            notice("本人を確認できません。再試行して家計簿を選び直してください。");
            return;
        }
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
    const response = await http.send(path, undefined, { signal, expectedAuthUserId: actor.authUserId });
    if (response.status !== 200) throw await http.failure(response);
    return http.json(response);
}
async function initialize(signal) {
    const params = new URLSearchParams(location.search);
    const selected = params.get("ledgerId");
    transfers = params.get("view") === "transfers";
    const wantsList = location.pathname === "/records/ledgers";
    const wantsCreate = location.pathname === "/records/ledgers/new";
    const now = new Date();
    month = params.get("month") ?? String(now.getFullYear()).padStart(4, "0") + "-" + String(now.getMonth() + 1).padStart(2, "0");
    opened = null;
    if (params.getAll("view").length > 1 || params.has("view") && !transfers ||
        !monthPattern.test(month) || params.getAll("month").length > 1 || params.getAll("ledgerId").length > 1 || selected !== null && !http.isId(selected)) {
        notice("家計簿・表示月・記録の種類を確認できません。");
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
        history.replaceState(null, "", recordsUrl(opened.ledgerId, month, transfers));
    } else {
        const current = ledger(await http.get("/ledgers/" + selected, signal));
        signal.throwIfAborted();
        if (!http.sameId(current.ledgerId, selected)) throw Error();
        opened = current;
    }
    el("heading").textContent = "記録ホーム";
    const kind = transfers ? "振替" : "レシート";
    el("ledger-title").textContent = opened.name + "の" + kind;
    el("list-caption").textContent = "この月の" + kind;
    el("receipt-list-link").href = recordsUrl(opened.ledgerId, month);
    el("transfer-list-link").href = recordsUrl(opened.ledgerId, month, true);
    el("receipt-list-link").ariaCurrent = transfers ? null : "page";
    el("transfer-list-link").ariaCurrent = transfers ? "page" : null;
    el("receipt-columns").hidden = transfers;
    el("transfer-columns").hidden = !transfers;
    el("month").value = month;
    el("choose").hidden = false;
    const canCreate = opened.role === "Admin" || opened.role === "Editor" && opened.myPersonId;
    el("receipt-new").hidden = transfers || !canCreate;
    el("transfer-new").hidden = !transfers || !canCreate;
    el("transfer-new").href = "/transfers/new?" + new URLSearchParams({ledgerId: opened.ledgerId, month});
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
            location.assign(recordsUrl(row.ledgerId, month, transfers));
        }));
        item.append(button);
        el("ledger-list").append(item);
    }
    notice("");
}
async function showMonth(signal) {
    el("rows").replaceChildren();
    el("rows-container").hidden = true;
    const kind = transfers ? "transfers" : "receipts";
    const ledgerPath = "/ledgers/" + opened.ledgerId;
    const data = await http.get(ledgerPath + "/" + kind + "?month=" + month, signal);
    signal.throwIfAborted();
    const rows = data?.[kind];
    if (!Array.isArray(rows) || data.nextCursor !== null) throw Error();
    let masters;
    if (transfers && rows.length) {
        const [people, methods] = await Promise.all(["/people", "/payment-methods"].map(path => http.get(ledgerPath + path, signal)));
        signal.throwIfAborted();
        masters = window.TransferFormFields.masters(opened, people, methods);
    }
    const nodes = document.createDocumentFragment();
    const ids = new Set();
    for (const row of rows) {
        const id = transfers ? row?.transferId : row?.receiptId;
        const values = transfers ? transferCells(row, masters) : receiptCells(row);
        if (!row.transactionAt.startsWith(month + "-") || ids.has(http.canonicalUuid(id))) throw Error();
        ids.add(http.canonicalUuid(id));
        const tr = document.createElement("tr");
        for (const [index, value] of values.entries()) {
            const td = document.createElement("td");
            if (index === (transfers ? 4 : 3)) td.className = "amount";
            if (index === 0) {
                const link = document.createElement("a");
                const params = {ledgerId: opened.ledgerId, [transfers ? "transferId" : "receiptId"]: id, month};
                link.href = "/" + kind + "/detail?" + new URLSearchParams(params);
                link.textContent = value;
                td.append(link);
            } else td.textContent = value ?? "";
            tr.append(td);
        }
        nodes.append(tr);
    }
    el("rows").replaceChildren(nodes);
    el("rows-container").hidden = !rows.length;
    notice(rows.length ? "" : (transfers ? "この月の振替はありません。" : "この月のレシートはありません。"));
}
function receiptCells(row) {
    if (!http.isId(row?.receiptId) || !http.isId(row.paymentMethodId) ||
        typeof row.transactionAt !== "string" || !/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}$/.test(row.transactionAt) ||
        typeof row.shopName !== "string" || !row.shopName.trim() || typeof row.isProvisional !== "boolean" ||
        !Number.isInteger(row.totalAmount) || row.totalAmount < -2147483648 || row.totalAmount > 2147483647 ||
        ![row.shopLocation, row.memo].every(v => v === null || typeof v === "string")) throw Error();
    return [row.transactionAt.replace("T", " "), row.shopName, row.shopLocation, row.totalAmount.toLocaleString("ja-JP") + "円",
        row.memo, row.isProvisional ? "仮登録" : ""];
}
function transferCells(row, masters) {
    const fields = window.TransferFormFields;
    if (!fields.validRow(row)) throw Error();
    const from = fields.methodLabel(masters, row.fromPaymentMethodId);
    const to = fields.methodLabel(masters, row.toPaymentMethodId);
    if (from === null || to === null) throw Error();
    return [row.transactionAt.replace("T", " "), row.name, from, to, row.amount.toLocaleString("ja-JP") + "円", row.memo];
}
async function create(signal, resend) {
    const name = window.AuthPasskeys.normalizeSavedText(el("ledger-name").value);
    if (!resend && (!name || name.length > 100)) { notice("家計簿名は1〜100文字で入力してください。"); return; }
    const op = pending ?? { key: crypto.randomUUID(), name };
    let sent = false;
    el("ledger-name").disabled = el("create-ledger").disabled = true;
    try {
        const response = await http.send("/ledgers", { name: op.name }, {
            signal, expectedAuthUserId: actor.authUserId, key: op.key, beforeSend: () => { sent = true; }
        });
        if (response.status !== 201 && !(resend && response.status === 200)) throw await http.failure(response, true);
        const ledgers = list(await http.json(response));
        signal.throwIfAborted();
        if (!ledgers.length) throw Error();
        if (response.status === 201) {
            const created = /^\/ledgers\/([^/?#]+)$/.exec(response.headers.get("Location") ?? "")?.[1];
            if (!http.isId(created) || !ledgers.some(row => http.sameId(row.ledgerId, created))) throw Error();
        }
        pending = null;
        location.replace("/records/ledgers");
    } catch (error) {
        if (signal.aborted) return;
        if (error.accountChanged) {
            release();
            location.replace("/records");
            return;
        }
        if (error.accountUnconfirmed || error.status === 401 || error.status === 403) {
            pauseCreate(error);
            return;
        }
        const notMember = error.status === 404 && error.code === "not_found";
        if (sent && (resend && notMember || error.status === 422 && error.code === "request_conflict")) {
            // 再送の拒否は元の作成の成否を確定しない。元の画面を新規送信に戻さない。
            pending = null;
            el("resend").hidden = true;
            endNotice = resend
                ? "元の家計簿作成の結果は不明です。" + (notMember ? "現在の参加を確認できないため、再試行を終了しました。" : "この要求の再試行を終了しました。")
                : "作成要求の内容が一致しません。この要求を終了しました。";
            await readAfterEnd(signal);
            return;
        }
        if (pending || sent && (error.outcomeUnknown !== false || notMember)) {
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
async function readAfterEnd(signal) {
    notice(endNotice);
    try {
        const rows = list(await http.get("/ledgers", signal));
        signal.throwIfAborted();
        el("choose").hidden = !rows.length;
        el("new-create").hidden = !!rows.length;
    } catch (error) {
        if (!signal.aborted) pauseCreate(error);
    }
}
function pauseCreate(error) {
    verifying = true;
    el("resend").hidden = true;
    el("sign-in").hidden = error.status !== 401;
    notice((endNotice ? endNotice + " " : "") + (error.status === 401
        ? "ログインが失効しました。同じアカウントでログインし直してください。"
        : "本人または所属を確認できません。再試行してください。"));
    if (error.status !== 401) {
        retry = recover;
        el("retry").hidden = false;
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
        if (endNotice) return readAfterEnd(signal);
        el("ledger-name").disabled = el("create-ledger").disabled = !!pending;
        el("resend").hidden = !pending;
        notice("本人を確認しました。内容を確認してから操作してください。");
    } catch (error) {
        if (signal.aborted) return;
        el("sign-in").hidden = error.status !== 401;
        if (error.status !== 401) { retry = recover; el("retry").hidden = false; }
        notice((endNotice ? endNotice + " " : "") + "本人確認が完了していません。");
    }
}
el("sign-in").addEventListener("click", () => { if (verifying) void run(s => recover(s, true)); });
el("month-form").addEventListener("submit", e => {
    e.preventDefault();
    if (!busy && opened && monthPattern.test(el("month").value))
        location.assign(recordsUrl(opened.ledgerId, el("month").value, transfers));
});
el("create-form").addEventListener("submit", e => { e.preventDefault(); if (!pending && !verifying && !endNotice) void run(s => create(s, false)); });
el("resend").addEventListener("click", () => { if (pending && !verifying) void run(s => create(s, true)); });
el("retry").addEventListener("click", () => { if (retry) void run(retry); });
const pageSignal = window.AuthPasskeys.pageLifetime(release, () => run(initialize));
void run(initialize);
})();
