/**
 * The Create wizards' `IUploadService` in the record-create widget (spaarkeai-mcp-bff-api-r3 task 029, FR-04, FR-04g).
 *
 * The widget uploads nothing. The files the user attached in Copilot are already staged with the draft; the wizard lists them as
 * added through `hostStagedFiles` (task 030), and `spaarke_commit_record_create` (task 026) saves them to the new record after the
 * create. So both methods refuse, without a tool call: a call here would be a second, unapproved save path. (Neither wizard calls it
 * today — `CreateProjectWizard` takes `uploadService` and ignores it, `CreateMatterWizard` has none — so this is the fail-closed answer
 * should one ever start to.)
 */
import type { IUploadService } from '@spaarke/ui-components/types/serviceInterfaces';

export const NO_UPLOAD_MESSAGE =
  'Files are not uploaded from the Copilot create window. The files attached in Copilot are saved with the record when you press Finish.';

export function createMcpUploadService(): IUploadService {
  return {
    uploadFile: () => Promise.reject(new Error(NO_UPLOAD_MESSAGE)),
    getContainerIdForEntity: () => Promise.reject(new Error(NO_UPLOAD_MESSAGE)),
  };
}
