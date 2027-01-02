"use strict";
(() => {
const http = window.BusinessHttp;
const key = value => http.isId(value) ? http.canonicalUuid(value) : null;
const dayValid = day => typeof day === "string" && /^(?!0000)\d{4}-\d{2}-\d{2}$/.test(day) &&
    !Number.isNaN(Date.parse(day + "T00:00:00Z")) && new Date(day + "T00:00:00Z").toISOString().slice(0, 10) === day;
const timestamp = value => typeof value === "string" && /^.{10}T(?:[01]\d|2[0-3]):[0-5]\d:[0-5]\d$/.test(value) && dayValid(value.slice(0, 10));
const validAmount = value => Number.isInteger(value) && value > 0 && value <= 2147483647;
const text = value => typeof value === "string" && value.length <= 100 && !/[\r\n\v\f\u0085\u2028\u2029]/.test(value);
const named = value => text(value) && !!window.AuthPasskeys.normalizeSavedText(value);
const active = (row, day) => !!day && (row.validFrom === null || row.validFrom <= day) && (row.validTo === null || day <= row.validTo);

function validRow(row) {
    return http.isId(row?.transferId) && timestamp(row.transactionAt) && named(row.name) &&
        http.isId(row.fromPaymentMethodId) && http.isId(row.toPaymentMethodId) &&
        !http.sameId(row.fromPaymentMethodId, row.toPaymentMethodId) && validAmount(row.amount) &&
        (row.memo === null || text(row.memo));
}

function detail(row, expectedId) {
    const revision = key(row?.revision);
    if (!validRow(row) || !http.sameId(row.transferId, expectedId) || revision?.[14] !== "4" || !/[89ab]/.test(revision[19]))
        throw new Error("振替詳細の応答を確認できません。");
    return row;
}

function masters(ledger, peopleResponse, paymentsResponse) {
    function index(rows, id) {
        const result = new Map();
        if (!Array.isArray(rows)) throw new Error("マスタの応答を確認できません。");
        for (const row of rows) {
            const k = key(row?.[id]);
            if (!k || result.has(k) || !named(row.name) || ![row.validFrom, row.validTo].every(v => v === null || dayValid(v)) ||
                row.validFrom && row.validTo && row.validFrom > row.validTo) throw new Error("マスタの応答を確認できません。");
            result.set(k, row);
        }
        return result;
    }
    const people = peopleResponse?.people;
    const methods = paymentsResponse?.paymentMethods;
    const byPerson = index(people, "personId");
    const byMethod = index(methods, "paymentMethodId");
    if (methods.some(m => !byPerson.has(key(m.ownerPersonId)))) throw new Error("支払方法の所有人物を確認できません。");
    return { ledger, people, methods, byPerson, byMethod };
}

function methodLabel(data, methodId) {
    const m = data.byMethod.get(key(methodId));
    if (!m) return null;
    return (http.sameId(data.ledger.myPersonId, m.ownerPersonId) ? "" : "（" + data.byPerson.get(key(m.ownerPersonId)).name + "）") + m.name;
}

function canWrite(data, row) {
    const { role, myPersonId } = data.ledger;
    return role === "Admin" || role === "Editor" && !!row &&
        [row.fromPaymentMethodId, row.toPaymentMethodId].every(id => http.sameId(data.byMethod.get(key(id))?.ownerPersonId, myPersonId));
}

function buildFields(changed) {
    const el = id => document.getElementById(id);
    const form = el("transferForm");
    const labels = { transactionAt: "取引日時", name: "振替名", fromPaymentMethodId: "振替元", toPaymentMethodId: "振替先", amount: "金額", memo: "メモ" };
    const pair = ["fromPaymentMethodId", "toPaymentMethodId"];
    let data, saved, baseline;
    const inputs = () => JSON.stringify(Object.keys(labels).map(k => el(k).validity.badInput ? null : el(k).value));
    function refresh() {
        const date = el("transactionAt").value.slice(0, 10);
        const day = dayValid(date) ? date : null;
        const { role, myPersonId } = data.ledger;
        const ownerOrder = new Map(data.people.map((p, i) => [key(p.personId), http.sameId(p.personId, myPersonId) ? -1 : i]));
        const choices = data.methods.filter(m => {
            const owner = data.byPerson.get(key(m.ownerPersonId));
            return (role === "Admin" || role === "Editor" && http.sameId(m.ownerPersonId, myPersonId)) && active(owner, day) && active(m, day);
        }).sort((a, b) => ownerOrder.get(key(a.ownerPersonId)) - ownerOrder.get(key(b.ownerPersonId)));
        for (const id of pair) {
            const select = el(id);
            const current = key(select.value);
            const prior = select.selectedOptions[0]?.textContent;
            const placeholder = new Option("選択してください", "");
            placeholder.disabled = true;
            select.replaceChildren(placeholder);
            for (const m of choices) select.add(new Option(methodLabel(data, m.paymentMethodId), key(m.paymentMethodId)));
            const absent = current && !choices.some(m => key(m.paymentMethodId) === current);
            if (absent) {
                // 失効した選択は消さず、別の値へ直した後は再選択できない。
                const readonly = saved && !canWrite(data, saved) && http.sameId(saved[id], current);
                const name = methodLabel(data, current) ?? prior?.replace(/（要再選択）$/, "") ?? current;
                const old = new Option(name + (readonly ? "" : "（要再選択）"), current);
                old.disabled = true;
                select.add(old);
            }
            select.value = current ?? "";
            select.setCustomValidity(absent ? "取引日と権限に合う支払方法を選び直してください。" : "");
        }
        const same = http.sameId(el(pair[0]).value, el(pair[1]).value);
        el("transferPairError").hidden = !same;
        if (same) el(pair[1]).setCustomValidity("振替元と振替先は異なる支払方法を選択してください。");
    }
    function clearErrors() {
        for (const node of form.querySelectorAll("[data-transfer-error]")) node.remove();
        for (const node of form.querySelectorAll("[aria-errormessage]")) {
            node.removeAttribute("aria-errormessage");
            node.removeAttribute("aria-invalid");
        }
    }
    function showErrors(error) {
        clearErrors();
        const summary = [];
        for (const [k, messages] of Object.entries(error.errors ?? {})) {
            const known = Object.hasOwn(labels, k);
            const message = (known ? labels[k] + "：" : "") + messages.join(" ");
            summary.push(message);
            if (!known) continue;
            const note = document.createElement("span");
            note.id = "transfer-error-" + k;
            note.dataset.transferError = "";
            note.textContent = message;
            el(k).setAttribute("aria-invalid", "true");
            el(k).setAttribute("aria-errormessage", note.id);
            el(k).after(note);
        }
        return summary.length ? summary.join("\n") : error.detail || "入力内容を修正してください。";
    }
    function snapshot() {
        if (!data || saved && !canWrite(data, saved)) return null;
        const normalize = window.AuthPasskeys.normalizeSavedText;
        const name = normalize(el("name").value);
        const memo = normalize(el("memo").value);
        el("name").setCustomValidity(!name || name.length > 100 ? "振替名は1〜100文字で入力してください。" : "");
        el("memo").setCustomValidity(memo.length > 100 ? "メモは100文字以内で入力してください。" : "");
        const time = el("transactionAt").value;
        const transactionAt = time.length === 16 ? time + ":00" : time;
        const amount = el("amount").valueAsNumber;
        const fromPaymentMethodId = el(pair[0]).value;
        const toPaymentMethodId = el(pair[1]).value;
        const row = { transactionAt, name, fromPaymentMethodId, toPaymentMethodId, amount, memo: memo || null };
        if (!form.checkValidity() || !name || name.length > 100 || memo.length > 100 || !validAmount(amount) || !timestamp(transactionAt) || !canWrite(data, row) ||
            !fromPaymentMethodId || !toPaymentMethodId || http.sameId(fromPaymentMethodId, toPaymentMethodId) ||
            pair.some(k => el(k).selectedOptions[0]?.disabled)) return null;
        return row;
    }
    form.addEventListener("input", e => {
        if (!data) return;
        if (e.target.id === "transactionAt" || pair.includes(e.target.id)) refresh();
        changed();
    });
    return {
        load(next, initial) {
            const first = !data;
            data = next;
            if (initial) {
                saved = initial;
                for (const k of ["name", "memo", "amount", "transactionAt"]) el(k).value = initial[k] ?? "";
                // select.value は候補が無ければ空になるため、復元する値を先に設置する。
                for (const k of pair) {
                    const value = key(initial[k]);
                    el(k).replaceChildren(new Option(methodLabel(data, value) ?? value, value));
                    el(k).value = value;
                }
            } else if (first) {
                const now = new Date();
                el("transactionAt").value = String(now.getFullYear()).padStart(4, "0") + "-" +
                    String(now.getMonth() + 1).padStart(2, "0") + "-" + String(now.getDate()).padStart(2, "0") + "T00:00";
            }
            refresh();
            if (first || initial) baseline = inputs();
        },
        modified: () => !!data && inputs() !== baseline,
        clear() {
            form.reset();
            clearErrors();
            for (const k of pair) el(k).replaceChildren();
            el("transferPairError").hidden = true;
            for (const k of Object.keys(labels)) el(k).setCustomValidity("");
            data = saved = baseline = null;
        },
        clearErrors, showErrors, snapshot
    };
}
window.TransferFormFields = Object.freeze({ masters, detail, validRow, methodLabel, canWrite, buildFields });
})();
