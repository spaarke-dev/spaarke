# Notice for word-add-in-r1 (2026-12-08) — not delivered; relay by hand

The cross-session message expired unapproved: the two sessions run in different permission modes.

1. **Planned change** (owner approved 2026-12-08; uac-r2 decided it). When a message attachment's source document is Restricted, or under a Restricted parent, the copy `sprk_document` that `MessageAttachmentMaterializer` creates is given its own Access Permission = Restricted in the same create. `DecideNewDocumentAccessPermissionAsync` then stores max(own, inherited). The edit is limited to passing that one own value into the create; filing, the source type, the classifier and the 158 helper are unchanged. It ships in r4's 004+005 PR, which merges after #3880 is on master.
   - **Question:** does #3880's create block already set the Access Permission column, or would you rather add the parameter yourself (for example `ownAccessPermission` on `MaterializeAsync`)?
2. **#3924** (yours): `MaterializeAsync` has no compensation between the SPE upload, the `sprk_document` create and the link-row create. If the link-row create throws, the document is orphaned and the send reports `ATTACHMENT_NOT_STORED`; a resend duplicates the file.
