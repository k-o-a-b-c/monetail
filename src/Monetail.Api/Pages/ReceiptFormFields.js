"use strict";
(() => {
const id = key => document.getElementById(key);
const field = (row, key) => row.querySelector('[name="' + key + '"]');
const all = (root, selector) => [...root.querySelectorAll(selector)];
const normalized = value => window.AuthPasskeys.normalizeSavedText(value);
const money = new Intl.NumberFormat("ja-JP");
const validOn = (item, day) => !!day && (!item.validFrom || item.validFrom <= day) && (!item.validTo || day <= item.validTo);
const withinDay = value => typeof value === "string" && /^(?!0000)\d{4}-\d{2}-\d{2}$/.test(value) &&
    !Number.isNaN(Date.parse(value + "T00:00:00Z")) && new Date(value + "T00:00:00Z").toISOString().slice(0, 10) === value;
const decimal = value => typeof value === "string" && /^[+-]?(?:\d+(?:\.\d*)?|\.\d+)$/.test(value);
const kinds = ["Standard", "ReducedFood", "ReducedNewspaper", "Exempt"];

const int32 = n => Number.isInteger(n) && n >= -2147483648 && n <= 2147483647;
const normalizedRate = value => value.replace(/(\.\d*?[1-9])0+$|\.0+$/, "$1");
const taxValue = rate => rate === null ? "exempt" : normalizedRate(rate);

// Decimalの応答をNumberへ丸めず、.NETで表現可能な係数・小数桁を確認する。
function storedRate(value, discount) {
    if (typeof value !== "string" || !/^-?(?:0|[1-9]\d*)(?:\.\d+)?$/.test(value)) return false;
    const [whole, fraction = ""] = normalizedRate(value).replace(/^-/, "").split(".");
    const digits = (whole + fraction).replace(/^0+/, "");
    if (fraction.length > 28 || digits.length > 29 || (digits.length === 29 && digits > "79228162514264337593543950335")) return false;
    return !discount || (!value.startsWith("-") || !digits) &&
        (whole.length < 3 || whole === "100" && !fraction);
}

function detail(value, receiptId) {
    const { isId, sameId, canonicalUuid } = window.BusinessHttp;
    const text = v => typeof v === "string" && v.length > 0 && v.length <= 100;
    const optional = v => v === null || text(v);
    const ids = (rows, key) => rows.every(r => isId(r?.[key])) &&
        new Set(rows.map(r => canonicalUuid(r[key]))).size === rows.length;
    const check = ok => { if (!ok) throw new Error("レシート詳細の応答を確認できません。"); };
    check(sameId(value?.receiptId, receiptId) && isId(value.revision) && isId(value.paymentMethodId) && int32(value.totalAmount) &&
        typeof value.transactionAt === "string" && /^.{10}T(?:[01]\d|2[0-3]):[0-5]\d:[0-5]\d$/.test(value.transactionAt) &&
        withinDay(value.transactionAt.slice(0, 10)) && text(value.shopName) && optional(value.shopLocation) && optional(value.memo) &&
        ["Inclusive", "Exclusive"].includes(value.taxInclusionMode) && ["Floor", "HalfUp"].includes(value.taxRoundingMode) &&
        typeof value.isProvisional === "boolean" && (value.recurrenceInterval === null && value.recurrenceUnit === null ||
            int32(value.recurrenceInterval) && value.recurrenceInterval > 0 && ["Week", "Month", "Year"].includes(value.recurrenceUnit)) &&
        Array.isArray(value.groups) && value.groups.length > 0 && ids(value.groups, "groupId") && ids(value.groups, "categoryId"));
    const seen = new Set();
    for (const g of value.groups) {
        check(optional(g.memo) && Array.isArray(g.details) && g.details.length > 0);
        for (const d of g.details) {
            check(isId(d?.detailId) && !seen.has(canonicalUuid(d.detailId)) && int32(d.displayOrder) && d.displayOrder >= 0 &&
                text(d.name) && optional(d.memo) && int32(d.unitPrice) && int32(d.quantity) && d.quantity > 0 && int32(d.discountAmount) &&
                storedRate(d.discountRate, true) && (d.taxRate === null || storedRate(d.taxRate, false)) &&
                ["Fixed", "Variable", "Excluded"].includes(d.expenseType) && ["Regular", "Irregular", "Temporary"].includes(d.occurrenceType) &&
                Array.isArray(d.personIds) && d.personIds.every(isId) && new Set(d.personIds.map(canonicalUuid)).size === d.personIds.length);
            seen.add(canonicalUuid(d.detailId));
        }
    }
    return value;
}

function masters(ledger, persons, methods, cats, tax) {
    const { isId } = window.BusinessHttp;
    const named = (rows, key) => Array.isArray(rows) && rows.every(row => row && isId(row[key]) &&
        typeof row.name === "string" && row.name.trim() && [row.validFrom, row.validTo].every(v => v === null || withinDay(v)) &&
        (!row.validFrom || !row.validTo || row.validFrom <= row.validTo)) &&
        new Set(rows.map(row => row[key].toLowerCase())).size === rows.length;
    if (!named(persons?.people, "personId") || !named(methods?.paymentMethods, "paymentMethodId") ||
        !named(cats?.categories, "categoryId") || !methods.paymentMethods.every(m => isId(m.ownerPersonId)) ||
        !cats.categories.every(c => ["Expense", "Income"].includes(c.incomeExpense) && kinds.includes(c.taxCategoryCode)) ||
        !Array.isArray(tax?.rates) || !tax.rates.every(r => r && kinds.includes(r.taxCategoryCode) &&
            withinDay(r.validFrom) && (r.validTo === null || withinDay(r.validTo) && r.validFrom <= r.validTo) &&
            (r.rate === null || decimal(r.rate) && r.taxCategoryCode !== "Exempt")))
        throw new Error("マスタの応答を確認できません。");
    return { ledger, people: persons.people, methods: methods.paymentMethods, categories: cats.categories, rates: tax.rates };
}

function buildFields(changed) {
    const groups = id("groups");
    const form = id("receiptForm");
    let data, baseline, savedPaymentId;
    const savedGroups = new Map();
    function inputValues() {
        return JSON.stringify(all(form, "input,select").filter(el => el.type !== "checkbox" || el.checked)
            .map(el => [el.name || el.id, el.closest(".detail")?.dataset.detailId ?? null, el.validity.badInput ? null : el.value]));
    }
    const date = () => id("transactionAt").value.slice(0, 10);
    const person = personId => data.people.find(p => window.BusinessHttp.sameId(p.personId, personId));
    const category = group => data.categories.find(c => c.categoryId === field(group, "categoryId").value);

    // 取引日・マスタ更新で候補外になった選択も表示し、本人が修正するまで送らない。
    function options(select, items, initial, missingLabel) {
        const old = initial ?? select.value;
        const label = missingLabel ?? (old === select.value ? select.selectedOptions[0]?.textContent : undefined) ?? old;
        select.replaceChildren(new Option("選択してください", ""));
        for (const [value, text] of items) select.add(new Option(text, value));
        const missing = !!old && !items.some(([value]) => value === old);
        select.toggleAttribute("data-unavailable", missing);
        if (missing) select.add(new Option(label.replace(/（対象外）$/, "") + "（対象外）", old));
        select.value = old;
        select.setCustomValidity(missing ? "現在有効な候補を選び直してください。" : "");
    }
    function refreshDetail(row, cat, defaults, saved) {
        const day = date();
        const history = data.rates.filter(r => validOn(r, day));
        const rates = [...new Set(history.map(r => r.rate).filter(r => r !== null).map(normalizedRate))].sort((a, b) => Number(a) - Number(b));
        const initial = history.find(r => r.taxCategoryCode === cat?.taxCategoryCode);
        const initialRate = cat?.taxCategoryCode === "Exempt" ? "exempt" : initial ? taxValue(initial.rate) : "";
        options(field(row, "taxRate"), [["exempt", "非課税"], ...rates.map(r => [r, r + "%"])],
            saved ? taxValue(saved.taxRate) : defaults ? initialRate : undefined);
        const income = cat?.incomeExpense === "Income";
        options(field(row, "expenseType"), income ? [["Excluded", "対象外"]] :
            [["Variable", "変動費"], ["Fixed", "固定費"], ["Excluded", "対象外"]], saved?.expenseType ?? (defaults ? (income ? "Excluded" : "Variable") : undefined));
        const box = row.querySelector(".people");
        const selected = saved ? new Map(saved.personIds.map(key => [key, person(key)?.name ?? key])) :
            new Map(all(box, "input:checked").map(c => [c.value, c.parentElement.textContent]));
        box.replaceChildren();
        const eligible = data.people.filter(p => validOn(p, day));
        const people = eligible.map(p => [p.personId, p.name, false]);
        for (const [key, name] of selected) {
            if (!eligible.some(p => p.personId === key)) people.push([key, name.replace(/（対象外）$/, "") + "（対象外）", true]);
        }
        for (const [key, name, missing] of people) {
            const label = document.createElement("label");
            const check = document.createElement("input");
            check.type = "checkbox";
            check.value = key;
            check.checked = selected.has(key);
            check.toggleAttribute("data-unavailable", missing);
            checkPerson(check);
            label.append(check, document.createTextNode(name));
            box.append(label);
        }
    }
    function checkPerson(check) {
        check.setCustomValidity(check.checked && check.hasAttribute("data-unavailable") ? "対象外の人物を外してください。" : "");
    }
    function refreshGroup(group, defaults = false, saved) {
        const selected = saved?.categoryId ?? field(group, "categoryId").value;
        options(field(group, "categoryId"), data.categories.filter(c => validOn(c, date())).map(c => [c.categoryId, c.name]),
            selected, data.categories.find(c => c.categoryId === selected)?.name);
        for (const row of all(group, ".detail")) refreshDetail(row, category(group), defaults);
    }
    function refresh(paymentId = id("paymentMethodId").value) {
        const { ledger } = data;
        const available = data.methods.filter(m => {
            const owner = person(m.ownerPersonId);
            // 他人所有の既存レシートを閲覧する場合にも、該当する支払方法名を表示する。
            return owner && validOn(owner, date()) && validOn(m, date()) &&
                (ledger.role === "Admin" || window.BusinessHttp.sameId(ledger.myPersonId, owner.personId) ||
                    window.BusinessHttp.sameId(savedPaymentId, m.paymentMethodId));
        });
        const label = m => (window.BusinessHttp.sameId(ledger.myPersonId, m.ownerPersonId) ? "" : "（" +
            (person(m.ownerPersonId)?.name ?? m.ownerPersonId) + "）") + m.name;
        const current = data.methods.find(m => m.paymentMethodId === paymentId);
        options(id("paymentMethodId"), available.map(m => [m.paymentMethodId, label(m)]), paymentId, current && label(current));
        for (const group of all(groups, ".group")) refreshGroup(group);
    }
    function appendDetail(group, saved) {
        const row = id("detailTemplate").content.firstElementChild.cloneNode(true);
        group.querySelector(".details").append(row);
        if (saved) {
            row.dataset.detailId = saved.detailId;
            for (const name of ["unitPrice", "quantity", "discountAmount", "discountRate", "occurrenceType"])
                field(row, name).value = saved[name];
            field(row, "detailName").value = saved.name;
            field(row, "detailMemo").value = saved.memo ?? "";
        }
        refreshDetail(row, category(group), !saved, saved);
        return row;
    }
    function appendGroup(saved) {
        const group = id("groupTemplate").content.firstElementChild.cloneNode(true);
        groups.append(group);
        refreshGroup(group, false, saved);
        if (saved) {
            field(group, "groupMemo").value = saved.memo ?? "";
            for (const line of saved.details) appendDetail(group, line);
        } else appendDetail(group);
        return group;
    }
    const remove = (node, fallback) => {
        const next = node.nextElementSibling ?? node.previousElementSibling;
        node.remove();
        (next?.querySelector("input, select, button") ?? fallback).focus();
    };
    groups.addEventListener("click", e => {
        const action = e.target.dataset.action;
        if (!action) return;
        const group = e.target.closest(".group");
        if (action === "add-detail") field(appendDetail(group), "detailName").focus();
        if (action === "remove-group") remove(group, id("addGroup"));
        if (action === "remove-detail") remove(e.target.closest(".detail"), group.querySelector('[data-action="add-detail"]'));
        changed();
    });
    id("addGroup").addEventListener("click", () => {
        field(appendGroup(), "categoryId").focus();
        changed();
    });
    function input(event) {
        if (!data) return;
        if (event.target.id === "transactionAt" || event.target.id === "paymentMethodId") refresh();
        else if (event.target.name === "categoryId") refreshGroup(event.target.closest(".group"), true);
        else if (event.target.name === "taxRate" || event.target.name === "expenseType")
            refreshDetail(event.target.closest(".detail"), category(event.target.closest(".group")), false);
        else if (event.target.closest(".people")) checkPerson(event.target);
        changed();
    }
    form.addEventListener("input", input);
    function snapshot() {
        if (!data) return null;
        const texts = [id("shopName"), id("shopLocation"), id("receiptMemo"),
            ...all(groups, '[name="groupMemo"],[name="detailName"],[name="detailMemo"]')];
        for (const input of texts) {
            const v = normalized(input.value);
            input.setCustomValidity(input.required && !v ? "空欄にはできません。" : v.length > 100 ? "100文字以内で入力してください。" : "");
        }
        for (const input of all(groups, '[name="discountRate"]')) {
            const v = input.value;
            input.setCustomValidity(decimal(v) && Number(v) >= 0 && Number(v) <= 100 ? "" : "0〜100の値引率を入力してください。");
        }
        const allGroups = all(groups, ".group");
        const keys = allGroups.map(g => field(g, "categoryId").value);
        for (const [i, g] of allGroups.entries()) {
            const c = field(g, "categoryId");
            if (!c.hasAttribute("data-unavailable"))
                c.setCustomValidity(c.value && keys.indexOf(c.value) !== i ? "同じ科目はまとめてください。" : "");
        }
        const interval = id("interval");
        const regular = all(groups, '[name="occurrenceType"]').some(s => s.value === "Regular");
        interval.setCustomValidity(interval.value && !regular ? "周期を設定する場合は定期の明細が必要です。" : "");
        if (!allGroups.length || allGroups.some(g => !g.querySelector(".detail")) ||
            !form.checkValidity() || !withinDay(date())) return null;
        const tx = id("transactionAt").value;
        const text = el => normalized(el.value) || null;
        return {
            transactionAt: tx.length === 16 ? tx + ":00" : tx,
            shopName: text(id("shopName")), shopLocation: text(id("shopLocation")), paymentMethodId: id("paymentMethodId").value,
            taxInclusionMode: id("inclusion").value, taxRoundingMode: id("rounding").value,
            recurrenceInterval: interval.value ? interval.valueAsNumber : null, recurrenceUnit: interval.value ? id("unit").value : null,
            memo: text(id("receiptMemo")), isProvisional: id("provisional").checked,
            groups: allGroups.map(group => {
                const categoryId = field(group, "categoryId").value;
                const saved = savedGroups.get(categoryId);
                const rows = all(group, ".detail");
                const originalOrder = rows.length === saved?.details.length &&
                    rows.every((r, index) => r.dataset.detailId === saved.details[index].detailId);
                return {
                    ...(saved && { groupId: saved.groupId }), categoryId, memo: text(field(group, "groupMemo")),
                    details: rows.map((r, index) => ({
                        ...(r.dataset.detailId && { detailId: r.dataset.detailId }),
                        displayOrder: originalOrder ? saved.details[index].displayOrder : index,
                        name: text(field(r, "detailName")), unitPrice: field(r, "unitPrice").valueAsNumber,
                        quantity: field(r, "quantity").valueAsNumber, discountAmount: field(r, "discountAmount").valueAsNumber,
                        discountRate: field(r, "discountRate").value, taxRate: field(r, "taxRate").value === "exempt" ? null : field(r, "taxRate").value,
                        expenseType: field(r, "expenseType").value, occurrenceType: field(r, "occurrenceType").value,
                        memo: text(field(r, "detailMemo")), personIds: all(r, ".people input:checked").map(c => c.value)
                    }))
                };
            })
        };
    }
    // APIの項目パスは既知の項目だけに対応付け、未知のパスをDOMや文言に流用しない。
    function errorTarget(key) {
        const names = {
            transactionAt: "transactionAt", shopName: "shopName", shopLocation: "shopLocation", paymentMethodId: "paymentMethodId",
            taxInclusionMode: "inclusion", taxRoundingMode: "rounding", recurrenceInterval: "interval",
            recurrenceUnit: "unit", memo: "receiptMemo", isProvisional: "provisional"
        };
        if (Object.hasOwn(names, key)) {
            const node = id(names[key]);
            return [node, node.closest("label").firstChild.textContent.trim() || "レシート"];
        }
        if (key === "groups") return [groups, "科目・明細"];
        const match = /^groups\[(\d+)\](?:\.(categoryId|memo|details)(?:\[(\d+)\](?:\.(\w+)(?:\[\d+\])?)?)?)?$/.exec(key);
        if (!match) return [];
        const group = groups.querySelectorAll(".group")[Number(match[1])];
        if (!group) return [];
        const detail = match[3] === undefined ? null : group.querySelector(".details").children[Number(match[3])];
        if (match[3] !== undefined && (!detail || match[2] !== "details")) return [];
        const row = detail || group;
        let label = "科目" + (Number(match[1]) + 1) + (detail ? "・明細" + (Number(match[3]) + 1) : "");
        const name = detail ? match[4] : match[2];
        if (!name || name === "details" || name === "displayOrder") return [row, label];
        if (detail && name === "personIds") return [row.querySelector(".people").parentElement, label + "・対象人物"];
        const known = detail ? ["name", "unitPrice", "quantity", "discountAmount", "discountRate", "taxRate", "expenseType", "occurrenceType", "memo"] : ["categoryId", "memo"];
        if (!known.includes(name)) return [];
        const node = field(row, name === "memo" ? (detail ? "detailMemo" : "groupMemo") : name === "name" ? "detailName" : name);
        return [node, label + "・" + node.closest("label").firstChild.textContent.trim()];
    }
    function clearErrors() {
        for (const node of all(form, "[data-receipt-error]")) node.remove();
        for (const node of all(form, "[aria-errormessage]")) {
            node.removeAttribute("aria-errormessage");
            node.removeAttribute("aria-invalid");
        }
    }
    function showErrors(error) {
        clearErrors();
        const summary = [];
        for (const [key, messages] of Object.entries(error.errors || {})) {
            const [node, label] = errorTarget(key);
            const message = (label ? label + "：" : "") + messages.join(" ");
            summary.push(message);
            if (!node) continue;
            const note = document.createElement("span");
            note.dataset.receiptError = "";
            note.id = "receipt-error-" + summary.length;
            note.textContent = message;
            node.setAttribute("aria-errormessage", note.id);
            node.setAttribute("aria-invalid", "true");
            if (node.matches("input, select")) node.after(note);
            else if (node.matches("fieldset")) node.querySelector("legend").after(note);
            else node.prepend(note);
        }
        return summary.length ? summary.join("\n") : error.detail || "入力内容を修正してください。";
    }
    return {
        load(next, saved) {
            const first = !data;
            data = next;
            if (saved) {
                groups.replaceChildren();
                savedGroups.clear();
                savedPaymentId = saved.paymentMethodId;
                id("transactionAt").value = saved.transactionAt;
                id("shopName").value = saved.shopName;
                id("shopLocation").value = saved.shopLocation ?? "";
                id("inclusion").value = saved.taxInclusionMode;
                id("rounding").value = saved.taxRoundingMode;
                id("receiptMemo").value = saved.memo ?? "";
                id("provisional").checked = saved.isProvisional;
                id("interval").value = saved.recurrenceInterval ?? "";
                id("unit").value = saved.recurrenceUnit ?? "Month";
                for (const g of saved.groups) {
                    savedGroups.set(g.categoryId, g);
                    appendGroup(g);
                }
            } else if (first) {
                const now = new Date();
                id("transactionAt").value = String(now.getFullYear()).padStart(4, "0") + "-" +
                    String(now.getMonth() + 1).padStart(2, "0") + "-" + String(now.getDate()).padStart(2, "0") + "T00:00";
                appendGroup();
            }
            refresh(saved?.paymentMethodId);
            if (first || saved) baseline = inputValues();
        },
        modified: () => inputValues() !== baseline,
        clear() {
            form.reset();
            groups.replaceChildren();
            id("paymentMethodId").replaceChildren();
            savedGroups.clear();
            savedPaymentId = null;
            data = null;
        },
        clearErrors, showErrors, snapshot
    };
}
window.ReceiptFormFields = Object.freeze({ detail, masters, buildFields, amount: value => money.format(value) + " 円" });
})();
