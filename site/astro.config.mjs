import sitemap from "@astrojs/sitemap";
import { defineConfig } from "astro/config";

export default defineConfig({
  site: "https://jayaraman-venkatesan.github.io",
  output: "static",
  trailingSlash: "always",
  integrations: [sitemap()],
});
