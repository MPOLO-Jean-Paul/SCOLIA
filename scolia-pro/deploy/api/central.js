import { createClient } from "@libsql/client/web";
import { createHandler, readConfiguration, serviceUnavailable } from "../vercel-central/central.js";

let handler;

export default {
  async fetch(request) {
    if (!handler) {
      try {
        const { url, authToken, authKey, pairingKey } = readConfiguration(process.env);
        handler = createHandler(createClient({ url, authToken }), { authKey, pairingKey });
      } catch {
        return serviceUnavailable();
      }
    }
    return handler(request);
  },
};
