import { defineConfig, type HeadConfig } from "vitepress";

const guideSidebar = [
  {
    text: "Start",
    items: [
      { text: "Overview", link: "/guide/" },
      { text: "Key Vault Auto-Renewal", link: "/guide/key-vault-auto-renewal" },
      { text: "Getting Started", link: "/guide/getting-started" }
    ]
  },
  {
    text: "Deploy",
    items: [
      { text: "Deployment", link: "/guide/deployment" },
      { text: "Migrating from v4 to v5", link: "/guide/migration-v5" }
    ]
  },
  {
    text: "Configure",
    items: [
      { text: "DNS Providers", link: "/guide/dns-providers" },
      { text: "Certificate Authorities", link: "/guide/certificate-authorities" }
    ]
  },
  {
    text: "Integrations",
    items: [
      { text: "Azure Service Overview", link: "/guide/service-integration" },
      { text: "Application Gateway", link: "/guide/integrations/application-gateway" },
      { text: "Front Door", link: "/guide/integrations/front-door" }
    ]
  },
  {
    text: "Operate",
    items: [
      { text: "Dashboard", link: "/guide/dashboard" },
      { text: "Migrating to P-384", link: "/guide/migration-p384" },
      { text: "Operations", link: "/guide/operations" },
      { text: "Shorter Certificate Lifetimes", link: "/guide/certificate-lifetimes" },
      { text: "Troubleshooting", link: "/guide/troubleshooting" },
      { text: "FAQ", link: "/guide/faq" },
      { text: "Support", link: "/guide/support" }
    ]
  },
  {
    text: "Reference",
    items: [
      { text: "Configuration", link: "/reference/configuration" },
      { text: "Architecture", link: "/reference/architecture" },
      { text: "HTTP API", link: "/reference/api" },
      { text: "CLI", link: "/reference/cli" },
      { text: "Security", link: "/reference/security" },
      { text: "DNS-PERSIST-01 (Not Yet Supported)", link: "/guide/dns-persist-01" }
    ]
  }
];

const hostname = "https://acmebot.dev";

// Tag builds publish the site, so their deployment links must use the templates from the same release.
const templateRef = process.env.GITHUB_REF_TYPE === "tag" ? process.env.GITHUB_REF_NAME! : "master";

const pinDeploymentTemplates = {
  name: "pin-deployment-templates",
  enforce: "pre" as const,
  transform(code: string, id: string) {
    if (!/\.(md|vue)$/.test(id)) return;
    return code.replace(/(polymind-inc(\/|%2F)acmebot\2)master(\2deploy\2)/g, (_, repository, _separator, directory) =>
      `${repository}${encodeURIComponent(templateRef)}${directory}`);
  }
};

export default defineConfig({
  lang: "en-US",
  title: "Acmebot",
  description: "Self-host open-source ACME certificate issuance and renewal in your Azure environment, store certificates in Key Vault, and connect them to Azure services.",
  lastUpdated: true,
  srcExclude: ["README.md"],
  cleanUrls: true,
  sitemap: {
    hostname
  },
  head: [
    ["link", { rel: "icon", href: "/favicon.ico", sizes: "32x32" }],
    ["link", { rel: "icon", href: "/logo.svg", type: "image/svg+xml" }],
    ["meta", { name: "theme-color", content: "#0078d4" }],
    ["meta", { property: "og:image", content: "https://acmebot.dev/images/ogp.png" }],
    ["meta", { property: "og:type", content: "website" }],
    ["meta", { name: "twitter:card", content: "summary_large_image" }]
  ],
  transformHead: ({ page, title, description }) => {
    const head: HeadConfig[] = [
      ["meta", { property: "og:title", content: title }],
      ["meta", { property: "og:description", content: description }]
    ];
    if (page !== "404.md") {
      // GitHub Pages serves both /page and /page.html, so point search engines at the clean URL.
      const path = page.replace(/(^|\/)index\.md$/, "$1").replace(/\.md$/, "");
      head.push(["link", { rel: "canonical", href: `${hostname}/${path}` }]);
    }
    return head;
  },
  vite: {
    plugins: [pinDeploymentTemplates]
  },
  themeConfig: {
    logo: "/logo.svg",
    nav: [
      { text: "Guide", link: "/guide/" },
      { text: "Reference", link: "/reference/configuration" },
      { text: "Deploy", link: "/guide/deployment" },
      { text: "Support", link: "/guide/support" },
      { text: "GitHub", link: "https://github.com/polymind-inc/acmebot" }
    ],
    sidebar: {
      "/guide/": guideSidebar,
      "/reference/": guideSidebar
    },
    socialLinks: [
      { icon: "github", link: "https://github.com/polymind-inc/acmebot" }
    ],
    search: {
      provider: "local"
    },
    editLink: {
      pattern: "https://github.com/polymind-inc/acmebot/edit/master/docs/:path",
      text: "Edit this page on GitHub"
    },
    footer: {
      message: "Released under the Apache License 2.0.",
      copyright: "Copyright (c) 2026 Polymind Inc."
    }
  }
});
