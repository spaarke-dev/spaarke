// Spike A host — custom webpack config merged on top of pcf-scripts defaults.
//
// Base: src/client/pcf/MatterHeader/webpack.config.js (react-icons tree-shaking).
// Plus the two pieces the shared wizard path needs, copied from
// src/client/pcf/SemanticSearchControl/webpack.config.js and
// src/client/pcf/CommunicationActions/webpack.config.js:
//   - `react/jsx-runtime` aliases: the shared EmailComposer (Lexical) and @griffel/react import
//     `react/jsx-runtime`; without the exact-match alias webpack resolves it from
//     Spaarke.UI.Components/node_modules/react (React 19), whose elements React 16 rejects.
//   - `fullySpecified: false` for ESM vendor files.
// Stubs for pdfjs-dist / mammoth are added below ONLY if the build needs them (recorded in the spike note).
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
        // Mark @fluentui/react-icons as side-effect-free for tree-shaking
        test: /[\\/]node_modules[\\/]@fluentui[\\/]react-icons[\\/]/,
        sideEffects: false,
      },
    ],
  },
};
