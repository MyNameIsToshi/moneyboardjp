// Anthropic 中継プロキシの HTTP 配線（Azure App Service・Node）。判定・変換は proxy.js。
import http from "node:http";
import { Readable, pipeline } from "node:stream";
import { resolveUpstreamUrl, buildUpstreamHeaders, buildResponseHeaders } from "./proxy.js";

export function createServer(token) {
  const server = http.createServer(async (req, res) => {
    const upstream = resolveUpstreamUrl(req.url, token);
    if (!upstream) {
      res.writeHead(404, { "content-type": "text/plain" }).end("Not Found");
      return;
    }
    // 呼び出し元（SWA の API）が応答前に切断したら上流への呼び出しも打ち切る（結果を捨てる呼び出しを続けない）。
    // 応答を返し終えた後の close では abort は何もしない。
    const abort = new AbortController();
    res.on("close", () => abort.abort());
    try {
      const hasBody = req.method !== "GET" && req.method !== "HEAD";
      const upstreamRes = await fetch(upstream, {
        method: req.method,
        headers: buildUpstreamHeaders(req.headers),
        body: hasBody ? req : undefined,
        duplex: hasBody ? "half" : undefined,
        redirect: "manual",
        signal: abort.signal,
      });
      // 上流のステータス・本文をそのまま（ストリームのまま）返す。pipe でなく pipeline にするのは、
      // 上流が途中で切れたときの 'error' を拾って（未処理だとプロセスが落ちる）呼び出し元の接続を閉じ、
      // 呼び出し元が先に切断したときは上流の本文読み取りも止めるため。
      res.writeHead(upstreamRes.status, buildResponseHeaders(upstreamRes.headers));
      if (upstreamRes.body)
        pipeline(Readable.fromWeb(upstreamRes.body), res, (err) => {
          if (err) console.error("proxy stream error", err);
        });
      else res.end();
    } catch (err) {
      if (abort.signal.aborted) return; // 呼び出し元の切断による打ち切り（返す相手がいない）
      console.error("proxy error", err);
      if (!res.headersSent) res.writeHead(502, { "content-type": "text/plain" });
      res.end();
    }
  });
  // App Service のフロントは Node への接続を使い回す。Node 既定の keep-alive 5 秒で先に閉じると、閉じかけた接続へ
  // 送られた要求が断続的に 502 になりうるため、Azure の負荷分散の既定アイドル（4 分）より長く保つ。
  // headersTimeout は keepAliveTimeout より長くする（逆だと keep-alive 中の接続がヘッダ待ちで切られる）。
  server.keepAliveTimeout = 241_000;
  server.headersTimeout = 242_000;
  return server;
}
