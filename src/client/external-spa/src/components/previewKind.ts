/**
 * Which files the SPA previews inline: exactly PDF, PNG, JPEG, GIF and WebP (owner 2026-11-09; R4 task 022, FR-14). Shared by
 * the Document record's Preview (`record/sections/DocumentPreview.tsx`) and the Documents list, whose name click downloads a
 * file that has no preview instead of opening a record that could only say so (owner 2026-12-05). Kept in its own file:
 * DocumentPreview imports from DocumentLibrary, so DocumentLibrary cannot import from it.
 */

export type PreviewKind = { kind: 'pdf'; mime: 'application/pdf' } | { kind: 'image'; mime: string };

const PREVIEWABLE: Readonly<Record<string, PreviewKind>> = {
  pdf: { kind: 'pdf', mime: 'application/pdf' },
  png: { kind: 'image', mime: 'image/png' },
  jpg: { kind: 'image', mime: 'image/jpeg' },
  jpeg: { kind: 'image', mime: 'image/jpeg' },
  gif: { kind: 'image', mime: 'image/gif' },
  webp: { kind: 'image', mime: 'image/webp' },
};

/**
 * The lower-cased extension of a file name, without its dot; '' when the name has none. Only 1–5 letters or digits, not all
 * digits, count: a title such as "Smith v. Jones" or "Agreement v1.2" has a dot but no extension.
 */
export function extensionOf(name: string | null | undefined): string {
  const trimmed = (name ?? '').trim();
  const dot = trimmed.lastIndexOf('.');
  if (dot < 0) return '';
  const extension = trimmed.slice(dot + 1).toLowerCase();
  return /^[a-z0-9]{1,5}$/.test(extension) && !/^\d+$/.test(extension) ? extension : '';
}

/**
 * How a document previews, or null (Download only). `fileType` is the row's `sprk_filetype` (the BFF stores the upper-cased
 * extension without its dot: "PDF"); when it is blank or absent the extension of `name` decides. A `fileType` that is present
 * and not previewable (DOCX) is final: the name is not consulted then.
 */
export function previewKindOf(
  fileType: string | null | undefined,
  name: string | null | undefined
): PreviewKind | null {
  const fromType = (fileType ?? '').trim().replace(/^\./, '').toLowerCase();
  const extension = fromType || extensionOf(name);
  // Own-property lookup only: an extension such as "constructor" is not a type.
  return Object.prototype.hasOwnProperty.call(PREVIEWABLE, extension) ? PREVIEWABLE[extension] : null;
}

/**
 * True when a listed document's name says it is a file with no preview (it has an extension, and that extension is not
 * previewable): the list downloads it on a name click. A name with no extension says nothing, so it is not one of these
 * (the record opens and its Preview decides from `sprk_filetype`).
 */
export function isNonPreviewableFileName(name: string | null | undefined): boolean {
  return extensionOf(name) !== '' && previewKindOf(null, name) === null;
}
