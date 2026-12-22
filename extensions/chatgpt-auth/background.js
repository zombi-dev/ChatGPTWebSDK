"use strict";
if (typeof importScripts === "function") importScripts("auth.js");
const extensionApi = typeof browser !== "undefined" ? browser : chrome;
// Only the explicit legacy action in our own popup can request an export. No credential returns to the popup.
extensionApi.runtime.onMessage.addListener((message, sender, respond) => {
  if (message?.type !== "export-current-tab" || sender.id !== extensionApi.runtime.id ||
      sender.url !== extensionApi.runtime.getURL("popup.html")) return false;
  extensionApi.tabs.query({ active: true, lastFocusedWindow: true })
    .then(([tab]) => ChatGPTWebAuth.handleClick(extensionApi, tab))
    .then(result => respond({ copied: result?.copied === true }))
    .catch(() => respond({ copied: false }));
  return true;
});
