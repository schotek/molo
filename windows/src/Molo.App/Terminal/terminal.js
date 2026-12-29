// The terminal: xterm.js draws, the app carries the bytes to and from the SSH channel.
'use strict';
const host = window.chrome.webview;
const term = new Terminal({
  fontFamily: '"Cascadia Mono", Consolas, monospace',
  fontSize: 13,
  cursorBlink: true,
  allowTransparency: true,
  scrollback: 10000,
  // Alt as Meta, as Linux terminals send it.
  macOptionIsMeta: true,
});
const fit = new FitAddon.FitAddon();
term.loadAddon(fit);
term.open(document.getElementById('terminal'));
fit.fit();

// Windows Terminal's Campbell in the dark, One Half Light in the light.
const themes = {
  dark: {
    background: '#00000000', foreground: '#e6e6e6', cursor: '#e6e6e6', cursorAccent: '#1e1e1e', selectionBackground: '#3a5f8c',
    black: '#0c0c0c', red: '#e74856', green: '#16c60c', yellow: '#f9f1a5', blue: '#3b78ff', magenta: '#b4009e', cyan: '#61d6d6', white: '#cccccc',
    brightBlack: '#767676', brightRed: '#ff6b77', brightGreen: '#5be05b', brightYellow: '#fff8bd', brightBlue: '#78a2ff', brightMagenta: '#d670d6', brightCyan: '#9cf0f0', brightWhite: '#f2f2f2',
    scrollbarSliderBackground: 'rgba(255,255,255,0.35)', scrollbarSliderHoverBackground: 'rgba(255,255,255,0.55)', scrollbarSliderActiveBackground: 'rgba(255,255,255,0.7)',
  },
  light: {
    background: '#00000000', foreground: '#383a42', cursor: '#383a42', cursorAccent: '#fafafa', selectionBackground: '#bfd6f5',
    black: '#383a42', red: '#e45649', green: '#50a14f', yellow: '#c18301', blue: '#0184bc', magenta: '#a626a4', cyan: '#0997b3', white: '#a0a1a7',
    brightBlack: '#4f525e', brightRed: '#e06c75', brightGreen: '#3f953a', brightYellow: '#a87500', brightBlue: '#61afef', brightMagenta: '#c678dd', brightCyan: '#2ba5b8', brightWhite: '#ffffff',
    scrollbarSliderBackground: 'rgba(0,0,0,0.3)', scrollbarSliderHoverBackground: 'rgba(0,0,0,0.5)', scrollbarSliderActiveBackground: 'rgba(0,0,0,0.65)',
  },
};

const decoder = s => {
  const raw = atob(s), bytes = new Uint8Array(raw.length);
  for (let i = 0; i < raw.length; i++) bytes[i] = raw.charCodeAt(i);
  return bytes;
};

host.addEventListener('message', e => {
  const m = e.data;
  switch (m.type) {
  case 'output': term.write(decoder(m.data)); break;
  case 'theme': term.options.theme = m.dark ? themes.dark : themes.light; break;
  case 'font': term.options.fontSize = m.size; fit.fit(); break;
  // As typed: bracketed when the program asked for that, so it doesn't run line by line.
  case 'paste': term.paste(m.text); break;
  case 'reset': term.reset(); break;
  case 'focus': term.focus(); break;
  case 'blur': term.blur(); break;
  }
});

// What the window does is on Ctrl+Shift, so the terminal keeps the bare keys
// and Ctrl with a letter; only walking the tabs and the text size are on Ctrl.
const bound = new Set('FPNEOXITDSCVKRWHQ');
function shortcut(e) {
  if (!e.ctrlKey || e.altKey || e.metaKey)
    return null;
  if (e.key === 'Tab')
    return e.shiftKey ? 'Ctrl+Shift+Tab' : 'Ctrl+Tab';
  if (e.shiftKey) {
    if (/^Key[A-Z]$/.test(e.code) && bound.has(e.code[3])) return 'Ctrl+Shift+' + e.code[3];
    if (/^Arrow/.test(e.code)) return 'Ctrl+Shift+' + e.code.slice(5);
    if (e.key === '+') return 'Ctrl++';
    return null;
  }
  // By the character, so it is the key that says "+" on any keyboard.
  if (e.key === '+' || e.key === '=' || e.code === 'NumpadAdd') return 'Ctrl++';
  if (e.key === '-' || e.code === 'NumpadSubtract') return 'Ctrl+-';
  if (e.code === 'Digit0' || e.code === 'Numpad0') return 'Ctrl+0';
  if (e.key === ',') return 'Ctrl+,';
  return null;
}
term.attachCustomKeyEventHandler(e => {
  const key = shortcut(e);
  if (!key)
    return true;
  if (e.type === 'keydown') {
    e.preventDefault();
    host.postMessage({ type: 'key', key });
  }
  return false;
});

// A program that uses the mouse gets the right button itself, unless Shift is held.
document.addEventListener('contextmenu', e => {
  e.preventDefault();
  if (term.modes.mouseTrackingMode !== 'none' && !e.shiftKey)
    return;
  host.postMessage({ type: 'menu', x: e.clientX, y: e.clientY, selection: term.hasSelection() });
});

term.onData(data => host.postMessage({ type: 'input', data }));
term.onBinary(data => host.postMessage({ type: 'binary', data }));
term.onResize(({ cols, rows }) => host.postMessage({ type: 'resize', cols, rows }));
term.textarea.addEventListener('focus', () => host.postMessage({ type: 'focused' }));
new ResizeObserver(() => fit.fit()).observe(document.getElementById('terminal'));

window.selectionText = () => term.getSelection();
// For tests: the text on the screen, and typing as if from the keyboard.
window.screenText = () => {
  const b = term.buffer.active, lines = [];
  for (let i = 0; i < b.length; i++) lines.push(b.getLine(i)?.translateToString(true) ?? '');
  return lines.join('\n').trimEnd();
};
window.typeText = text => term.input(text, true);
host.postMessage({ type: 'ready', cols: term.cols, rows: term.rows });
