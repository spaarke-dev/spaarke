// Code Page build config from the shared factory - see ../vite.wizard.shared.ts
//
// @spaarke/ui-components and @spaarke/auth come from their built dist/ in this page's node_modules (sharedLibsFromSource: false).
// messaging-communication-app-r4 task 013: @spaarke/communication-components has no dist (its package.json `main` is
// `./src/index.ts`), so it is bundled from source: aliased to its source folder and listed in `extraSourceDirs`, so its bare
// imports resolve from this page's node_modules and its TSX goes through the React plugin. `dedupe` keeps exactly one copy of
// React, Fluent, @spaarke/auth (the SAME module instance as the page's auth bootstrap) and @spaarke/ui-components.
import path from "path";
import { fileURLToPath } from "url";
import { createCodePageViteConfig, SINGLE_COPY_DEDUPE } from "../vite.wizard.shared";

const pageDir = path.dirname(fileURLToPath(import.meta.url));
const communicationComponentsSrc = path.resolve(pageDir, "../../client/shared/Spaarke.Communication.Components/src");

export default createCodePageViteConfig(pageDir, {
  sharedLibsFromSource: false,
  extraSourceDirs: [communicationComponentsSrc],
  aliases: { "@spaarke/communication-components": communicationComponentsSrc },
  dedupe: [...SINGLE_COPY_DEDUPE, "@spaarke/auth", "@spaarke/ui-components"],
});
