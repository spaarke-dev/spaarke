/**
 * Type-only stand-ins for two modules the shared library's chat attachment hook loads at runtime
 * (Spaarke.UI.Components SprkChat/hooks/useChatFileAttachment.ts). The Create wizards' types reach that file through
 * SprkChat/types.ts, so `tsc` must resolve them, but this widget never runs that code and does not install them:
 * nothing from either module is bundled (the built page is checked by widgetSurface.test.ts).
 */
declare module 'pdfjs-dist';
declare module 'mammoth';
