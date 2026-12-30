/**
 * The `@spaarke/ui-components` modules the IP Administration page imports, at their source, for the jest harness (jest.config.cjs maps
 * `@spaarke/ui-components` here so the library barrel, with its lexical / d3 / pdfjs graph, is never loaded). The component is the REAL one.
 */
export { ConfirmModal } from '../../../../client/shared/Spaarke.UI.Components/src/components/SprkModal/presets/ConfirmModal';
export { buildRegardingRecordUrl } from '../../../../client/shared/Spaarke.UI.Components/src/utils/safeRegardingRecordUrl';
