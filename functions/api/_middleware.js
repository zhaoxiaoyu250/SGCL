// SGCL 好友后端 — Cloudflare Pages Function（挂载于 sgcl.pages.dev/api/*）
// 与 tools/sgcl-friend-worker/worker.js 逻辑一致，路由前缀改为 /api。
const ONLINE_TTL = 120_000;

const cors = {
  "Access-Control-Allow-Origin": "*",
  "Access-Control-Allow-Methods": "GET,POST,DELETE,OPTIONS",
  "Access-Control-Allow-Headers": "Content-Type",
};

function json(obj, status = 200) {
  return new Response(JSON.stringify(obj), {
    status,
    headers: { "Content-Type": "application/json; charset=utf-8", ...cors },
  });
}

async function readBody(request) {
  try { return await request.json(); } catch { return {}; }
}

function randId() {
  return String(10000 + Math.floor(Math.random() * 90000));
}

async function handleRegister(env, body) {
  const key = String(body.key || "").slice(0, 128);
  const name = String(body.name || "").slice(0, 32);
  const type = String(body.type || "").slice(0, 16);
  if (!key || !name) return json({ error: "bad_request" }, 400);

  const uKey = "user:" + key;
  const existing = await env.FRIENDS.get(uKey, "json");
  if (existing && existing.id) {
    const rec = (await env.FRIENDS.get("id:" + existing.id, "json")) || {};
    rec.name = name; rec.type = type; rec.key = key;
    await env.FRIENDS.put("id:" + existing.id, JSON.stringify(rec), { expirationTtl: 60 * 86400 * 30 });
    return json({ id: existing.id });
  }

  for (let i = 0; i < 12; i++) {
    const id = randId();
    const taken = await env.FRIENDS.get("id:" + id, "json");
    if (!taken || Date.now() - (taken.lastSeen || 0) > 30 * 86400_000 || !taken.key) {
      await env.FRIENDS.put("id:" + id, JSON.stringify({ key, name, type, lastSeen: 0, online: 0 }), { expirationTtl: 60 * 86400 * 30 });
      await env.FRIENDS.put(uKey, JSON.stringify({ id, name, type }), { expirationTtl: 60 * 86400 * 90 });
      return json({ id });
    }
  }
  return json({ error: "no_id_available" }, 503);
}

async function handleBeat(env, body) {
  const key = String(body.key || "");
  const online = body.online ? 1 : 0;
  const u = await env.FRIENDS.get("user:" + key, "json");
  if (!u || !u.id) return json({ error: "not_registered" }, 404);
  const rec = (await env.FRIENDS.get("id:" + u.id, "json")) || { key, name: u.name, type: u.type };
  rec.lastSeen = Date.now(); rec.online = online;
  await env.FRIENDS.put("id:" + u.id, JSON.stringify(rec), { expirationTtl: 60 * 86400 * 30 });
  return json({ ok: true, id: u.id });
}

async function handleLookup(env, id) {
  const rec = await env.FRIENDS.get("id:" + id, "json");
  if (!rec || !rec.key) return json({ error: "not_found" }, 404);
  const active = Date.now() - (rec.lastSeen || 0) < ONLINE_TTL;
  return json({ name: rec.name, type: rec.type, online: active && rec.online === 1, active });
}

async function handleUnregister(env, body) {
  const key = String(body.key || "");
  const u = await env.FRIENDS.get("user:" + key, "json");
  if (u && u.id) await env.FRIENDS.delete("id:" + u.id);
  await env.FRIENDS.delete("user:" + key);
  return json({ ok: true });
}

async function handleRoomNew(env, body) {
  const key = String(body.key || "");
  const toId = String(body.toId || "").slice(0, 5);
  const u = await env.FRIENDS.get("user:" + key, "json");
  if (!u || !u.id) return json({ error: "not_registered" }, 404);
  if (!/^\d{5}$/.test(toId)) return json({ error: "bad_id" }, 400);
  const item = {
    fromId: u.id, fromName: u.name,
    ip: String(body.ip || "").slice(0, 64), port: Number(body.port) || 25565,
    desc: String(body.desc || "").slice(0, 64), ts: Date.now(),
  };
  const list = (await env.FRIENDS.get("inv:" + toId, "json")) || [];
  const kept = list.filter(x => Date.now() - x.ts < 600_000 && x.fromId !== item.fromId);
  kept.unshift(item);
  await env.FRIENDS.put("inv:" + toId, JSON.stringify(kept.slice(0, 10)), { expirationTtl: 60 * 60 * 2 });
  return json({ ok: true });
}

async function handleInvites(env, id) {
  const list = (await env.FRIENDS.get("inv:" + id, "json")) || [];
  const fresh = list.filter(x => Date.now() - x.ts < 600_000);
  return json({ invites: fresh });
}

async function handleInviteAck(env, body) {
  const id = String(body.id || "");
  const list = (await env.FRIENDS.get("inv:" + id, "json")) || [];
  const rest = list.filter(x => x.fromId !== String(body.fromId));
  await env.FRIENDS.put("inv:" + id, JSON.stringify(rest), { expirationTtl: 60 * 60 * 2 });
  return json({ ok: true });
}

export async function onRequest(context) {
  const { request, env } = context;
  const url = new URL(request.url);
  if (request.method === "OPTIONS") return new Response(null, { status: 204, headers: cors });
  const path = url.pathname.replace(/^\/api/, "") || "/";
  try {
    if (request.method === "POST" && path === "/register") return await handleRegister(env, await readBody(request));
    if (request.method === "POST" && path === "/beat") return await handleBeat(env, await readBody(request));
    if (request.method === "POST" && path === "/unregister") return await handleUnregister(env, await readBody(request));
    if (request.method === "POST" && path === "/room") return await handleRoomNew(env, await readBody(request));
    if (request.method === "POST" && path === "/invite/ack") return await handleInviteAck(env, await readBody(request));
    if (request.method === "GET" && path === "/lookup") return await handleLookup(env, url.searchParams.get("id") || "");
    if (request.method === "GET" && path === "/invites") return await handleInvites(env, url.searchParams.get("id") || "");
    return json({ error: "not_found" }, 404);
  } catch (e) {
    return json({ error: "internal", msg: String(e).slice(0, 200) }, 500);
  }
}
