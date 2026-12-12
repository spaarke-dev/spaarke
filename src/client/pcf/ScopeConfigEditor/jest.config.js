/**
 * Jest configuration for ScopeConfigEditor PCF
 *
 * @see https://jestjs.io/docs/configuration
 */
module.exports = {
    preset: "ts-jest",
    testEnvironment: "jsdom",
    roots: ["<rootDir>/ScopeConfigEditor"],
    testMatch: [
        "**/__tests__/**/*.test.{ts,tsx}",
        "**/*.test.{ts,tsx}",
    ],
    moduleNameMapper: {
        // Handle CSS imports
        "\\.(css|less|scss|sass)$": "identity-obj-proxy",
        // Mock CodeMirror modules (DOM-heavy, not suitable for unit tests)
        "@codemirror/(.*)": "<rootDir>/__mocks__/codemirrorMock.js",
        // The shared validator is import-free, so jest runs its source: the library's dist is ESM,
        // which this runner does not transform (#3094).
        "^@spaarke/ui-components/dist/utils/openAiSchemaValidator$":
            "<rootDir>/../../shared/Spaarke.UI.Components/src/utils/openAiSchemaValidator.ts",
    },
    setupFilesAfterEnv: ["<rootDir>/jest.setup.ts"],
    transform: {
        "^.+\\.tsx?$": ["ts-jest", {
            tsconfig: "tsconfig.json",
        }],
    },
    moduleFileExtensions: ["ts", "tsx", "js", "jsx", "json"],
    collectCoverageFrom: [
        "ScopeConfigEditor/**/*.{ts,tsx}",
        "!ScopeConfigEditor/**/*.d.ts",
        "!ScopeConfigEditor/generated/**",
        "!ScopeConfigEditor/index.ts",
    ],
    coverageThreshold: {
        global: {
            branches: 50,
            functions: 50,
            lines: 50,
            statements: 50,
        },
    },
    globals: {
        Xrm: {},
    },
};
