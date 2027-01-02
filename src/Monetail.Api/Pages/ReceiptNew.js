"use strict";
(() => {
const http = window.BusinessHttp;
const id = key => document.getElementById(key);
const form = id("receiptForm");
const params = new URLSearchParams(location.search);
const ledgerId = params.get("ledgerId");
const existing = location.pathname === "/receipts/detail";
const receiptId = existing ? params.get("receiptId") : null;
const returnMonth = existing ? params.get("month") : null;
const ledgerPath = "/ledgers/" + encodeURIComponent(ledgerId ?? "");
const path = ledgerPath + "/receipts";
const target = existing ? path + "/" + encodeURIComponent(receiptId ?? "") : path;
const monthUrl = month => "/records?" + new URLSearchParams(month ? { ledgerId, month } : { ledgerId });
let saved, editing = !existing, writable = false, stale = false, discardRequested = false, missing = false, stopped;
const fields = window.ReceiptFormFields.buildFields(changed);
let masterCache, masterIssue;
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
    masterCache = null;
    ready = false;
    busy = false;
    composing = false;
    stopPreview();
    if (attempted?.sent) unknown = attempted;
    attempted = null;
    closeConfirmation();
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
function closeConfirmation() {
    if (!existing) return;
    for (const dialog of [id("deleteDialog"), id("duplicateDialog")]) {
        dialog.returnValue = "cancel";
        if (dialog.open) dialog.close("cancel");
    }
}
function lock() {
    const editable = ready && editing && !busy && !unknown && !conflict && !stale && !stopped;
    id("checkFields").hidden = !editable || !!draft;
    id("entry").disabled = !editable;
    if (existing) {
        id("saveReceipt").hidden = !editing || !!stopped;
        id("previewLabel").hidden = !editing;
        id("editReceipt").hidden = !ready || editing || !writable || !!stopped || !!unknown || stale || conflict;
        id("editReceipt").disabled = busy;
        id("deleteReceipt").hidden = !ready || !writable || !!stopped || !!unknown || stale || conflict;
        id("deleteReceipt").disabled = busy;
        id("reloadConflict").hidden = !stale || !!stopped || !ready;
        id("reloadConflict").disabled = busy;
    }
    id("saveReceipt").disabled = !editable || !draft || rejected || composing;
    if (existing) {
        id("duplicateReceipt").hidden = !editing || !writable || !!stopped || !!unknown || stale || conflict;
        id("duplicateReceipt").disabled = id("saveReceipt").disabled;
    }
    id("retrySave").hidden = !unknown || !ready || conflict;
    id("retrySave").disabled = busy;
}
function end(text) {
    closeConfirmation();
    if (existing) {
        saved = masterCache = masterIssue = null;
        id("storedTotal").textContent = "";
        id("storedTotal").hidden = true;
    }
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
    closeConfirmation();
    stopPreview();
    if (error?.status === 401 || error?.accountUnconfirmed) masterCache = null;
    ready = false;
    lock();
    form.hidden = true;
    id("login").hidden = error?.status !== 401;
    id("reload").hidden = error?.status === 401;
    status(error?.status === 401 ? "ログインが失効しました。同じアカウントでログインし直してください。" :
        "本人・家計簿・マスタを確認できません。入力は保持しています。再確認してください。");
}

function stopForSender(error) {
    if (error.accountChanged) end("ログイン中のアカウントが変わったため、以前の入力を破棄しました。");
    else if (error.accountUnconfirmed) pause(error);
    else return false;
    return true;
}

async function readMembership(life) {
    const ledger = await http.get(ledgerPath, life);
    if (!http.sameId(ledger.ledgerId, ledgerId) || !["Admin", "Editor", "Viewer"].includes(ledger.role) ||
        !(ledger.myPersonId === null || http.isId(ledger.myPersonId))) throw new Error();
    return ledger;
}
const masterPaths = {
    people: ledgerPath + "/people", payments: ledgerPath + "/payment-methods",
    categories: ledgerPath + "/categories", rates: "/tax-rates"
};
function affectedMasters(field) {
    if (field === "paymentMethodId") return ["payments", "people"];
    if (field.endsWith(".taxRate")) return ["rates"];
    if (field.includes(".personIds[")) return ["people"];
    return ["categories"]; // 正規のcategoryIdまたはexpenseType。
}
async function start(signIn = false, rejection = "", confirmedLedger = null) {
    if (ended || busy) return;
    const life = signal();
    if (life.aborted) return;
    if (!http.isId(ledgerId) || params.getAll("ledgerId").length !== 1 ||
        existing && (!http.isId(receiptId) || params.getAll("receiptId").length !== 1 || params.getAll("month").length > 1 ||
            returnMonth !== null && !/^(?!0000)\d{4}-(0[1-9]|1[0-2])$/.test(returnMonth))) {
        end("家計簿を特定できません。記録一覧から開き直してください。");
        return;
    }
    id("back").href = monthUrl(returnMonth);
    busy = true;
    ready = false;
    form.hidden = true;
    id("reload").hidden = id("login").hidden = true;
    stopPreview();
    lock();
    let refreshedIssue;
    try {
        if (signIn) await window.AuthPasskeys.signIn(life);
        if (!confirmedLedger) {
            const account = await http.account(life);
            if (life.aborted) return;
            if (owner && owner !== account.authUserId) {
                end("ログイン中のアカウントが変わったため、以前の入力を破棄しました。");
                return;
            }
            owner = account.authUserId;
        }
        const membership = async () => {
            try { return await readMembership(life); }
            catch (error) {
                if (!life.aborted && error.status === 404 && error.code === "not_found") {
                    end("家計簿に参加していないため、この操作を終了しました。");
                    return null;
                }
                throw error;
            }
        };
        const ledger = confirmedLedger || await membership();
        if (!ledger || life.aborted) return;
        if (existing && unknown) {
            // 成功済みの同一要求は対象や支払方法の現在の存在に依存しない。
            if (ledger.role === "Viewer") {
                stopped = "元の操作の結果は不明です。現在の権限では再送できません。";
                unknown = null;
            }
            ready = true;
            form.hidden = false;
            status(stopped || rejection || "保存結果を確認できませんでした。元の要求だけを再送できます。");
            return;
        }
        if (!existing && (ledger.role === "Viewer" || ledger.role === "Editor" && ledger.myPersonId === null)) {
            end("この家計簿に登録する権限がないため、入力を終了しました。");
            return;
        }
        let detail;
        if (existing && !stopped && !missing && (!saved || !editing && !stale || discardRequested)) {
            try { detail = window.ReceiptFormFields.detail(await http.get(target, life), receiptId); }
            catch (error) {
                if (life.aborted) return;
                if (error.status !== 404 || error.code !== "not_found") throw error;
                missing = true;
                if (!await membership() || life.aborted) return;
            }
        }
        if (life.aborted) return;
        if (existing && missing) {
            if (discardRequested) {
                protectDraft(false);
                ended = true;
                fields.clear();
                location.replace(monthUrl(returnMonth || saved?.transactionAt.slice(0, 7)));
            } else if (saved) {
                stopped ??= "レシートが削除されたか、アクセスできなくなりました。一覧に戻ってください。";
                ready = true;
                form.hidden = false;
                status(stopped);
            } else end("レシートが削除されたか、アクセスできなくなりました。一覧に戻ってください。");
            return;
        }
        const needed = masterCache && masterIssue ? affectedMasters(masterIssue.field) : Object.keys(masterPaths);
        const raw = { ...masterCache?.raw };
        await Promise.all(needed.map(async key => { raw[key] = await http.get(masterPaths[key], life); }));
        if (life.aborted) return;
        const data = window.ReceiptFormFields.masters(ledger, raw.people, raw.payments, raw.categories, raw.rates);
        if (existing) masterCache = { ledger, raw };
        const methodFor = paymentId => data.methods.find(m => http.sameId(m.paymentMethodId, paymentId));
        const mayWrite = method => !!method && (ledger.role === "Admin" ||
            ledger.role === "Editor" && http.sameId(method.ownerPersonId, ledger.myPersonId));
        if (existing) {
            const original = detail || saved;
            const previous = methodFor(original.paymentMethodId);
            if (!previous && ledger.role !== "Viewer") throw new Error();
            writable = mayWrite(previous);
            if (detail) {
                // 明示再読込は旧編集の再開ではなく、取得できた最新の詳細を開き直す。
                saved = detail;
                editing = false;
                stale = discardRequested = false;
                protectDraft(false);
            } else if (editing) {
                // 旧入力を保持する場合だけ、変更前・選択中の支払方法の権限を再確認する。
                const selected = methodFor(id("paymentMethodId").value);
                if (!writable || selected && !mayWrite(selected))
                    stopped = "編集権限がなくなったため、保存・削除できません。一覧に戻ってください。";
            }
            fields.load(data, detail || undefined);
            refreshedIssue = stopped ? null : masterIssue;
            masterIssue = null;
            ready = true;
            form.hidden = false;
            id("back").href = monthUrl(returnMonth || saved.transactionAt.slice(0, 7));
            id("storedTotal").textContent = "保存済みの会計合計：" + window.ReceiptFormFields.amount(saved.totalAmount);
            id("storedTotal").hidden = false;
            status(stopped || (stale ? "他の利用者が変更しました。入力を破棄して最新の内容を読み直してください。" :
                rejection || (editing ? "変更を入力してください。" : writable ? "保存済みの内容です。" : "閲覧のみ可能です。")));
            return;
        }
        const selected = unknown?.body?.paymentMethodId || id("paymentMethodId").value;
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
            if (refreshedIssue) {
                rejected = true;
                const info = fields.showErrors({ errors: { [refreshedIssue.field]: [refreshedIssue.detail] } });
                status("参照マスタが変更されました。該当項目を確認・修正してください。" + info);
                lock();
            }
        }
    }
}
function changed(schedule = true) {
    if (!ready || !editing || busy || unknown || conflict || stale || stopped) return;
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
// 新規作成と保存前計算は現在の入力だけを送り、既存の科目・明細IDを送らない。
function createBody(input) {
    if (!existing) return input;
    return { ...input, groups: input.groups.map(({ groupId, details, ...group }) => ({
        ...group, details: details.map(({ detailId, ...detail }) => detail)
    })) };
}
async function calculate(input, run) {
    if (!ready || busy || !input || run !== generation) return;
    const controller = new AbortController();
    preview = controller;
    const active = AbortSignal.any([signal(), controller.signal]);
    id("retryPreview").hidden = true;
    id("previewTotal").textContent = "計算中…";
    try {
        const response = await http.send(path + "/preview", createBody(input), { signal: active, expectedAuthUserId: owner });
        if (response.status !== 200) throw await http.failure(response);
        const result = await http.json(response);
        if (!Number.isInteger(result.totalAmount) || result.totalAmount < -2147483648 || result.totalAmount > 2147483647)
            throw new Error("計算結果を確認できません。");
        if (!active.aborted && run === generation) {
            id("previewTotal").textContent = window.ReceiptFormFields.amount(result.totalAmount);
            status(existing ? "現在の入力の合計を確認しました。" : "合計を確認しました。登録する場合は［登録］を押してください。");
        }
    } catch (error) {
        if (active.aborted || run !== generation || stopForSender(error)) return;
        if (error.status === 401) { pause(error); return; }
        if (needsAccessCheck(error)) { await start(); return; }
        rejected = inputRejection(error);
        id("previewTotal").textContent = rejected ? "計算できません。" + fields.showErrors(error) :
            existing ? "合計未確認。再計算するか、そのまま更新できます。" : "合計未確認。再計算するか、そのまま登録できます。";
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
        parts[1] === "ledgers" && http.sameId(parts[2], ledgerId) && parts[3] === "receipts" && http.isId(parts[4]) &&
        (!existing || !http.sameId(parts[4], receiptId));
}
async function save(retry, action = existing ? "PUT" : "POST") {
    if (busy || !ready || composing || conflict || stale || stopped || retry !== !!unknown) return;
    const method = retry ? unknown.method : action;
    const remove = method === "DELETE";
    const create = method === "POST";
    if (!retry) {
        if (remove && (!existing || !writable || id("deleteReceipt").hidden)) return;
        if (!remove && id("saveReceipt").disabled) return;
        if (create && existing && (id("duplicateReceipt").hidden || id("duplicateReceipt").disabled)) return;
    }
    const input = retry ? unknown.body : remove ? undefined : fields.snapshot();
    if (method !== "DELETE" && !input) return;
    const life = signal();
    let invalid;
    const packet = retry ? unknown : {
        method, path: create ? path : remove ? target + "?revision=" + encodeURIComponent(saved.revision) : target,
        body: create ? createBody(input) : remove ? undefined : { ...input, revision: saved.revision },
        month: remove ? returnMonth || saved.transactionAt.slice(0, 7) : input.transactionAt.slice(0, 7),
        key: crypto.randomUUID(), sent: false
    };
    attempted = packet;
    busy = true;
    stopPreview();
    lock();
    status(retry ? "同じ内容で確認しています…" : remove ? "削除しています…" : create ? "登録しています…" : "更新しています…");
    try {
        const response = await http.send(packet.path, packet.body, {
            method, signal: life, expectedAuthUserId: owner, key: packet.key, beforeSend: () => { packet.sent = true; }
        });
        if (response.status !== (create ? 201 : 204))
            throw await http.failure(response, true, !create, method === "PUT" ? packet.body.groups : null);
        if ((create && !validLocation(response)) || (await response.arrayBuffer()).byteLength !== 0) throw new Error();
        if (life.aborted) return;
        attempted = unknown = null;
        ready = false;
        ended = true;
        protectDraft(false);
        fields.clear();
        lock();
        status(method === "DELETE" ? "削除しました。一覧へ戻ります。" : "保存しました。保存月の一覧へ移動します。");
        location.replace(monthUrl(packet.month));
    } catch (error) {
        if (life.aborted || stopForSender(error)) return;
        // 確定応答を受理したPUT等は、後続GET中に離脱しても送信中には戻さない。
        // 以前の送信結果が不明だった場合の固定要求は、別のunknownに残る。
        if (error.outcomeUnknown === false) attempted = null;
        if (packet.sent && error.outcomeUnknown !== false && !error.status) {
            unknown = packet;
            protectDraft(true);
        }
        if (method === "PUT" && error.code === "master_changed") {
            if (retry) {
                status("元の更新結果は不明です。再送はマスタ変更のため拒否されました。元の要求を保持しています。");
            } else {
                masterIssue = error;
                busy = false;
                // 直前の本人照合済みPUTで確定した拒否。対象マスタだけを読み、入力・保存済み版は置き換えない。
                await start(false, "", masterCache?.ledger);
            }
        } else if (existing && error.code === "revision_conflict") {
            stale = true;
            unknown = null;
            status((retry ? "元の操作の結果は不明です。" : "") + "他の利用者が変更しました。入力を破棄して最新の内容を読み直してください。");
        } else if (existing && error.code === "request_conflict") {
            stopped = (retry ? "元の操作の結果は不明です。" : "") + "要求の内容が一致しないため、再送を終了しました。一覧に戻ってください。";
            unknown = null;
            status(stopped);
        } else if (error.code === "request_conflict") {
            conflict = true;
            status(unknown ? "元の登録の成否は不明です。要求の内容が一致しないため再送を終了します。一覧を確認してください。" :
                "保存要求の内容が一致しません。この登録を終了し、一覧からやり直してください。");
        } else if (error.status === 401) pause(error);
        else if (needsAccessCheck(error)) {
            if (!create && error.code === "not_found") {
                missing = true;
                if (retry) {
                    unknown = null;
                    stopped = "元の操作の結果は不明です。対象を確認できません。一覧に戻ってください。";
                }
            }
            busy = false;
            await start(false, error.message);
        } else {
            rejected = inputRejection(error);
            if (rejected && !unknown) invalid = error;
            status(unknown ? "操作結果が不明です。入力を変更せず、同じ内容で再送してください。" : describe(error));
        }
    } finally {
        if (!life.aborted) {
            attempted = null;
            busy = false;
            lock();
            if (ready && !unknown && !conflict && !stale && !stopped) {
                const denied = rejected;
                changed(false);
                rejected = denied;
                if (invalid) status((create ? "登録" : "更新") + "できません。" + fields.showErrors(invalid));
                lock();
            }
        }
    }
}
if (existing) {
    document.title = "レシート詳細 | Monetail";
    id("receiptTitle").textContent = "レシート詳細";
    id("saveReceipt").textContent = "更新";
    id("editReceipt").addEventListener("click", () => {
        if (!ready || busy || editing || !writable || unknown || stale || stopped || conflict) return;
        editing = true;
        lock();
        changed(false);
        status("内容を変更して［更新］を押してください。");
        id("transactionAt").focus();
    });
    id("reloadConflict").addEventListener("click", () => {
        if (!ready || busy || !stale || stopped) return;
        discardRequested = true;
        return start();
    });
    const duplicate = id("duplicateDialog");
    id("duplicateReceipt").addEventListener("click", () => {
        if (id("duplicateReceipt").hidden || id("duplicateReceipt").disabled) return;
        const input = fields.snapshot();
        if (!input) return;
        id("duplicateSummary").textContent = input.transactionAt.replace("T", " ") + "　" + input.shopName +
            " の現在の入力内容を別のレシートとして登録します。元のレシートは変更しません。";
        duplicate.returnValue = "cancel";
        duplicate.showModal();
    });
    duplicate.addEventListener("close", () => {
        if (duplicate.returnValue === "duplicate") void save(false, "POST");
    });
    const dialog = id("deleteDialog");
    id("deleteReceipt").addEventListener("click", () => {
        if (!ready || busy || !writable || unknown || stale || stopped || conflict) return;
        id("deleteSummary").textContent = saved.transactionAt.replace("T", " ") + "　" + saved.shopName +
            "の保存済みレシートを削除します。編集中の変更は保存されません。";
        dialog.returnValue = "cancel";
        dialog.showModal();
    });
    dialog.addEventListener("close", () => {
        if (dialog.returnValue === "delete") void save(false, "DELETE");
    });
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
