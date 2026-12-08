// Offline regression for the code-signature check at the top of client-control.js. No Frida or game process.
'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const source = fs.readFileSync(path.join(__dirname, 'client-control.js'), 'utf8');
const end = 'const native =';
assert.equal(source.split(end).length, 2);
const head = source.split(end)[0];
const specsText = head.split('const specs = {')[1].split('\n};')[0];
const hex = s => Buffer.from(s, 'hex');
const DETOUR = hex('ff2500000000efbeadde00000000'); // 14-byte absolute jmp, as an inline hook writes it

// Entry bytes laid before a +0x10 signature: write and instanceSend use the script's 3.29.3c entry signatures (asserted
// below), createCharacter its real 3.29.3d entry (not checked by the script).
const ENTRY = {
  write: '48895c240848896c2410488974241857', instanceSend: '48895c241048896c2418488974242057',
  createCharacter: '48895c240848897c241044894c242055',
};
function load(build, hooked = [], corrupt = {}) {
  const memory = new Map();
  const put = (va, bytes) => bytes.forEach((b, i) => memory.set(va + BigInt(i), b));
  // Version tag: lea rax,[rip+disp] at 0x140df56c3, pointing at " tags/<build>".
  const tagVa = 0x140df56c3n, text = 0x143000000n;
  put(tagVa, [...hex('488d05'), ...Buffer.alloc(4), ...hex('488944246048c7442468')]);
  const disp = Buffer.alloc(4); disp.writeInt32LE(Number(text - (tagVa + 7n)));
  put(tagVa + 3n, [...disp]);
  put(text, [...Buffer.from(` tags/${build}\0`, 'latin1')]);
  // Each spec: the signature where the script checks it, the entry bytes before a +0x10 check.
  for (const m of specsText.matchAll(/(\w+): (?:\w+ \? )?\['(0x[0-9a-f]+)', '([0-9a-f]+)'(?:, (0x10))?\]/g)) {
    const [, name, va, sig, offset] = m;
    const base = BigInt(va);
    if (offset) put(base, [...hex(ENTRY[name] || '00'.repeat(16))]);
    put(base + (offset ? 0x10n : 0n), [...hex(sig)]);
  }
  for (const [name, va] of [['write', 0x140dfa000n], ['instanceSend', 0x1421752b0n], ['createCharacter', 0x142146de0n]]) {
    if (hooked.includes(name)) put(va, [...DETOUR]);
    if (corrupt[name] !== undefined) put(va + BigInt(corrupt[name]), [0xcc]);
  }
  const pointer = a => ({
    a,
    add: v => pointer(a + BigInt(typeof v === 'object' ? v.a : v)),
    sub: v => pointer(a - BigInt(typeof v === 'object' ? v.a : v)),
    readByteArray: n => Uint8Array.from({length: n}, (_, i) => memory.get(a + BigInt(i)) ?? 0).buffer,
    readS32: () => Buffer.from(Uint8Array.from({length: 4}, (_, i) => memory.get(a + BigInt(i)) ?? 0)).readInt32LE(),
    readCString: () => { let s = '', c; for (let i = 0n; (c = memory.get(a + i)) && c !== 0; i++) s += String.fromCharCode(c); return s; },
  });
  const context = {
    ptr: v => pointer(BigInt(v)),
    Process: {getModuleByName: () => ({base: pointer(0x140000000n), path: 'Game.patched.exe'})},
  };
  vm.createContext(context);
  vm.runInContext(head + '\nthis.result = {BUILD, addresses};', context);
  return context.result;
}

// The entry bytes from the script's 3.29.3c branch match ENTRY, so the fixture lays out both builds faithfully.
assert.match(specsText, /'0x140dfa000', '48895c240848896c2410488974241857'\]/);
assert.match(specsText, /'0x1421752b0', '48895c241048896c2418488974242057'\]/);

// 3.29.3d with LECE 1.6.0's hooks on write and instanceSend (and NativeMods' on createCharacter) is accepted.
const d = load('3.29.3d', ['write', 'instanceSend', 'createCharacter']);
assert.equal(d.BUILD, '3.29.3d');
assert.equal(d.addresses.write.a, 0x140dfa000n); // the function's entry, not the checked +0x10
assert.equal(d.addresses.instanceSend.a, 0x1421752b0n);
// 3.29.3d without hooks still passes, and a changed byte past the prologue is still refused.
load('3.29.3d');
assert.throws(() => load('3.29.3d', ['write'], {write: 0x12}), /Unsupported client: write code differs/);
assert.throws(() => load('3.29.3d', [], {instanceSend: 0x1f}), /Unsupported client: instanceSend code differs/);

// 3.29.3c keeps the entry check: unhooked passes, a hooked entry is refused (its past-prologue bytes were not read).
const c = load('3.29.3c');
assert.equal(c.BUILD, '3.29.3c');
assert.throws(() => load('3.29.3c', ['write']), /Unsupported client: write code differs/);
assert.throws(() => load('3.29.3c', ['instanceSend']), /Unsupported client: instanceSend code differs/);
// createCharacter is checked past its prologue on every build.
load('3.29.3c', ['createCharacter']);
console.log('client-control signature checks passed for 3.29.3d (hooked and not) and 3.29.3c.');
