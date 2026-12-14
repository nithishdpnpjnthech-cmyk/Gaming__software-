// Lint for the Admin frontend: typescript-eslint recommended + React hooks rules, plus a ban on console logging in app code
// (a logged axios error carries the bearer token).
import tseslint from "typescript-eslint";
import reactHooks from "eslint-plugin-react-hooks";

export default tseslint.config(
  { ignores: ["dist/**", "node_modules/**", "coverage/**"] },
  ...tseslint.configs.recommended,
  {
    files: ["src/**/*.{ts,tsx}", "AdminDashboard/src/**/*.{ts,tsx}", "shared-ui/src/**/*.{ts,tsx}"],
    plugins: { "react-hooks": reactHooks },
    rules: {
      "react-hooks/rules-of-hooks": "error",
      "react-hooks/exhaustive-deps": "warn",
      "no-console": "error",
      // A leading underscore marks a parameter kept for the signature on purpose.
      "@typescript-eslint/no-unused-vars": ["error", { argsIgnorePattern: "^_", varsIgnorePattern: "^_", caughtErrorsIgnorePattern: "^_" }],
    },
  },
  {
    files: ["**/*.test.{ts,tsx}", "**/__tests__/**", "**/test-fixtures/**", "**/test/**", "*.config.{js,ts}"],
    rules: { "no-console": "off", "@typescript-eslint/no-explicit-any": "off" },
  },
);
