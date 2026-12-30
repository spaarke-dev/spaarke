/**
 * Task 147 (spaarkeai-word-add-in-r1): the Outlook add-in runs in shared mailboxes and shared folders.
 *
 * Outlook shows an add-in on an item in a shared mailbox or a delegate's shared folder only when the package declares
 * the `Mailbox.SharedFolder` delegated permission (Microsoft Learn, "Enable shared folders and shared mailbox scenarios
 * in an Outlook add-in"). The unified manifest types the permission name as a free string, so a typo or a dropped
 * entry is invisible to schema validation; these tests pin it on the REAL package built from the source manifests.
 */

import * as fs from 'fs';
import * as path from 'path';

// eslint-disable-next-line @typescript-eslint/no-var-requires
const merge = require('../mergeUnifiedManifest');

const ROOT = path.resolve(__dirname, '..', '..');
const readJson = (relative: string) => JSON.parse(fs.readFileSync(path.join(ROOT, relative), 'utf8'));
const readXmlId = (relative: string): string =>
  /<Id>\s*([0-9a-fA-F-]{36})\s*<\/Id>/.exec(fs.readFileSync(path.join(ROOT, relative), 'utf8'))![1];
const readXmlPermissions = (relative: string): string =>
  /<Permissions>\s*([A-Za-z]+)\s*<\/Permissions>/.exec(fs.readFileSync(path.join(ROOT, relative), 'utf8'))![1];

// eslint-disable-next-line @typescript-eslint/no-explicit-any
type Json = any;

const build = (): Json =>
  merge.mergeUnifiedManifest(readJson('outlook/manifest.json'), readJson('word/manifest.json'), {
    appId: 'e68f3cb1-3702-4a58-8c02-972e7d1667eb',
    clientId: 'c1258e2d-1688-49d2-ac99-a7485ebd9995',
    version: '1.1.0',
    legacyXmlIds: { mail: readXmlId('outlook/outlook-manifest.xml'), document: readXmlId('word/word-manifest.xml') },
    legacyXmlPermissions: {
      mail: readXmlPermissions('outlook/outlook-manifest.xml'),
      document: readXmlPermissions('word/word-manifest.xml'),
    },
    assetExists: () => true,
  });

const permissionsOf = (manifest: Json): Array<{ name: string; type: string }> =>
  manifest.authorization.permissions.resourceSpecific;

describe('unified package: shared mailbox support (task 147)', () => {
  it('mergeUnifiedManifest_SourceManifests_GrantsMailboxSharedFolderDelegated', () => {
    expect(permissionsOf(build())).toContainEqual({ name: 'Mailbox.SharedFolder', type: 'Delegated' });
  });

  it('mergeUnifiedManifest_SourceManifests_KeepsTheItemAndDocumentPermissions', () => {
    const names = permissionsOf(build()).map(p => `${p.name}|${p.type}`);
    expect(names.sort()).toEqual(
      [
        'Document.ReadWrite.User|Delegated',
        'Mailbox.SharedFolder|Delegated',
        'MailboxItem.ReadWrite.User|Delegated',
      ].sort()
    );
  });

  it('mergeUnifiedManifest_SourceManifests_OutlookRuntimesStillRequireMailbox18', () => {
    const outlookRuntimes = build().extensions[0].runtimes.filter((r: Json) => r.requirements.scopes.includes('mail'));
    expect(outlookRuntimes.length).toBeGreaterThan(0);
    for (const runtime of outlookRuntimes) {
      expect(runtime.requirements.capabilities).toEqual([{ name: 'Mailbox', minVersion: '1.8' }]);
    }
  });

  it('deriveTestVariant_SourceManifests_CarriesMailboxSharedFolder', () => {
    const variant = merge.deriveTestVariant(build(), { appId: 'b490de25-d155-44cd-8825-6e125102dd84' });
    expect(permissionsOf(variant)).toContainEqual({ name: 'Mailbox.SharedFolder', type: 'Delegated' });
  });
});
