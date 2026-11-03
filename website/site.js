"use strict";
const copyButton = document.getElementById("copy-hash");
const copyStatus = document.getElementById("copy-status");
copyButton.addEventListener("click", async () => {
  try {
    await navigator.clipboard.writeText(copyButton.dataset.hash);
    copyStatus.textContent = "校验值已复制";
  } catch {
    // Keep the checksum visible and selectable when the clipboard API is unavailable.
    const selection = window.getSelection();
    const range = document.createRange();
    range.selectNodeContents(document.getElementById("release-hash"));
    selection.removeAllRanges();
    selection.addRange(range);
    copyStatus.textContent = "请按 Ctrl+C 复制选中的校验值";
  }
});
