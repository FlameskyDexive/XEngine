(() => {
  const zh = document.currentScript.lang === "zh-CN";
  const label = zh ? "复制提示词" : "Copy prompt";
  for (const code of document.querySelectorAll("article pre > code.lang-text")) {
    const button = document.createElement("button");
    button.type = "button";
    button.className = "btn btn-primary btn-sm";
    button.style.marginBottom = "6px";
    button.textContent = label;
    button.setAttribute("aria-live", "polite");
    code.parentElement.before(button);
    button.addEventListener("click", async () => {
      try {
        await navigator.clipboard.writeText(code.textContent.trim());
        button.textContent = zh ? "已复制" : "Copied";
      } catch {
        window.getSelection().selectAllChildren(code);
        button.textContent = zh ? "已选中，请手动复制" : "Selected — copy manually";
      }
      setTimeout(() => { button.textContent = label; }, 2500);
    });
  }
})();
