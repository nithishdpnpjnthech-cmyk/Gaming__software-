import { readFile } from "node:fs/promises";
import { transformWithEsbuild, type Plugin } from "vite";

const componentQuery = "?component";

export function brandLogoPlugin(): Plugin {
  return {
    name: "gcms-brand-logo",
    enforce: "pre",
    async load(id) {
      if (!id.endsWith("/shared-ui/assets/gcms-logo.svg" + componentQuery))
        return;

      const svg = await readFile(id.slice(0, -componentQuery.length), "utf8");
      const jsx = svg
        .replace("<svg ", "<svg {...props} ")
        .replaceAll("stroke-linecap=", "strokeLinecap=")
        .replaceAll("stroke-width=", "strokeWidth=");
      return transformWithEsbuild(
        `export default function GcmsLogo(props) { return (${jsx}); }`,
        id,
        { loader: "jsx", jsx: "automatic" },
      );
    },
  };
}
