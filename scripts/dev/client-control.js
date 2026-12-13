// Local development RPC for the copied standalone 3.29.3c client. Loaded by client_control.py.
// Commands run inside the existing state-stack update, after its transition guard is entered.
// No input simulation, screen coordinates, credential persistence, or executable patching.
'use strict';
const module = Process.getModuleByName('Game.patched.exe');
const at = va => module.base.add(ptr(va).sub(ptr('0x140000000')));
// A global's address, read from an instruction that uses it. Data moves between client builds whose code does not
// (Agents/docs/re/tooling.md section 11), so a fixed data address fits one build only. `pattern` is the instruction and
// the bytes after it in hex, with ???????? for its RIP-relative displacement, which must end the instruction.
function globalAt(name, va, pattern) {
  const p = at(va), gap = pattern.indexOf('?') / 2;
  const actual = Array.from(new Uint8Array(p.readByteArray(pattern.length / 2)))
    .map(x => x.toString(16).padStart(2, '0')).join('');
  if (![...pattern].every((c, i) => c === '?' || c === actual[i])) {
    throw new Error(`Unsupported client: ${name} code differs from 3.29.3c`);
  }
  return p.add(gap + 4).add(p.add(gap).readS32());
}
// The version the executable names itself (" tags/3.29.3d", lea rax at the crash uploader's command line).
const BUILD = globalAt('version tag', '0x140df56c3', '488d05????????488944246048c7442468').readCString().trim().replace(/^tags\//, '');
// LECE 1.6.0 puts inline hooks on the entries of write and instanceSend, so on 3.29.3d these two are checked past the
// prologue (+0x10), like createCharacter. 3.29.3c (the release and the 3.29.3.5 hotfix, which reports the same tag)
// keeps the entry check: no 3.29.3c executable was read, and its signatures are only checked against bytes read.
const pastPrologue = BUILD === '3.29.3d';
const specs = {
  frame: ['0x141528fbf', '488b5d284883eb10483b5d200f848800'],
  connect: ['0x142144340', '48895c2408488974241055574156488d'],
  login: ['0x142145360', '48895c24084889742410555741544156'],
  play: ['0x142147040', '48895c240848896c2410488974241857'],
  write: pastPrologue ? ['0x140dfa000', '4883ec40488db980020000498bf0488b', 0x10]
    : ['0x140dfa000', '48895c240848896c2410488974241857'],
  flush: ['0x140dfa160', '48895c24104889742418555741544156'],
  logout: ['0x140d0f770', '48895c24104889742418555741554156'],
  push: ['0x1415284c0', '48895c240848896c2410488974241857'],
  dispatch: ['0x142145ae0', '48895c24084c89442418555657415441'],
  loginWriter: ['0x142142fb0', '48895c241048896c2418488974242057'],
  assignText: ['0x140134a00', '48895c241048896c2418565741574883'],
  lifeTick: ['0x141e70730', '40534883ec3083b9a801000000488bd9'],
  poolUpdate: ['0x141e70550', '405341574883ec288b42204c8bfa448b'],
  // C->S 0x12 sender (login, name view, league view, unused r9, password view, start-state view); called by the
  // create screen's 0x140cf5e60 after it pushes state 11. Needs only the login object and its socket +0xdd0.
  // Check past the 16-byte prologue (+0x10) so an inline detour at entry (e.g. NativeMods) does not trip the guard.
  createCharacter: ['0x142146de0', '488d6c24b94881ece0000000498bc048', 0x10],
  // C->S 0x0c class 0x1435ca710 vtable slot 1 (message, socket): u16 id (+8), wstr (+0x10), u8 (+0x30); no flush.
  deleteWriter: ['0x141f9baf0', '48895c2410574883ec20488bf9488bda'],
  // The client's own instance send: guards the socket offsets lockedWrite copies from it (+0x240, +0x242, +0x248).
  instanceSend: pastPrologue ? ['0x1421752b0', '4883ec30488bf2488be9488bb988c200', 0x10]
    : ['0x1421752b0', '48895c241048896c2418488974242057'],
};
const addresses = {};
for (const [name, [va, expected, offset = 0]] of Object.entries(specs)) {
  const p = at(va);
  const actual = Array.from(new Uint8Array(p.add(offset).readByteArray(expected.length / 2)))
    .map(x => x.toString(16).padStart(2, '0')).join('');
  if (actual !== expected) throw new Error(`Unsupported client: ${name} code differs from 3.29.3c`);
  addresses[name] = p;
}
const native = (name, args, returns = 'void') => new NativeFunction(addresses[name], returns, args,
  { abi: 'win64', scheduling: 'cooperative' });
const connect = native('connect', ['pointer', 'pointer', 'pointer']);
const login = native('login', ['pointer', 'pointer', 'pointer', 'uint8', 'uint8']);
const play = native('play', ['pointer', 'pointer', 'uint32']);
const write = native('write', ['pointer', 'pointer', 'uint64'], 'pointer');
const flush = native('flush', ['pointer', 'uint32', 'uint8']);
const logout = native('logout', ['pointer']);
const push = native('push', ['pointer', 'pointer']);
const assignText = native('assignText', ['pointer', 'pointer', 'uint64'], 'pointer');
const createCharacter = native('createCharacter', ['pointer', 'pointer', 'pointer', 'uint32', 'pointer', 'pointer']);
const deleteWriter = native('deleteWriter', ['pointer', 'pointer']);
const kernel32 = Process.getModuleByName('kernel32.dll');
const acquireLock = new NativeFunction(kernel32.getExportByName('AcquireSRWLockExclusive'), 'void', ['pointer']);
const releaseLock = new NativeFunction(kernel32.getExportByName('ReleaseSRWLockExclusive'), 'void', ['pointer']);
// Writes to a socket's send buffer as the client's own instance send (0x1421752b0) does: it marks the socket as being
// written (+0x240) and, while another thread services the socket (+0x242), writes under the socket's SRW lock (+0x248),
// which the flush (0x140dfa160) takes too. The writer (0x140dfa000) itself does not lock: written without the lock, a
// message raced the network thread's flush and the client's cipher fell out of step with the server's for good (live
// 2026-10-30: right after the client's own 0x020a, every later message reached the Gateway as garbage).
function lockedWrite(socket, writeIt) {
  const threaded = socket.add(0x242).readU8() !== 0, lock = socket.add(0x248);
  socket.add(0x240).writeU8(1);
  if (threaded) acquireLock(lock);
  try { writeIt(); } finally { if (threaded) releaseLock(lock); socket.add(0x240).writeU8(0); }
}
// mov rax, [app] and mov rax, [state stack]: 0x1445d6fd8 and 0x1445d6fb0 in 3.29.3c, 0x10 higher in 3.29.3d.
const appGlobal = globalAt('application global', '0x1400f3b30', '488b05????????488907488b05');
const stackGlobal = globalAt('state stack global', '0x1400f29e3', '488b05????????488906488b05');
const deleteVtable = globalAt('delete message vtable', '0x140cfaff9', '488d05????????488945170f57c00f114527');
const app = () => appGlobal.readPointer();
const stack = () => stackGlobal.readPointer();
const loginObject = () => app().add(0x358).readPointer();
const instance = () => app().add(0x348).readPointer();
rpc.exports.identity = () => ({pid: Process.id, path: module.path, build: BUILD});
let lastLoginResult = null, lastCreateResult = null, lastDeleteResult = null;
// The party id from the last S->C 0xa9 invitation (a9 +0x68, +0x6d != 0); 0xab clears it.
let pendingPartyInvite = 0;
// The bridge's own create is waiting for its 0x13 result (createSent), then for the Play its successful create needs
// (createdAwaitingPlay): only that loading state is the one after a create. playSent: this script's Play went out (that
// loading state stays [7, 11] until the instance connection starts), so a second one is refused.
let createSent = false, createdAwaitingPlay = false, playSent = false;
// The loading state a create leaves: it replaces selection ([7, 11] live 2026-12-05), where a Play's own loading sits
// over selection ([.., 9, 11]) and an area load over the game state (4). A later bridge process, whose script never saw
// the create, still recognises it.
const createdLoading = s => s.screen === 'loading' && s.loginState === 3 && s.instanceState === 0
  && !s.states.includes(9) && !s.states.includes(4);
let credentials = null, loginSubmitted = false;
let life = null, resourceProbe = false;
const resourceUpdates = [];
const localLife = p => !p.isNull() && p.add(8).readPointer().add(0x88).readU32() === 0x1000;
function resources() {
  if (life === null || !localLife(life) || status().instanceState !== 3) return null;
  const pools = Object.fromEntries([['life',0x178],['mana',0x1c8],['es',0x210]].map(([name, offset]) => {
    const p=life.add(offset); return [name,{current:p.add(0x30).readS32(),fraction:p.add(0x28).readFloat()}];
  }));
  return {pools, updates:resourceUpdates.splice(0)};
}
function enableResources() {
  if (resourceProbe) return;
  resourceProbe=true;
  Interceptor.attach(addresses.lifeTick,{onEnter(args) {
    try {if(localLife(args[0])) life=args[0];} catch(_){life=null;}
  }});
  Interceptor.attach(addresses.poolUpdate,{onEnter(args) {
    try {
      const owner=args[0].add(8).readPointer(); if(!localLife(owner)) return;
      resourceUpdates.push({timeMs:Date.now(),pool:args[1].add(0x28).readU8(),current:args[1].add(0x20).readU32(),
        previousCurrent:args[0].add(0x30).readS32(),previousFraction:args[0].add(0x28).readFloat()});
      if(resourceUpdates.length>128) resourceUpdates.shift();
    } catch(_) {}
  }});
}
function text(s, wide = true) {
  const length = s.add(0x10).readU64().toNumber(), cap = s.add(0x18).readU64().toNumber();
  if (length > 4096) throw new Error('Invalid client string length');
  const data = cap > (wide ? 7 : 15) ? s.readPointer() : s;
  return length ? (wide ? data.readUtf16String(length) : data.readUtf8String(length)) : '';
}
function string(s, wide, keep) {
  const header = Memory.alloc(32), data = wide ? Memory.allocUtf16String(s) : Memory.allocUtf8String(s);
  const length = wide ? s.length : unescape(encodeURIComponent(s)).length;
  header.writePointer(data); header.add(0x10).writeU64(length);
  header.add(0x18).writeU64(Math.max(length, wide ? 8 : 16));
  keep.push(header, data); return header;
}
function view(s, keep) {
  // The {wchar_t *data, u64 length} view the login senders take (as Play's name argument).
  const data = Memory.allocUtf16String(s), v = Memory.alloc(16);
  v.writePointer(data); v.add(8).writeU64(s.length); keep.push(data, v); return v;
}
function loginText(value, what) {
  if (typeof value !== 'string' || value.length < 1 || value.length > 64 || value.includes('\0'))
    throw new Error(`Invalid ${what}`);
  return value;
}
function loginSocket() {
  const socket = loginObject().add(0xdd0).readPointer();
  if (socket.isNull()) throw new Error('Login connection has no socket');
  return socket;
}
// The current area's WorldAreas row is the world object's +0xb0 (world = instance +0xc278). Static evidence:
// the map overlay 0x1406b25f0 loads [[ui+0x328]+0xc278]+0xb0, shows its +0x8 (Name) as the area title and tests
// +0x14 (IsTown) and +0x1e4 (__col51); the delve gauge 0x140430780 tests the same row's +0x1e4 == 27. A WorldAreas row
// starts with the Id string pointer (+0x0) and has HASH16 at +0x2a (schema; 16-waypoints s.3 pin row +0x2a).
function currentArea(i) {
  try {
    const world = i.add(0xc278).readPointer();
    const row = world.isNull() ? world : world.add(0xb0).readPointer();
    if (row.isNull()) return {area: null, areaHash: null};
    const id = row.readPointer(), area = id.isNull() ? null : id.readUtf16String();
    return {area: area !== null && area.length <= 128 ? area : null, areaHash: row.add(0x2a).readU16()};
  } catch (_) { return {area: null, areaHash: null}; }
}
function characters() {
  const l = loginObject();
  if (l.isNull() || l.add(0xde8).readU32() !== 3) throw new Error('Not logged in');
  const begin = l.add(0xe68).readPointer(), end = l.add(0xe70).readPointer();
  const count = end.sub(begin).toInt32() / 0x50;
  if (!Number.isInteger(count) || count < 0 || count > 255) throw new Error('Invalid character vector');
  return Array.from({length: count}, (_, index) => {
    const p = begin.add(index * 0x50);
    return {index, name: text(p), league: text(p.add(0x20)), level: p.add(0x48).readU8(), classId: p.add(0x4a).readU8()};
  });
}
function status() {
  const a=app(),sm=stack();
  if(a.isNull() || sm.isNull()) return {pid:Process.id,build:BUILD,screen:'starting',states:[],loginState:0,instanceState:0};
  const l=a.add(0x358).readPointer(),i=a.add(0x348).readPointer();
  const begin = sm.add(0x20).readPointer(), end = sm.add(0x28).readPointer();
  const count = end.sub(begin).toInt32() / 16;
  if (!Number.isInteger(count) || count < 0 || count > 32) throw new Error('Invalid state stack');
  const states = Array.from({length: count}, (_, n) => begin.add(n * 16).readPointer().add(0x209).readU8());
  const loginState = l.isNull() ? 0 : l.add(0xde8).readU32();
  const instanceState = i.isNull() ? 0 : i.add(0xc3a0).readU32();
  return {pid: Process.id, build: BUILD, states, screen: ({4:'game',6:'login',7:'login',8:'creation',9:'characters',11:'loading'})[states.at(-1)] || 'other',
    loginState, instanceState,
    account: loginState === 3 ? text(l.add(0xe10)) : null,
    character: instanceState !== 3 ? null : text(l.add(0xdf0)),
    ...(instanceState === 3 ? currentArea(i) : {area: null, areaHash: null}),
    lastLoginResult, lastCreateResult, lastDeleteResult, loginSubmitted, partyInvite: pendingPartyInvite};
}
function state(id) {
  const sm = stack(), entry = sm.add(0x48 + id * 16);
  if (entry.readPointer().isNull()) throw new Error('Client state is not constructed yet');
  push(sm, entry);
}
function sendPacket(bytes, connection) {
  const p = Memory.alloc(bytes.length); p.writeByteArray(bytes);
  const socket = connection === 'login' ? loginObject().add(0xdd0).readPointer() : instance().add(0xc288).readPointer();
  if (socket.isNull()) throw new Error('Connection has no socket');
  lockedWrite(socket, () => write(socket, p, bytes.length)); flush(socket, 0, 0);
}
function execute(request) {
  const current = status(), keep = [];
  switch (request.op) {
    case 'status': return current;
    case 'resources':
      if(current.screen!=='game' || current.instanceState!==3) throw new Error('Resources require an active area');
      enableResources(); return resources();
    case 'characters': return {characters: characters()};
    case 'connect':
      if (current.screen !== 'login' || current.loginState !== 0) throw new Error('Connect requires a disconnected login screen');
      if (!Array.isArray(request.digest) || request.digest.length !== 32) throw new Error('Expected 32-byte digest');
      lastLoginResult = null;
      credentials = {account: request.account, digest: request.digest}; loginSubmitted = false;
      connect(loginObject(), string('127.0.0.1', true, keep), string(String(request.port), true, keep));
      return {submitted: true};
    case 'connectSaved':
      // The client's own login form (its remembered account and saved credential) goes out after the handshake.
      if (current.screen !== 'login' || current.loginState !== 0) throw new Error('Connect requires a disconnected login screen');
      lastLoginResult = null; credentials = null; loginSubmitted = false;
      connect(loginObject(), string('127.0.0.1', true, keep), string(String(request.port), true, keep));
      return {submitted: true};
    case 'login': {
      // Login's handshake listener may already have submitted the form in the same frame as the 0x02 reply.
      if (loginSubmitted) return {alreadySubmitted: true};
      if (current.screen !== 'login' || current.loginState !== 2) throw new Error('Login requires a completed local handshake');
      if (!credentials) throw new Error('No pending login');
      const digest = Memory.alloc(32); digest.writeByteArray(credentials.digest);
      login(loginObject(), string(credentials.account, false, keep), digest, 0, 0);
      digest.writeByteArray(new Uint8Array(32));
      return {submitted: true};
    }
    case 'play': {
      // A successful create leaves the client on the loading state (11), waiting for the Play its create screen sends
      // (01-login.md s.7): Play from there, without pushing the loading state again (createdLoading, once).
      // This script's own create needs no stack test (a create from the creation screen may keep 9 under it).
      const afterCreate = current.screen === 'loading' && current.loginState === 3 && current.instanceState === 0
        && (createdAwaitingPlay || createdLoading(current) && !playSent);
      if ((current.screen !== 'characters' && !afterCreate) || current.loginState !== 3) throw new Error('Play requires character selection');
      const chosen = characters().find(c => c.name === request.name);
      if (!chosen) throw new Error('Character not found in the client list');
      const data = Memory.allocUtf16String(chosen.name), view = Memory.alloc(16);
      view.writePointer(data); view.add(8).writeU64(chosen.name.length);
      // The Play callback sets the class on state 4, but pushes state 11 (the loading state), not state 4.
      // Loading installs the instance-assignment listener before it enters the in-game state.
      stack().add(0x88).readPointer().add(0xa48).writeU32(chosen.classId);
      createdAwaitingPlay = false; playSent = true;
      play(loginObject(), view, chosen.index); if (!afterCreate) state(11);
      return {submitted: true, character: chosen.name};
    }
    case 'create': {
      // The client's own 0x12 sender, without the create screen's state 11 push: no auto-Play follows the result.
      // An account without characters opens on the creation screen (state 8 over selection's 9): that is fine too.
      if (!(current.screen === 'characters' || current.states.at(-1) === 8 && current.states.includes(9)) || current.loginState !== 3)
        throw new Error('Create requires character selection or creation');
      const name = loginText(request.name, 'character name'), league = loginText(request.league, 'league');
      const startState = loginText(request.startState, 'start state');
      loginSocket(); lastCreateResult = null; createdAwaitingPlay = playSent = false; createSent = true;
      // Empty password view: the sender writes 32 zero bytes instead of the private league's SHA-256.
      createCharacter(loginObject(), view(name, keep), view(league, keep), 0, view('', keep), view(startState, keep));
      return {submitted: true};
    }
    case 'delete': {
      // The delete screen's sender (0x140cfaf60) needs that screen; its message class writer does not.
      if (current.screen !== 'characters' || current.loginState !== 3)
        throw new Error('Delete requires character selection');
      const name = loginText(request.name, 'character name'), socket = loginSocket();
      const message = Memory.alloc(0x38); keep.push(message);
      message.writePointer(deleteVtable); message.add(8).writeU16(0x0c);
      Memory.copy(message.add(0x10), string(name, true, keep), 0x20); message.add(0x30).writeU8(0);
      lastDeleteResult = null;
      lockedWrite(socket, () => deleteWriter(message, socket)); flush(socket, 0x15180, 0);  // as the delete screen's sender flushes
      return {submitted: true};
    }
    case 'select':
      if (current.screen === 'characters') return {alreadySelected: true};
      if (current.screen !== 'game' || current.instanceState !== 3) throw new Error('Not playing a character');
      playSent = false; sendPacket([0x01,0x53], 'instance'); return {submitted: true};
    case 'party:accept': {
      // C->S 0x95 (6 bytes): opcode + u32 BE party id. Explicit id for a known invite, else the captured 0xa9.
      const id = Number(request.party) || pendingPartyInvite;
      if (!id) throw new Error('No pending party invite');
      sendPacket([0x00,0x95,(id>>>24)&0xff,(id>>>16)&0xff,(id>>>8)&0xff,id&0xff],'instance');
      pendingPartyInvite = 0;
      return {submitted: true, party: id};
    }
    case 'logout':
      if (current.screen === 'game') throw new Error('Return to character selection before logging out');
      // Logging out under the loading state a create left keeps the client on that screen, connecting forever (live
      // 2026-12-05).
      if (createdLoading(current)) throw new Error('The client waits for the created character: character:play it first');
      createdAwaitingPlay = createSent = playSent = false;
      logout(stack().add(0xb8).readPointer()); return {submitted: true};
    case 'chat':
      if (current.screen !== 'game' || current.instanceState !== 3) throw new Error('Chat requires an active area');
      if (!Array.isArray(request.bytes) || request.bytes.length > 8192) throw new Error('Invalid chat message');
      sendPacket(request.bytes, 'instance'); return {submitted: true};
    case 'interaction': {
      if (current.screen !== 'game' || current.instanceState !== 3) throw new Error('Interaction requires an active area');
      const b=request.bytes, id=Array.isArray(b) && b.length>=2 ? b[0]*256+b[1] : -1;
      const lengths={0x24:12,0x54:3,0x1d4:3,0x18e:15,0x18f:11,0x192:10,0x195:2,0x196:4,0x25:16,0x28:13,0x29:2,0x2a:18,0x2f:17,0x30:16,0x4d:9,0x4e:5,0x58:10,0x71:18,0x70:6,0x82:3,0x85:2,0x88:15,0xe0:20,0x1ee:3,0x122:10,0x207:22,0xd8:5,0xe4:12,0xe5:12,0x297:3,0x298:3};
      if (!lengths[id] || b.length!==lengths[id])
        throw new Error('Unsupported interaction message');
      sendPacket(b,'instance'); return {submitted:true};
    }
    default: throw new Error('Unsupported operation');
  }
}
let pending = null;
// Main-loop frames since this script attached (the frame point runs once per frame on the main thread), for
// game:frames: the client's frame rate, e.g. the cheap preset's 10-fps cap (Agents/docs/dev/headless-client.md).
const frameCount = {frames: 0, since: Date.now(), last: {time: Date.now(), frames: 0}};
Interceptor.attach(addresses.frame, function () {
  frameCount.frames++;
  if (!pending) return;
  const work = pending; pending = null; clearTimeout(work.timer);
  // Do not let a one-shot caller detach while this native hook is still unwinding.
  try { const result=execute(work.request); setImmediate(()=>work.resolve(result)); }
  catch (e) { setImmediate(()=>work.reject(e)); }
});
Interceptor.attach(addresses.dispatch, {onEnter(args) {
  try {
    const message = args[2].readPointer();
    if (message.isNull()) return;
    // 0x04 (as before) and 0x0d (class 0x1435ca200, reader 0x141f991c0) keep the u16 result at +0x10;
    // 0x13's reader 0x1421a2240 stores its u16 result at +0x12 and the tracking bool at +0x10.
    const id = message.add(8).readU16();
    if (id === 0x04) lastLoginResult = message.add(0x10).readU16();
    else if (id === 0x13) {
      lastCreateResult = message.add(0x12).readU16();
      if (createSent) { createSent = false; createdAwaitingPlay = lastCreateResult === 0; }
    }
    else if (id === 0x0d) lastDeleteResult = message.add(0x10).readU16();
    else if (id === 0xa9) {
      // 28-player-trade.md 5: u32 party id at +0x68, +0x6d = 1 on an invitation.
      if (message.add(0x6d).readU8() !== 0) pendingPartyInvite = message.add(0x68).readU32();
    }
    else if (id === 0xab) pendingPartyInvite = 0;
  } catch (_) {}
}});
Interceptor.attach(addresses.loginWriter, {onEnter(args) {
  if (!credentials) return;
  // Substitute the requested credentials in the one outgoing native form submission. The ordinary handshake
  // callback can race the RPC caller; replacing this message prevents an earlier saved/empty password winning.
  const value = credentials; credentials = null;
  const data = Memory.allocUtf8String(value.account);
  assignText(args[0].add(0x10), data, unescape(encodeURIComponent(value.account)).length);
  args[0].add(0x34).writeByteArray(value.digest);
  // AccountLogin +0x95 selects saved-token verification. This request supplied a password digest instead.
  args[0].add(0x95).writeU8(0);
  value.digest.fill(0); loginSubmitted = true;
}});
rpc.exports.frames = () => {
  const now = Date.now(), {frames, last} = frameCount;
  const fps = (frames - last.frames) * 1000 / Math.max(1, now - last.time);
  frameCount.last = {time: now, frames};
  return {frames, seconds: Math.round((now - frameCount.since) / 100) / 10, fpsSinceLastCall: Math.round(fps * 10) / 10};
};
rpc.exports.command = request => new Promise((resolve, reject) => {
  if (pending) { reject(new Error('Another command is pending')); return; }
  pending = {request, resolve, reject, timer: setTimeout(() => {
    pending = null; reject(new Error('No client frame within 5 seconds; command cancelled'));
  }, 5000)};
});
