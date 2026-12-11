// Load after common.js. A monster's FireStorm action (ActionTypes FireStorm, hash 0xc46b; Fire Fury's
// FemaleCannibalBossFireStorm): its constructor ends at 0x1412d5914 with vtable 0x1433bfc50 and reads
// firestorm_use_server_effects into +0x381. Its slot 0x538 (0x141d34510) reads fire_storm_fireball_delay_ms and the
// storm area; 0x141d35d30 and 0x141d372d0 are its fall helpers; slots 0xf8/0x118/0x130/0x250/0x300 are its own
// overrides. This counts, per storm action, every one of them that runs, and prints the counts each second.
// The vtable is data: compared by its release address (va), as data moves between builds.
const isStorm = a => { try { return va(a.readPointer()).startsWith('0x1433bfc50'); } catch (e) { return false; } };
const counts = new Map();
const bump = (a, name) => {
  const k = a.toString();
  if (!counts.has(k))
    counts.set(k, { serverEffects: a.add(0x381).readU8(), skill: '0x' + a.add(0x11a).readU16().toString(16) });
  const c = counts.get(k); c[name] = (c[name] || 0) + 1;
};
const hooks = { start538: '0x141d34510', fallA: '0x141d35d30', fallB: '0x141d372d0', s0f8: '0x141d34300',
  s118: '0x141d359b0', s130: '0x141d35f30', s250: '0x141d33de0', s300: '0x141d33f80' };
for (const [name, addr] of Object.entries(hooks))
  Interceptor.attach(at(addr), { onEnter(args) { if (isStorm(args[0])) bump(args[0], name); } });
setInterval(() => {
  if (counts.size === 0) return;
  send({ storms: Object.fromEntries(counts) });
  counts.clear();
}, 1000);
send('trace-monster-firestorm ready');
