// Code Page build config from the shared factory - see ../vite.wizard.shared.ts
// (vite.review.config.ts, the dev-only render review, builds on this config.)
import path from "path";
import { fileURLToPath } from "url";
import { createCodePageViteConfig, SINGLE_COPY_DEDUPE } from "../vite.wizard.shared";

export default createCodePageViteConfig(path.dirname(fileURLToPath(import.meta.url)), {
  pinFluentToPage: false,
  dedupe: SINGLE_COPY_DEDUPE,
});
