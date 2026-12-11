// Wraps WebView2 messaging as the acquireVsCodeApi the panel expects.
(() => {
  const view = window.chrome.webview;
  window.acquireVsCodeApi = () => ({ postMessage: m => view.postMessage(m), getState: () => undefined, setState: () => {} });
  view.addEventListener('message', e => {
    // Theme colours arrive as CSS variables and change with Visual Studio's theme.
    if (e.data && e.data.type === 'theme') {
      document.getElementById('theme-colours').textContent = e.data.css;
      return;
    }
    window.dispatchEvent(new MessageEvent('message', { data: e.data }));
  });
})();
