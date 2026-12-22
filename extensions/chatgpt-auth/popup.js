"use strict";
const sdk = typeof browser !== "undefined" ? browser : chrome;
const statusLine = document.getElementById("status");
const form = document.getElementById("pair");
const code = document.getElementById("code");
const secret = document.getElementById("secret");
form.addEventListener("submit", event => {
  const pair = ChatGPTPlanPair.parse(code.value);
  if (!pair || !event.isTrusted) {
    event.preventDefault();
    statusLine.textContent = "Enter the complete code shown by your local SDK.";
    return;
  }
  form.action = pair.action;
  secret.value = pair.key;
  code.value = "";
  statusLine.textContent = "Finish sign-in in the new tab. Check your app for the result.";
  setTimeout(() => { secret.value = ""; }, 0);
});

const copy = document.getElementById("export");
copy.addEventListener("click", async event => {
  if (!event.isTrusted) return;
  copy.disabled = true;
  try {
    const result = await sdk.runtime.sendMessage({ type: "export-current-tab" });
    if (result?.copied !== true) throw new Error();
    statusLine.textContent = "Copied to clipboard!";
  } catch {
    statusLine.textContent = "No export confirmed. Check the signed-in ChatGPT tab and browser permissions.";
  } finally { copy.disabled = false; }
});
