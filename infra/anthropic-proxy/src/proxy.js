// MoneyBoard API → Anthropic API の中継プロキシ（issue #179）の純粋ロジック。HTTP の配線は server.js。
// 本番 SWA(East Asia) からの呼び出しは Anthropic の地域ブロック(403 forbidden / "Request not allowed")に
// 当たるため、Cloudflare の外（Azure App Service・West US 2）から api.anthropic.com へ中継する。
// 踏み台化を防ぐため、URL パス先頭が PROXY_TOKEN と一致したリクエストだけを中継し、それ以外は 404。

export const UPSTREAM_ORIGIN = "https://api.anthropic.com";

// 上流へ渡すリクエストヘッダ（許可リスト）。App Service のフロントが付ける x-forwarded-for・x-client-ip・
// x-arr-* 等（呼び出し元＝香港の IP を含む）は渡さない。
const FORWARDED_REQUEST_HEADER = /^(x-api-key|anthropic-[a-z0-9-]+|content-type|accept|user-agent|x-stainless-[a-z0-9-]+|idempotency-key)$/i;

// 呼び出し元へ返さないレスポンスヘッダ。fetch が本文を解凍済みのため content-encoding/length は付け直させる。
const DROPPED_RESPONSE_HEADERS = new Set(["connection", "keep-alive", "transfer-encoding", "content-encoding", "content-length"]);

// 長さ以外の情報を比較時間から漏らさない文字列比較（API 側 IsAuthorizedSharedSecret と同じ方針）。
function timingSafeEqual(a, b) {
  if (a.length !== b.length) return false;
  let diff = 0;
  for (let i = 0; i < a.length; i++) diff |= a.charCodeAt(i) ^ b.charCodeAt(i);
  return diff === 0;
}

// リクエストのパス（"/<token>/v1/messages?x" 形式。絶対 URL も可）の先頭がトークンと一致すれば、
// トークンを除いたパス＋クエリで上流 URL を返す。一致しない・トークン未設定・URL として解釈できないなら null（＝404）。
// BaseUrl 末尾に / が付いていても上流が //v1/... にならないよう、トークン直後の連続スラッシュは 1 つに畳む。
export function resolveUpstreamUrl(requestUrl, token) {
  if (!token) return null;
  let url;
  try {
    url = new URL(requestUrl, "http://localhost");
  } catch {
    // "http://a:99999/" 等の不正な request-target。例外を投げるとハンドラ外でプロセスが落ちるため 404 扱い。
    return null;
  }
  const match = /^\/([^/]*)(\/.*)?$/.exec(url.pathname);
  if (!match || !timingSafeEqual(match[1], token)) return null;
  return UPSTREAM_ORIGIN + (match[2] ?? "/").replace(/^\/+/, "/") + url.search;
}

// Node の req.headers（小文字キーのオブジェクト）から上流へ渡すヘッダだけを抜き出す。
export function buildUpstreamHeaders(headers) {
  const out = {};
  for (const [name, value] of Object.entries(headers))
    if (value !== undefined && FORWARDED_REQUEST_HEADER.test(name)) out[name] = Array.isArray(value) ? value.join(", ") : value;
  return out;
}

// 上流のレスポンスヘッダ（Headers）から呼び出し元へ返すものを抜き出す。
// set-cookie は複数行を 1 つに潰さないよう配列で返す（Headers の反復は set-cookie を行ごとに返すため）。
export function buildResponseHeaders(headers) {
  const out = {};
  for (const [name, value] of headers) {
    if (DROPPED_RESPONSE_HEADERS.has(name)) continue;
    if (name === "set-cookie") out[name] = headers.getSetCookie();
    else out[name] = value;
  }
  return out;
}
