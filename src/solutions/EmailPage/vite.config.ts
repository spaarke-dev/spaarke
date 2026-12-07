// Code Page build config from the shared factory - see ../vite.wizard.shared.ts
// Same shape as CommunicationReconciliation: the shared Communication components are bundled from source.
import path from "path";
import { fileURLToPath } from "url";
import { createCodePageViteConfig, sharedLibSrc, SINGLE_COPY_DEDUPE } from "../vite.wizard.shared";

const communication = sharedLibSrc("Spaarke.Communication.Components");

export default createCodePageViteConfig(path.dirname(fileURLToPath(import.meta.url)), {
  extraSourceDirs: [communication],
  aliases: { "@spaarke/communication-components": communication },
  dedupe: SINGLE_COPY_DEDUPE,
  // Handle CJS modules from shared library dependencies
  commonjsMixedEsModules: true,
});
