import { configure } from "@testing-library/react";

// Pages load lazily. On a busy machine the first load in a parallel run can exceed the one-second default.
configure({ asyncUtilTimeout: 5000 });
import '@testing-library/jest-dom/vitest';
