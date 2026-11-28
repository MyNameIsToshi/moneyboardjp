# anthropic-proxy

MoneyBoard API（Azure SWA マネージド Functions）から Anthropic API への中継プロキシ（Azure App Service・Node・issue #179）。

- 本番 SWA（East Asia＝香港）からの呼び出しは Anthropic の地域ブロック（403 `forbidden` / `Request not allowed`）に当たるため、**米国リージョン（West US 2）の App Service** から `https://api.anthropic.com` へ中継する。
- Cloudflare の網内（AI Gateway・Workers）を経由すると、Worker を米国に固定しても**元の送信元の地域が Anthropic 側へ引き継がれる**（`/cdn-cgi/trace` の `loc`）ため使えない。Cloudflare の外から呼ぶのが要点。
- URL パス先頭のトークンが App Service のアプリ設定 `PROXY_TOKEN` と一致したリクエストだけを中継し、それ以外は 404 を返す。トークンを除いたパス・クエリ・メソッド・本文と、許可リストのヘッダ（`x-api-key`・`anthropic-*`・`content-type` 等。`x-forwarded-for` 等の送信元 IP は渡さない）を転送し、上流のステータス・本文をそのまま返す。
- アプリ側は SWA アプリ設定 `Anthropic__BaseUrl` を `https://moneyboard-anthropic-proxy.azurewebsites.net/<PROXY_TOKEN>` にするだけ（コード変更なし）。**この URL はトークンを含むためシークレット扱い**。
- 経緯・判断は `docs/ARCHITECTURE.md` の Phase 4 節「ADR: Anthropic 呼び出しの中継」を参照。

## 構成

| リソース | 名前 | 備考 |
|---|---|---|
| App Service プラン | `moneyboard-proxy-plan` | Linux・**F1（無料）**・West US 2（East US は F1 のクォータが 0 だった） |
| Web App | `moneyboard-anthropic-proxy` | Node 24 LTS・HTTPS のみ・startup `node server.js`・FTP 無効 |
| アプリ設定 | `PROXY_TOKEN` / `SCM_DO_BUILD_DURING_DEPLOYMENT=false` | 依存パッケージなしのためビルド不要 |

F1 は 1 日 60 CPU 分の上限があり、アイドル後の初回はコールドスタートで数十秒かかることがある（家計簿の AI 機能の呼び出し頻度では十分）。

## テスト

```sh
node --test test/index.test.js
```

## デプロイ（コードを変えたとき）

`infra/anthropic-proxy/` で実行する。zip は `/` 区切りで作る（Windows PowerShell 5.1 の `Compress-Archive` は `\` 区切りになり Linux へのデプロイが 400 で失敗する）。

```sh
C:/Windows/System32/tar.exe -a -c -f proxy.zip server.js package.json src/proxy.js src/server.js
az webapp deploy --name moneyboard-anthropic-proxy --resource-group rg-moneyboard --src-path proxy.zip --type zip
```

疎通確認:
- `https://moneyboard-anthropic-proxy.azurewebsites.net/wrong/v1/models` → **404**
- `curl -s https://moneyboard-anthropic-proxy.azurewebsites.net/<トークン>/cdn-cgi/trace` の `loc=US` を確認（Anthropic 側から見た送信元の地域）

## トークンを替えるとき

App Service の `PROXY_TOKEN` と SWA の `Anthropic__BaseUrl` のトークン部分を同じ値に差し替える（片方だけの間は AI 呼び出しが 404 で失敗する）。トークンは英数字で生成する（例: `node -e "console.log(require('crypto').randomBytes(32).toString('hex'))"`）。
