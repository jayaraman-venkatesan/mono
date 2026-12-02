export type ContributionLink = {
  label: string;
  href: string;
};

export type OpenSourceGroup = {
  project: string;
  owner: string;
  summary: string;
  featured?: boolean;
  links: ContributionLink[];
};

export type SelectedRepository = {
  name: string;
  summary: string;
  href: string;
};

export const openSourceGroups: OpenSourceGroup[] = [
  {
    project: "Model Context Protocol C# SDK",
    owner: "Model Context Protocol",
    featured: true,
    summary:
      "Keeping an official SDK aligned with evolving schema, authorization, error, and transport semantics.",
    links: [
      {
        label: "JSON Schema compliance",
        href: "https://github.com/modelcontextprotocol/csharp-sdk/pull/1568",
      },
      {
        label: "Dynamic client registration",
        href: "https://github.com/modelcontextprotocol/csharp-sdk/pull/1613",
      },
      {
        label: "Stateless transport capabilities",
        href: "https://github.com/modelcontextprotocol/csharp-sdk/pull/1509",
      },
    ],
  },
  {
    project: "gqlgen",
    owner: "99designs",
    summary:
      "Added a configurable WebSocket payload-read limit to close an unbounded-message denial-of-service path.",
    links: [
      {
        label: "WebSocket payload limit",
        href: "https://github.com/99designs/gqlgen/pull/4148",
      },
    ],
  },
  {
    project: "WireMock.Net",
    owner: "WireMock-Net",
    summary:
      "Added mapping controls and corrected scenario-state transitions during delayed responses.",
    links: [
      {
        label: "Mapping controls",
        href: "https://github.com/wiremock/WireMock.Net/pull/1437",
      },
      {
        label: "Scenario-state fix",
        href: "https://github.com/wiremock/WireMock.Net/pull/1436",
      },
    ],
  },
];

export const selectedRepositories: SelectedRepository[] = [
  {
    name: "Research-to-Repo",
    summary:
      "A document-driven Codex and GitHub workflow that turns research into reviewed, verified portfolio projects.",
    href: "https://github.com/jayaraman-venkatesan/research-to-repo",
  },
  {
    name: "EGOS-2k+",
    summary:
      "An extension of Cornell's compact RISC-V operating system exploring processes, system calls, and kernel internals.",
    href: "https://github.com/jayaraman-venkatesan/EGOS-2k-plus",
  },
];
