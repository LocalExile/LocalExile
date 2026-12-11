// Ctrl + Shift currency spam: which code sends each item-use message (0x57/0x58/0x71/0x72/0x73 through the instance
// send 0x1421752b0, message object in rdx, id at +8), its bytes and a backtrace, and each S→C 0x263 (item used)
// the client handles (0x225's handler 0x1402df2d0 runs thousands of times a second, so it is not hooked), so the branch that would send the next use is visible. Load after
// common.js and run with scripts/re/frida/run.py.
const IDS = new Set([0x57, 0x58, 0x71, 0x72, 0x73]);
const bt = ctx => Thread.backtrace(ctx, Backtracer.FUZZY).slice(0, 14).map(va);
const hex = (p, n) => { try { return Array.from(new Uint8Array(p.readByteArray(n))).map(b => b.toString(16).padStart(2, '0')).join(''); } catch (e) { return '?'; } };
Interceptor.attach(at(0x1421752b0), {
  onEnter(a) {
    const id = a[1].add(8).readU16();
    if (IDS.has(id)) send({t: Date.now(), send: '0x' + id.toString(16), obj: hex(a[1], 0x40), vt: va(a[1].readPointer()), bt: bt(this.context)});
  },
});
for (const [name, fn] of [['0x263 a', 0x140dda620], ['0x263 b', 0x14027b040]])
  Interceptor.attach(at(fn), {
    onEnter(a) { send({t: Date.now(), recv: name, a0: va(a[0]), a1: hex(a[1], 0x30), a2: a[2].toString(), bt: bt(this.context)}); },
    onLeave(rv) { send({recvDone: name, rv: rv.toString()}); },
  });
send('trace-currency-repeat loaded');
