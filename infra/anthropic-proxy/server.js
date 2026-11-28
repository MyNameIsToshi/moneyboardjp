// App Service の起動エントリ（startup command: node server.js）。PORT は App Service が渡す。
import { createServer } from "./src/server.js";

createServer(process.env.PROXY_TOKEN).listen(process.env.PORT ?? 8080);
