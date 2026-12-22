"use strict";
(() => {
    // DOM生成や他スクリプトを待たず、秘密を現在のURL・履歴から除去する。
    let invitationToken = null;
    {
        const fragment = new URLSearchParams(location.hash.slice(1));
        const value = fragment.get("token");
        if (fragment.size === 1 && /^[A-Za-z0-9_-]{43}$/.test(value || "")) invitationToken = value;
        if (location.hash) history.replaceState(null, "", location.pathname + location.search);
    }
    window.addEventListener("DOMContentLoaded", () => {
        const mode = document.body.dataset.registration;
        const recovery = mode === "recovery";
        const invitation = mode === "invitation" || recovery;
        const el = id => document.getElementById(id);
        const form = el("enrollment-form"), name = el("display-name"), nameError = el("name-error");
        const register = el("register"), login = el("login"), logout = el("enrollment-logout"), retry = el("retry");
        const message = el("message"), loginMessage = el("login-message");
        const { pageLifetime, normalizeSavedText, send, createCredential, signIn, readCurrentAccount,
            continueAuthorization, isCanonicalBase64Url } = window.AuthPasskeys;
        if (!invitation || !isCanonicalBase64Url(invitationToken, 32)) invitationToken = null;

        let registrationResult, accountId, logoutCheckId, logoutAttemptId, verifying = false, busy = false;
        function setBusy(value) {
            busy = value;
            register.disabled = login.disabled = logout.disabled = retry.disabled = value;
            if (name) name.disabled = value;
        }
        function finishRegistration(result) {
            registrationResult = result;
            invitationToken = null;
            form.hidden = true;
            login.hidden = false;
            if (result === "completed") {
                el("heading").textContent = "登録完了";
                message.textContent = "登録が完了しました。";
            } else {
                message.textContent = "登録結果を確認できませんでした。作成したパスキーでログインをお試しください。";
            }
        }
        function setNameError(text) {
            if (!name) return;
            nameError.textContent = text;
            name.ariaInvalid = text ? "true" : null;
        }

        async function confirmAccount(signal, expectedLogoutId = logoutCheckId ?? logoutAttemptId) {
            form.hidden = login.hidden = logout.hidden = retry.hidden = true;
            accountId = null;
            if (!registrationResult && invitation && !invitationToken) {
                message.textContent = "無効な招待です。";
                loginMessage.textContent = "";
                return;
            }

            loginMessage.textContent = "現在の認証状態を確認しています。";
            let account;
            try {
                account = await readCurrentAccount(signal);
            } catch (error) {
                if (signal.aborted) return;
                if (error.status !== 401) {
                    loginMessage.textContent = "現在の認証状態を取得できません。再試行してください。";
                    retry.hidden = false;
                    return;
                }
            }
            if (signal.aborted) return;

            logoutCheckId = null;
            loginMessage.textContent = "";
            if (registrationResult) {
                if (!account) login.hidden = false;
                else if (!continueAuthorization()) location.assign("/auth/login");
                return;
            }
            if (!account) {
                form.hidden = false;
                if (logoutAttemptId) loginMessage.textContent = "ログアウトしました。";
            } else {
                accountId = account.authUserId;
                logout.hidden = false;
                if (expectedLogoutId && expectedLogoutId !== accountId) {
                    if (name) name.value = "";
                    setNameError("");
                    loginMessage.textContent = "ログイン中のアカウントが変わりました。登録するにはログアウトしてください。";
                } else if (logoutAttemptId) {
                    loginMessage.textContent = "ログアウトできませんでした。再試行してください。";
                } else {
                    loginMessage.textContent = "登録するにはログアウトしてください。";
                }
            }
            logoutAttemptId = null;
        }

        async function run(action) {
            const signal = pageSignal();
            if (signal.aborted || busy) return;
            setBusy(true);
            try {
                await action(signal);
            } finally {
                if (!signal.aborted) setBusy(false);
            }
        }
        function registrationError(error) {
            if (error.status === 429)
                return error.retryAfterSeconds === undefined
                    ? "操作が続いています。時間をおいてやり直してください。"
                    : `操作が続いています。${error.retryAfterSeconds}秒以上おいてやり直してください。`;
            if (error.name === "NotAllowedError" || error.name === "AbortError")
                return "登録が中止されたか、時間切れになりました。登録操作をやり直してください。";
            if (error.status === 400)
                return invitation ? "登録を完了できませんでした。入力や招待リンクを確認し、やり直してください。"
                    : "登録を完了できませんでした。入力を確認し、やり直してください。";
            return "登録を完了できませんでした。入力を保持しています。時間をおいてやり直してください。";
        }

        name?.addEventListener("input", () => setNameError(""));
        form.addEventListener("submit", event => {
            event.preventDefault();
            if (busy || form.hidden) return;
            const request = invitation ? { token: invitationToken } : {};
            if (!recovery) {
                const displayName = normalizeSavedText(name.value);
                if (!displayName || displayName.length > 100) {
                    setNameError("表示名を100文字以内で入力してください。");
                    name.focus();
                    return;
                }
                setNameError("");
                request.displayName = displayName;
            }
            return run(async signal => {
                message.textContent = "登録中… 端末でパスキーを作成してください。";
                loginMessage.textContent = "";
                try {
                    if (!window.isSecureContext || !window.PublicKeyCredential || !navigator.credentials)
                        throw new Error("対応するブラウザーでHTTPSの登録画面を開いてください。");
                    const path = invitation ? "/auth/enrollment" : "/auth/self-registration";
                    const options = await send(path + "/options", request, "POST", { successStatus: 200, signal });
                    const credential = await createCredential(options, signal);
                    if (!credential) throw Object.assign(new Error(), { name: "NotAllowedError" });
                    await send(path + "/verify", { credential: credential.toJSON() }, "POST", {
                        successStatus: 204, signal, beforeSend: () => { verifying = true; }
                    });
                    if (!signal.aborted) finishRegistration("completed");
                } catch (error) {
                    if (signal.aborted) return;
                    if (verifying && error.outcomeUnknown) {
                        finishRegistration("unknown");
                    } else if (error.status === 409) {
                        verifying = false;
                        message.textContent = "";
                        await confirmAccount(signal);
                    } else {
                        message.textContent = registrationError(error);
                    }
                } finally {
                    if (!signal.aborted) verifying = false;
                }
            });
        });

        logout.addEventListener("click", () => {
            if (logout.hidden || !accountId) return;
            return run(async signal => {
                const expectedId = accountId;
                // 本人確認の再試行でも比較元を保持し、ログアウトを送信したかどうかとは区別する。
                logoutCheckId = expectedId;
                await confirmAccount(signal);
                if (signal.aborted || accountId !== expectedId) return;

                // ログアウトを始める直前に確認した同じ本人だけを対象にする。
                logoutAttemptId = expectedId;
                loginMessage.textContent = "ログアウトしています。";
                try {
                    await send("/auth/logout", undefined, "POST", { successStatus: 204, signal });
                    if (signal.aborted) return;
                    accountId = logoutAttemptId = null;
                    logout.hidden = true;
                    form.hidden = false;
                    loginMessage.textContent = "ログアウトしました。";
                } catch {
                    if (signal.aborted) return;
                    await confirmAccount(signal);
                }
            });
        });
        login.addEventListener("click", () => {
            if (login.hidden) return;
            return run(async signal => {
                try {
                    await signIn(signal);
                } catch (error) {
                    if (signal.aborted) return;
                    if (!error.outcomeUnknown && error.status !== 409) {
                        loginMessage.textContent = "ログインできませんでした。パスキーを確認してやり直してください。";
                        return;
                    }
                }
                if (!signal.aborted) await confirmAccount(signal);
            });
        });
        retry.addEventListener("click", () => {
            if (!retry.hidden) return run(confirmAccount);
        });

        const pageSignal = pageLifetime(() => {
            if (verifying && !registrationResult) finishRegistration("unknown");
            verifying = false;
            form.hidden = login.hidden = logout.hidden = retry.hidden = true;
            if (!registrationResult) message.textContent = "";
            loginMessage.textContent = "";
            setBusy(true);
        }, () => {
            busy = false;
            return run(confirmAccount);
        });
        return run(confirmAccount);
    }, { once: true });
})();
