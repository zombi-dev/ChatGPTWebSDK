"use strict";
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const test = require("node:test");
const assert = require("node:assert/strict");
require("../pair.js");
const key = "a-_b".repeat(5) + "cd";
const source = file => fs.readFileSync(path.join(__dirname, "..", file), "utf8");

test("pairing targets only the local OAuth start path and sends no browser data", () => {
  assert.deepEqual(ChatGPTPlanPair.parse("  49152-" + key + "\n"), {
    action: "http://127.0.0.1:49152/auth/extension", key
  });
  const html = source("popup.html");
  assert.match(html, /method="post"/);
  assert.match(html, /rel="noopener noreferrer"/);
  assert.doesNotMatch(source("pair.js") + source("popup.js"), /cookies|clipboard\.write|localStorage|sessionStorage|webRequest|executeScript|fetch\(/);
});

for (const [name, value] of Object.entries({
  missing: "", letter: "x-1", remote: "https://example.org:5012-" + key,
  path: "49152-" + key + "/a", host: "49152@" + key, low: "1023-" + key,
  high: "65536-" + key, userinfo: "4011-" + key + "@evil.test", short: "49152-" + key.slice(1),
  query: "49152-" + key + "?x=1", object: {}, blank: null
})) test("reject " + name + " pairing input", () => assert.equal(ChatGPTPlanPair.parse(value), null));

for (const family of ["chromium", "firefox"]) test(family + " requires an explicit choice before any action", () => {
  const manifest = JSON.parse(source("manifest." + family + ".json"));
  assert.equal(manifest.action.default_popup, "popup.html");
  assert.equal(manifest.content_scripts, undefined);
  assert.deepEqual(manifest.host_permissions, ["https://chatgpt.com/*"]);
  assert.equal(manifest.permissions.includes("debugger"), false);
  assert.equal(manifest.permissions.includes("webRequest"), false);
});

test("the legacy export handler rejects pages, other extensions and unknown messages", async () => {
  let listener, exports = 0;
  const runtime = { id: "ext", getURL: fname => "moz-extension://fixture/" + fname, onMessage: { addListener(f) { listener = f; } } };
  const browser = { runtime, tabs: { query: async () => [{ id: 17 }] } };
  vm.runInNewContext(source("background.js"), { browser, ChatGPTWebAuth: { handleClick: async () => {
    exports++; return { copied: true, secret: "ignored" };
  } } });
  const sender = { url: runtime.getURL("popup.html"), id: "ext" };
  const message = { type: "export-current-tab" };
  assert.equal(listener({}, sender), false);
  assert.equal(listener(message, { ...sender, id: "other" }), false);
  assert.equal(listener(message, { ...sender, url: "https://chatgpt.com/" }), false);
  assert.equal(exports, 0);
  const result = await new Promise(resolve => listener(message, sender, resolve));
  assert.equal(JSON.stringify(result), '{"copied":true}');
  assert.equal(exports, 1);
});
