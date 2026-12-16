"use strict";

// Nodeにないブラウザー境界だけを置き換える。実ブラウザーでの変換は別途検証する。
const bytes = text => Uint8Array.from(Buffer.from(text, "base64url")).buffer;
const convertIds = rows => (rows || []).map(row => ({ ...row, id: bytes(row.id) }));
const PublicKeyCredential = {
    parseCreationOptionsFromJSON(options) {
        return { ...options, challenge: bytes(options.challenge), user: { ...options.user, id: bytes(options.user.id) },
            excludeCredentials: convertIds(options.excludeCredentials) };
    },
    parseRequestOptionsFromJSON(options) {
        return { ...options, challenge: bytes(options.challenge), allowCredentials: convertIds(options.allowCredentials) };
    }
};

function assertionCredential() {
    return { toJSON: () => ({ id: "AQID", rawId: "AQID", type: "public-key", authenticatorAttachment: "platform",
        response: { clientDataJSON: "AQID", authenticatorData: "AQID", signature: "AQID", userHandle: "AQID" },
        clientExtensionResults: {} }) };
}

module.exports = { PublicKeyCredential, assertionCredential };
