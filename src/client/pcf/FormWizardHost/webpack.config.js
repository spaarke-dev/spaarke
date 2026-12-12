// FormWizardHost — custom webpack config merged on top of pcf-scripts defaults.
//
// Copied from the spike A host (projects/spaarke-mda-darkmode-theme-r3/notes/spikes/spike-a/host/webpack.config.js),
// which took it from src/client/pcf/CommunicationActions/webpack.config.js:
//   - `react/jsx-runtime` aliases: the shared EmailComposer (Lexical) and @griffel/react import
//     `react/jsx-runtime`; without the exact-match alias webpack resolves it from
//     Spaarke.UI.Components/node_modules/react (React 19), whose elements React 16/17 rejects
//     (pcfBundleReactRuntime.guard.test.ts, ontology task 183).
//   - `fullySpecified: false` for ESM vendor files.
//   - react-icons marked side-effect-free for tree-shaking.
// No pdfjs-dist / mammoth stubs: the control imports `dist/` deep paths only, never the main barrel
// (spike A host/README.md: pdfjs / mammoth 0 hits in the bundle).
const path = require('path');

module.exports = {
  optimization: {
    usedExports: true,
    sideEffects: true,
    innerGraph: true,
    providedExports: true,
  },
  resolve: {
    alias: {
      'react/jsx-runtime$': path.resolve(__dirname, 'node_modules/react/jsx-runtime.js'),
      'react/jsx-dev-runtime$': path.resolve(__dirname, 'node_modules/react/jsx-dev-runtime.js'),
    },
  },
  module: {
    rules: [
      {
        test: /\.m?js$/,
        resolve: { fullySpecified: false },
      },
      {
        test: /[\\/]node_modules[\\/]@fluentui[\\/]react-icons[\\/]/,
        sideEffects: false,
      },
    ],
  },
};
