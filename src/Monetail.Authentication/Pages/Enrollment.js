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
        if (!invitation) invitationToken = null;
        const form = document.getElementById("enrollment-form");
        const name = document.getElementById("display-name");
        const nameError = document.getElementById("name-error");
        const register = document.getElementById("register");
        const login = document.getElementById("login");
        const retry = document.getElementById("retry");
        const loginMessage = document.getElementById("login-message");
        const heading = document.getElementById("heading");
        const message = document.getElementById("message");
        const { normalizeSavedText, send, createCredential, signIn, readCurrentAccount, continueAuthorization } = window.AuthPasskeys;
        function invalidInvitation() {
            form.hidden = true;
            message.textContent = "この招待リンクでは登録できません。リンクを確認するか、発行者へ連絡してください。登録できたパスキーがある場合はログインをお試しください。";
            login.hidden = false;
        }
        if (invitation && !invitationToken) invalidInvitation();
        else form.hidden = false;
        form.addEventListener("submit", async event => {
            event.preventDefault();
            if (register.disabled || form.hidden) return;
            const request = invitation ? { token: invitationToken } : {};
            if (!recovery) {
                nameError.textContent = "";
                const displayName = normalizeSavedText(name.value);
                if (!displayName || displayName.length > 100) {
                    nameError.textContent = "表示名を100文字以内で入力してください。";
                    name.focus();
                    return;
                }
                request.displayName = displayName;
            }
            register.disabled = login.disabled = true;
            let verifying = false;
            let requestingOptions = false;
            message.textContent = "端末でパスキーを作成してください。";
            try {
                if (!window.isSecureContext || !window.PublicKeyCredential || !navigator.credentials)
                    throw new Error("対応するブラウザーでHTTPSの登録画面を開いてください。");
                const path = invitation ? "/auth/enrollment" : "/auth/self-registration";
                requestingOptions = true;
                const options = await send(path + "/options", request, "POST", { successStatus: 200 });
                requestingOptions = false;
                const credential = await createCredential(options);
                if (!credential) throw new Error("登録を中止しました。登録操作をやり直してください。");
                const body = { credential: credential.toJSON() };
                verifying = true;
                await send(path + "/verify", body, "POST", { successStatus: 204 });
                invitationToken = null;
                form.hidden = true;
                heading.textContent = "登録完了";
                message.textContent = "登録が完了しました。";
                login.hidden = false;
            } catch (error) {
                if (verifying && error.outcomeUnknown) {
                    invitationToken = null;
                    form.hidden = true;
                    login.hidden = false;
                    message.textContent = "登録結果を確認できませんでした。作成したパスキーでログインをお試しください。";
                    return;
                }
                if (invitation && requestingOptions && error.status === 400) invalidInvitation();
                else message.textContent = error.name === "NotAllowedError" || error.name === "AbortError"
                    ? "登録が中止されたか、時間切れになりました。登録操作をやり直してください。"
                    : "登録を完了できませんでした。入力を保持しています。時間をおいてやり直してください。";
                if (verifying) {
                    message.textContent += "\n登録できたパスキーがある場合は、ログインをお試しください。";
                    login.hidden = false;
                }
            } finally { register.disabled = login.disabled = false; }
        });
        async function confirmLogin() {
            try {
                await readCurrentAccount();
            } catch (error) {
                const signedOut = error.status === 401;
                login.hidden = !signedOut;
                retry.hidden = signedOut;
                loginMessage.textContent = signedOut ? ""
                    : "現在の認証状態を取得できません。再試行してください。";
                return;
            }
            retry.hidden = true;
            if (!continueAuthorization()) location.assign("/auth/login");
        }

        login.addEventListener("click", async () => {
            if (login.hidden || login.disabled) return;
            login.disabled = register.disabled = true;
            try {
                try {
                    await signIn();
                } catch (error) {
                    if (!error.outcomeUnknown && error.status !== 409) throw error;
                }
                form.hidden = login.hidden = true;
                await confirmLogin();
            } catch {
                loginMessage.textContent = "ログインできませんでした。パスキーを確認してやり直してください。";
            } finally {
                login.disabled = register.disabled = false;
            }
        });
        retry.addEventListener("click", async () => {
            if (retry.hidden || retry.disabled) return;
            retry.disabled = true;
            try {
                await confirmLogin();
            } finally {
                retry.disabled = false;
            }
        });
    }, { once: true });
})();
