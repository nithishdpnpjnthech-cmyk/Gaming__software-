// The floating "+" button is fixed to the bottom-right corner on every screen size.
// Page content must be able to scroll clear of it, or it covers the last buttons of a page.
// Run with: node --test tests/shell-layout.test.mjs
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { test } from 'node:test';

const read = async (relative) => (await readFile(new URL(relative, import.meta.url), 'utf8')).replace(/\r\n/g, '\n');
const mainCss = await read('../shared-ui/src/main.css');
const shellCss = await read('../AdminDashboard/src/shell.css');

const px = (text, property) => {
  const match = new RegExp(property + ':\\s*(\\d+)px').exec(text);
  return match ? Number(match[1]) : NaN;
};
// Declarations of every rule whose selector is exactly `selector` (media queries are looked into too).
const bodies = (css, selector) =>
  [...css.matchAll(/([^{}]+)\{([^{}]*)\}/g)].filter((m) => m[1].trim() === selector).map((m) => m[2]);

const floating = bodies(shellCss, '.floating-actions').join(' ') + ' ' + bodies(shellCss, '.floating-actions > button').join(' ');
const footprint = px(floating, 'bottom') + px(floating, 'height');

test('the floating button is 48px high and 20px from the bottom edge', () => {
  assert.equal(footprint, 68);
});

test('page content has bottom padding larger than the button footprint on desktop', () => {
  const desktop = mainCss.slice(0, mainCss.indexOf('@media'));
  const bottom = bodies(desktop, '.shell main').map((body) => px(body, 'padding-bottom')).find(Number.isFinite);
  assert.ok(bottom > footprint, `padding-bottom ${bottom} must exceed ${footprint}`);
});

test('and still has it on narrow screens, where the shorthand padding is reduced', () => {
  const start = mainCss.indexOf('@media (max-width: 800px)');
  assert.ok(start > 0, 'the 800px breakpoint exists');
  const bottom = bodies(mainCss.slice(start), '.shell main').map((body) => px(body, 'padding-bottom')).find(Number.isFinite);
  assert.ok(bottom > footprint, `padding-bottom ${bottom} must exceed ${footprint}`);
});
