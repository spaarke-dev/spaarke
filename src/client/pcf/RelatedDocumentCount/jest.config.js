/**
 * Jest configuration for RelatedDocumentCount PCF
 *
 * Uses React 16 compatible test libraries (per ADR-022).
 * @see https://jestjs.io/docs/configuration
 */
module.exports = {
    preset: "ts-jest",
    testEnvironment: "jsdom",
    roots: ["<rootDir>/RelatedDocumentCount"],
    testMatch: [
        "**/__tests__/**/*.test.{ts,tsx}",
        "**/*.test.{ts,tsx}",
    ],
    moduleNameMapper: {
        // Handle CSS imports (if any)
        "\\.(css|less|scss|sass)$": "identity-obj-proxy",
        // Deep shared-lib imports (`@spaarke/ui-components/dist/utils/themeStorage`, task 046) resolve to
        // compiled ESM that ts-jest does not transform; map them onto the shared TS source, as
        // SemanticSearchControl/jest.config.js does, and pin React to this PCF's React 16 copy.
        "^@spaarke/ui-components/dist/(.*)$": "<rootDir>/../../shared/Spaarke.UI.Components/src/$1",
        "^react$": "<rootDir>/node_modules/react",
        "^react-dom$": "<rootDir>/node_modules/react-dom",
        "^react/jsx-runtime$": "<rootDir>/node_modules/react/jsx-runtime",
    },
    setupFilesAfterEnv: ["<rootDir>/jest.setup.ts"],
    transform: {
        "^.+\\.tsx?$": ["ts-jest", {
            tsconfig: "tsconfig.test.json",
        }],
    },
    moduleFileExtensions: ["ts", "tsx", "js", "jsx", "json"],
    collectCoverageFrom: [
        "RelatedDocumentCount/**/*.{ts,tsx}",
        "!RelatedDocumentCount/**/*.d.ts",
        "!RelatedDocumentCount/generated/**",
        "!RelatedDocumentCount/index.ts",
        "!RelatedDocumentCount/types/**",
        "!RelatedDocumentCount/services/**",
    ],
    coverageThreshold: {
        global: {
            branches: 80,
            functions: 80,
            lines: 80,
            statements: 80,
        },
    },
    coverageReporters: ["text", "lcov"],
    // Mock platform libraries that are provided at runtime
    globals: {
        Xrm: {},
    },
};
