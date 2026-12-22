"use strict";
globalThis.ChatGPTPlanPair = Object.freeze({
  parse(input) {
    if (typeof input !== "string") return null;
    const match = /^([1-9]\d{3,4})-([A-Za-z0-9_-]{22})$/.exec(input.trim());
    if (!match || Number(match[1]) < 1024 || Number(match[1]) > 65535) return null;
    return { action: "http://127.0.0.1:" + match[1] + "/auth/extension", key: match[2] };
  }
});
