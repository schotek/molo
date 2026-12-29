// The terminal: xterm.js draws, the app carries the bytes to and from the SSH channel.
const host = window.chrome.webview;
const term = new Terminal({
  fontFamily: '"Cascadia Mono", Consolas, monospace',
  fontSize: 14,
  cursorBlink: true,
  allowTransparency: true,
  scrollback: 10000,
});
const fit = new FitAddon.FitAddon();
term.loadAddon(fit);
term.open(document.getElementById('terminal'));
fit.fit();

const themes = {
  dark: { background: '#00000000', foreground: '#e6e6e6', cursor: '#e6e6e6', selectionBackground: '#264f78',
    scrollbarSliderBackground: 'rgba(255,255,255,0.35)', scrollbarSliderHoverBackground: 'rgba(255,255,255,0.55)', scrollbarSliderActiveBackground: 'rgba(255,255,255,0.7)' },
  light: { background: '#00000000', foreground: '#1f1f1f', cursor: '#1f1f1f', selectionBackground: '#add6ff',
    scrollbarSliderBackground: 'rgba(0,0,0,0.3)', scrollbarSliderHoverBackground: 'rgba(0,0,0,0.5)', scrollbarSliderActiveBackground: 'rgba(0,0,0,0.65)' },
};

host.addEventListener('message', e => {
  const m = e.data;
  if (m.type === 'output') {
    const raw = atob(m.data);
    const bytes = new Uint8Array(raw.length);
    for (let i = 0; i < raw.length; i++) bytes[i] = raw.charCodeAt(i);
    term.write(bytes);
  } else if (m.type === 'theme') {
    term.options.theme = m.dark ? themes.dark : themes.light;
  }
});

term.onData(data => host.postMessage({ type: 'input', data }));
term.onResize(({ cols, rows }) => host.postMessage({ type: 'resize', cols, rows }));
new ResizeObserver(() => fit.fit()).observe(document.getElementById('terminal'));
// For tests: the text on the screen, and typing as if from the keyboard.
window.screenText = () => {
  const b = term.buffer.active, lines = [];
  for (let i = 0; i < b.length; i++) lines.push(b.getLine(i)?.translateToString(true) ?? '');
  return lines.join('\n').trimEnd();
};
window.typeText = text => term.input(text, true);
host.postMessage({ type: 'ready', cols: term.cols, rows: term.rows });
term.focus();
