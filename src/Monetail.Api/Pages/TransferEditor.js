"use strict";
(() => {
const http = window.BusinessHttp;
const model = window.TransferFormFields;
const id = name => document.getElementById(name);
const form = id("transferForm");
const params = new URLSearchParams(location.search);
const existing = location.pathname === "/transfers/detail";
const ledgerId = params.get("ledgerId"), transferId = params.get("transferId"), returnMonth = params.get("month");
const ledgerPath = "/ledgers/" + encodeURIComponent(ledgerId ?? "");
const collection = ledgerPath + "/transfers";
const target = existing ? collection + "/" + encodeURIComponent(transferId ?? "") : collection;
const monthUrl = month => "/records?" + new URLSearchParams({ ledgerId, ...(month && { month }), view: "transfers" });
const fields = model.buildFields(changed);
let mode = existing ? "view" : "new", ready = false, busy = false, ended = false, composing = false;
let owner, saved, masters, inFlight, unknown, masterIssue, rejected = false, discard = false, missing = false;
let stoppedMessage, dirty = false;
const editing = () => mode === "edit" || mode === "new";
const writable = () => !!(saved && masters && model.canWrite(masters, saved));
const say = text => { id("message").textContent = text; };
function warn(event) { event.preventDefault(); event.returnValue = true; }
function protect(value) {
    if (dirty === value) return;
    dirty = value;
    if (value) window.addEventListener("beforeunload", warn);
    else window.removeEventListener("beforeunload", warn);
}
function closeDialog() {
    for (const dialog of [id("deleteDialog"), id("duplicateDialog")]) {
        dialog.returnValue = "cancel";
        if (dialog.open) dialog.close("cancel");
    }
}
function render() {
    const canEdit = ready && editing() && !busy && !unknown;
    id("entry").disabled = !canEdit;
    const input = canEdit && !composing ? fields.snapshot() : null;
    id("checkFields").hidden = !canEdit || !!input;
    id("saveTransfer").hidden = !editing();
    id("saveTransfer").disabled = !input || !model.canWrite(masters, input) || rejected;
    const canAct = ready && !unknown && (mode === "view" || mode === "edit") && writable();
    id("editTransfer").hidden = !canAct || mode !== "view";
    id("duplicateTransfer").hidden = !canAct || mode !== "edit";
    id("duplicateTransfer").disabled = id("saveTransfer").disabled;
    id("deleteTransfer").hidden = !canAct;
    id("editTransfer").disabled = id("deleteTransfer").disabled = busy;
    id("reloadConflict").hidden = !ready || mode !== "stale" || !!unknown;
    id("reloadConflict").disabled = busy;
    id("retrySave").hidden = !unknown || !ready;
    id("retrySave").disabled = busy;
}
function changed() {
    if (!ready || busy || !editing() || unknown) return;
    protect(fields.modified());
    if (rejected) {
        rejected = false;
        fields.clearErrors();
        say("入力内容を確認してください。");
    }
    render();
}
function end(message) {
    ended = true; ready = false;
    unknown = inFlight = saved = masters = masterIssue = null;
    protect(false);
    closeDialog(); fields.clear();
    form.hidden = true;
    id("reload").hidden = id("login").hidden = true;
    say(message); render();
}
function pause(error) {
    ready = false;
    closeDialog(); form.hidden = true;
    id("login").hidden = error.status !== 401;
    id("reload").hidden = error.status === 401;
    say(error.status === 401 ? "ログインが失効しました。同じアカウントでログインし直してください。" :
        "本人・家計簿・振替・マスタを確認できません。入力は保持しています。再確認してください。");
    render();
}
function stop(message) { mode = "stopped"; stoppedMessage = message; }
const signal = window.AuthPasskeys.pageLifetime(() => {
    if (inFlight?.sent) { unknown = inFlight; protect(true); }
    inFlight = null; ready = busy = composing = false;
    closeDialog(); form.hidden = true; render();
}, () => start());

async function membership(life) {
    try {
        const row = await http.get(ledgerPath, life);
        if (!http.sameId(row.ledgerId, ledgerId) || !["Admin","Editor","Viewer"].includes(row.role) ||
            !(row.myPersonId === null || http.isId(row.myPersonId))) throw Error();
        return row;
    } catch (error) {
        if (error.code !== "not_found" || error.status !== 404) throw error;
        if (!life.aborted) end("家計簿に参加していないため、以前の入力を破棄しました。");
        return null;
    }
}
async function start(signIn = false, notice = "", confirmedLedger = null) {
    if (ended || busy) return;
    const life = signal();
    if (life.aborted) return;
    if (params.getAll("ledgerId").length !== 1 || !http.isId(ledgerId) ||
        params.getAll("transferId").length !== (existing ? 1 : 0) || existing && !http.isId(transferId) ||
        params.getAll("month").length > 1 || returnMonth !== null && !/^(?!0000)\d{4}-(0[1-9]|1[0-2])$/.test(returnMonth)) {
        end("対象を特定できません。記録ホームから開き直してください。"); return;
    }
    id("back").href = monthUrl(returnMonth);
    ready = false; busy = true;
    form.hidden = true; id("reload").hidden = id("login").hidden = true; render();
    try {
        if (signIn) await window.AuthPasskeys.signIn(life);
        if (!confirmedLedger) {
            const account = await http.account(life);
            if (life.aborted) return;
            if (owner && owner !== account.authUserId) {
                end("ログイン中のアカウントが変わったため、以前の入力を破棄しました。"); return;
            }
            owner = account.authUserId;
        }
        const ledger = confirmedLedger || await membership(life);
        if (!ledger || life.aborted) return;
        if (unknown) {
            // 成功済みかもしれない同一要求は、対象・支払方法や本人対応の現在値で拒まない。
            if (ledger.role === "Viewer") {
                unknown = null;
                stop("元の操作の結果は不明です。現在の権限では再送できません。");
            }
            notice = stoppedMessage || "操作結果は不明です。元の要求だけを再送できます。" + (notice ? " " + notice : "");
        } else if (mode === "stopped") {
            notice = stoppedMessage;
        } else if (!existing && (ledger.role === "Viewer" || ledger.role === "Editor" && !ledger.myPersonId)) {
            end("登録権限がないため、この操作を終了しました。"); return;
        } else {
            let detail;
            if (existing && !missing && (!saved || mode === "view" || discard)) {
                try { detail = model.detail(await http.get(target, life), transferId); }
                catch (error) {
                    if (life.aborted) return;
                    if (error.code !== "not_found" || error.status !== 404) throw error;
                    missing = true;
                    if (!await membership(life) || life.aborted) return;
                }
            }
            if (life.aborted) return;
            if (missing) {
                if (discard) {
                    const url = monthUrl(returnMonth || saved?.transactionAt.slice(0, 7));
                    end("対象の振替がなくなりました。一覧に戻ります。"); location.replace(url); return;
                }
                if (!saved) { end("対象の振替が見つかりません。一覧に戻ってください。"); return; }
                stop("対象の振替がなくなりました。一覧に戻ってください。");
            } else {
                const [people, payments] = await Promise.all(["people", "payment-methods"].map(p => http.get(ledgerPath + "/" + p, life)));
                if (life.aborted) return;
                masters = model.masters(ledger, people, payments);
                if (detail) {
                    if (![detail.fromPaymentMethodId, detail.toPaymentMethodId].every(methodId =>
                        masters.methods.some(method => http.sameId(method.paymentMethodId, methodId))))
                        throw new Error("振替の支払方法を確認できません。");
                    saved = detail; mode = "view"; discard = false; rejected = false;
                    fields.load(masters, detail); protect(false);
                } else {
                    const lost = ["fromPaymentMethodId","toPaymentMethodId"].some(key => {
                        const method = masters.methods.find(m => http.sameId(m.paymentMethodId, id(key).value));
                        return method && !http.sameId(method.ownerPersonId, ledger.myPersonId);
                    });
                    if (editing() && ledger.role !== "Admin" && (ledger.role !== "Editor" || !ledger.myPersonId ||
                        saved && !writable() || lost)) stop("編集権限がなくなりました。この入力では登録・更新・削除できません。");
                    fields.load(masters);
                }
                if (masterIssue && mode !== "stopped") {
                    rejected = true;
                    notice = "参照マスタが変更されました。該当項目を確認・修正してください。 " +
                        fields.showErrors({ errors: { [masterIssue.field]: [masterIssue.detail] } });
                }
                masterIssue = null;
            }
        }
        ready = true; form.hidden = false;
        id("back").href = monthUrl(returnMonth || saved?.transactionAt.slice(0,7));
        say(stoppedMessage || notice || (mode === "stale" ? "他の利用者が変更しました。入力を破棄して読み直してください。" :
            mode === "view" ? writable() ? "保存済みの内容です。" : "閲覧のみ可能です。" : "入力内容を確認してください。"));
    } catch (error) {
        if (!life.aborted) pause(error);
    } finally {
        if (!life.aborted) { busy = false; render(); }
    }
}
function validLocation(response) {
    const raw = response.headers.get("Location");
    if (!raw || raw.includes(",") || /[\s\\?#]/.test(raw)) return false;
    const url = new URL(raw, location.origin), parts = url.pathname.split("/");
    return url.origin === location.origin && !url.username && !url.password && parts.length === 5 &&
        parts[1] === "ledgers" && http.sameId(parts[2], ledgerId) && parts[3] === "transfers" && http.isId(parts[4]) &&
        (!existing || !http.sameId(parts[4], transferId));
}
async function save(action = "save") {
    const retry = action === "retry";
    const remove = action === "delete";
    const duplicate = action === "duplicate";
    if (!ready || busy || composing || mode === "stopped" || mode === "stale" || retry !== !!unknown) return;
    const button = id(remove ? "deleteTransfer" : duplicate ? "duplicateTransfer" : "saveTransfer");
    if (!retry && (button.hidden || button.disabled)) return;
    const method = retry ? unknown.method : remove ? "DELETE" : duplicate || !existing ? "POST" : "PUT";
    const input = retry ? unknown.body : remove ? undefined : fields.snapshot();
    if (!retry && !remove && (!input || !model.canWrite(masters,input))) return;
    const packet = retry ? unknown : {
        method, path: remove ? target + "?revision=" + encodeURIComponent(saved.revision) : method === "POST" ? collection : target,
        body: method === "PUT" ? { ...input, revision: saved.revision } : input,
        month: remove ? returnMonth || saved.transactionAt.slice(0,7) : input.transactionAt.slice(0,7),
        key: crypto.randomUUID(), sent: false
    };
    const life = signal();
    inFlight = packet; busy = true; render();
    say(retry ? "同じ内容で確認しています…" : "送信しています…");
    try {
        const res = await http.send(packet.path, packet.body, {
            method, signal: life, expectedAuthUserId: owner, key: packet.key, beforeSend: () => { packet.sent = true; }
        });
        if (res.status !== (method === "POST" ? 201 : 204)) throw await http.transferFailure(res, method);
        if (method === "POST" && !validLocation(res) || (await res.arrayBuffer()).byteLength) throw Error();
        if (life.aborted) return;
        end(method === "DELETE" ? "削除しました。" : "保存しました。");
        location.replace(monthUrl(packet.month));
    } catch (error) {
        if (life.aborted) return;
        if (error.accountChanged) { end("アカウントが変わったため、以前の入力を破棄しました。"); return; }
        if (error.accountUnconfirmed) { pause(error); return; }
        if (error.outcomeUnknown === false) inFlight = null;
        if (packet.sent && error.outcomeUnknown !== false && !error.status) {
            unknown = packet; protect(true);
        }
        const prior = retry ? "元の操作の結果は不明です。" : "";
        if (error.code === "master_changed") {
            if (retry) say(prior + "再送が拒否されました。元の要求を保持しています。");
            else {
                masterIssue = error; busy = false;
                await start(false, "", masters.ledger);
            }
        } else if (error.code === "revision_conflict") {
            unknown = null; mode = "stale";
            say(prior + "他の利用者が変更しました。入力を破棄して最新の内容を読み直してください。");
        } else if (error.code === "request_conflict" || retry && error.code === "not_found") {
            unknown = null; stop(prior + "同じ要求の再送を終了しました。振替一覧で確認してください。");
            if (error.code === "not_found") { busy = false; await start(); }
            else say(stoppedMessage);
        } else if (error.status === 401) pause(error);
        else if ([401,403,404].includes(error.responseStatus ?? error.status)) {
            if (method !== "POST" && error.code === "not_found") missing = true;
            busy = false; await start(false, prior + error.message);
        } else if (unknown) say("操作結果が不明です。入力を変更せず、同じ内容で再送してください。");
        else if (error.code === "invalid_input" || error.status === 413 || error.status === 415) {
            rejected = true; say(error.message + " " + fields.showErrors(error));
        } else say(error.message || "送信できませんでした。");
    } finally {
        if (!life.aborted) { inFlight = null; busy = false; render(); }
    }
}
if (existing) {
    document.title = "振替詳細 | Monetail"; id("transferTitle").textContent = "振替詳細";
    id("saveTransfer").textContent = "更新";
}
id("editTransfer").addEventListener("click", () => {
    if (id("editTransfer").hidden || !ready || busy) return;
    mode = "edit"; render(); id("transactionAt").focus();
});
id("duplicateTransfer").addEventListener("click", () => {
    const button = id("duplicateTransfer");
    if (!ready || busy || button.hidden || button.disabled) return;
    const input = fields.snapshot();
    if (!input || !writable() || !model.canWrite(masters, input)) return;
    id("duplicateSummary").textContent = input.transactionAt.replace("T", " ") + "　" + input.name + "　" +
        input.amount.toLocaleString("ja-JP") + "円を別の振替として登録します。";
    const dialog = id("duplicateDialog");
    dialog.returnValue = "cancel";
    dialog.showModal();
});
id("duplicateDialog").addEventListener("close", () => {
    if (id("duplicateDialog").returnValue === "duplicate") void save("duplicate");
});
id("deleteTransfer").addEventListener("click", () => {
    if (id("deleteTransfer").hidden || !ready || busy) return;
    id("deleteSummary").textContent = saved.transactionAt.replace("T"," ") + "　" + saved.name + " を削除します。編集中の変更は保存されません。";
    id("deleteDialog").returnValue = "cancel"; id("deleteDialog").showModal();
});
id("deleteDialog").addEventListener("close", () => {
    if (id("deleteDialog").returnValue === "delete") void save("delete");
});
id("reloadConflict").addEventListener("click", () => {
    if (id("reloadConflict").hidden || !ready || busy) return;
    discard = true; return start();
});
form.addEventListener("submit", e => { e.preventDefault(); void save(); });
form.addEventListener("compositionstart", () => { composing = true; render(); });
form.addEventListener("compositionend", () => { composing = false; changed(); });
id("checkFields").addEventListener("click", () => form.reportValidity());
id("retrySave").addEventListener("click", () => save("retry"));
id("reload").addEventListener("click", () => start());
id("login").addEventListener("click", () => start(true));
void start();
})();
