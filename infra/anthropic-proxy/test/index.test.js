import { test } from "node:test";
import assert from "node:assert/strict";
import http from "node:http";
import { resolveUpstreamUrl, buildUpstreamHeaders, buildResponseHeaders } from "../src/proxy.js";
import { createServer } from "../src/server.js";

const TOKEN = "abc123";

test("トークン一致: トークンを除いたパスとクエリで api.anthropic.com に向く", () => {
  assert.equal(
    resolveUpstreamUrl(`/${TOKEN}/v1/messages?beta=true`, TOKEN),
    "https://api.anthropic.com/v1/messages?beta=true");
});

test("トークンのみのパスは上流のルートに向く", () => {
  assert.equal(resolveUpstreamUrl(`/${TOKEN}`, TOKEN), "https://api.anthropic.com/");
});

test("トークン直後の連続スラッシュ（BaseUrl 末尾の / 付き）は 1 つに畳む", () => {
  assert.equal(
    resolveUpstreamUrl(`/${TOKEN}//v1/messages`, TOKEN),
    "https://api.anthropic.com/v1/messages");
});

test("トークン不一致・前方一致・トークン無しのパスは null", () => {
  assert.equal(resolveUpstreamUrl("/wrong/v1/messages", TOKEN), null);
  assert.equal(resolveUpstreamUrl(`/${TOKEN}x/v1/messages`, TOKEN), null);
  assert.equal(resolveUpstreamUrl("/v1/messages", TOKEN), null);
  assert.equal(resolveUpstreamUrl("/", TOKEN), null);
});

test("URL として解釈できない request-target は例外を投げず null", () => {
  assert.equal(resolveUpstreamUrl("http://a:99999/x", TOKEN), null);
});

test("PROXY_TOKEN 未設定なら常に null", () => {
  assert.equal(resolveUpstreamUrl("//v1/messages", undefined), null);
  assert.equal(resolveUpstreamUrl("//v1/messages", ""), null);
});

test("上流へは許可リストのヘッダだけ渡し、呼び出し元の IP・host 等は渡さない", () => {
  const out = buildUpstreamHeaders({
    "host": "proxy.azurewebsites.net",
    "x-forwarded-for": "203.0.113.1:5555",
    "x-client-ip": "203.0.113.1",
    "x-arr-log-id": "x",
    "client-ip": "203.0.113.1",
    "x-api-key": "sk-test",
    "anthropic-version": "2023-06-01",
    "anthropic-beta": "b1",
    "content-type": "application/json",
    "accept": "application/json",
    "user-agent": "sdk",
    "x-stainless-lang": "csharp",
    "idempotency-key": "k",
  });
  assert.deepEqual(Object.keys(out).sort(), [
    "accept", "anthropic-beta", "anthropic-version", "content-type", "idempotency-key",
    "user-agent", "x-api-key", "x-stainless-lang",
  ]);
});

test("呼び出し元へは hop-by-hop と content-encoding/length を除いて返す", () => {
  const out = buildResponseHeaders(new Headers({
    "content-type": "application/json",
    "content-encoding": "gzip",
    "content-length": "10",
    "request-id": "req_1",
  }));
  assert.deepEqual(out, { "content-type": "application/json", "request-id": "req_1" });
});

test("複数の set-cookie は 1 つに潰さず配列で返す", () => {
  const h = new Headers();
  h.append("set-cookie", "a=1");
  h.append("set-cookie", "b=2");
  assert.deepEqual(buildResponseHeaders(h), { "set-cookie": ["a=1", "b=2"] });
});

// テスト用 HTTP クライアント（fetch はモックするため node:http で叩く）。
function send(port, path, body) {
  return new Promise((resolve, reject) => {
    const req = http.request({ port, path, method: "POST", headers: { "x-api-key": "sk-test", "x-forwarded-for": "203.0.113.1" } }, (res) => {
      let text = "";
      res.on("data", (c) => (text += c)).on("end", () => resolve({ status: res.statusCode, text }));
    });
    req.on("error", reject);
    req.end(body);
  });
}

test("server: 不一致は 404 で上流へ転送しない／一致は上流の応答をそのまま返す", async (t) => {
  const calls = [];
  t.mock.method(globalThis, "fetch", async (url, init) => {
    let body = "";
    for await (const c of init.body) body += c;
    calls.push({ url, init, body });
    return new Response('{"error":"x"}', { status: 429 });
  });
  const server = createServer(TOKEN).listen(0);
  t.after(() => server.close());
  const { port } = server.address();

  const notFound = await send(port, "/wrong/v1/messages", "{}");
  assert.equal(notFound.status, 404);
  assert.equal(calls.length, 0);

  const res = await send(port, `/${TOKEN}/v1/messages`, '{"a":1}');
  assert.equal(res.status, 429);
  assert.equal(res.text, '{"error":"x"}');
  assert.equal(calls.length, 1);
  assert.equal(calls[0].url, "https://api.anthropic.com/v1/messages");
  assert.equal(calls[0].init.method, "POST");
  assert.equal(calls[0].init.headers["x-api-key"], "sk-test");
  assert.equal(calls[0].init.headers["x-forwarded-for"], undefined);
  assert.equal(calls[0].body, '{"a":1}');
});

test("server: 上流の本文が途中で切れてもプロセスは落ちず、呼び出し元の接続を閉じる", async (t) => {
  t.mock.method(globalThis, "fetch", async () => new Response(new ReadableStream({
    start(c) {
      c.enqueue(new TextEncoder().encode("partial"));
      setTimeout(() => c.error(new Error("upstream reset")), 20);
    },
  }), { status: 200 }));
  const server = createServer(TOKEN).listen(0);
  t.after(() => server.close());
  const { port } = server.address();

  const outcome = await new Promise((resolve) => {
    http.get({ port, path: `/${TOKEN}/v1/models` }, (res) => {
      res.on("data", () => {});
      res.on("end", () => resolve("end"));
      res.on("error", () => resolve("aborted"));
      res.on("aborted", () => resolve("aborted"));
    }).on("error", () => resolve("aborted"));
  });
  assert.equal(outcome, "aborted");
  assert.equal(server.listening, true);
});

test("server: 呼び出し元が応答前に切断したら上流への呼び出しを打ち切る", async (t) => {
  let signal;
  let started;
  const fetchStarted = new Promise((r) => (started = r));
  t.mock.method(globalThis, "fetch", (url, init) => {
    signal = init.signal;
    started();
    return new Promise((_, reject) => init.signal.addEventListener("abort", () => reject(init.signal.reason)));
  });
  const server = createServer(TOKEN).listen(0);
  t.after(() => server.close());
  const { port } = server.address();

  const req = http.get({ port, path: `/${TOKEN}/v1/models` });
  req.on("error", () => {});
  await fetchStarted;
  req.destroy();
  await new Promise((r) => (signal.aborted ? r() : signal.addEventListener("abort", r)));
  assert.equal(signal.aborted, true);
  assert.equal(server.listening, true);
});
