export type Layer = { id: string; code: string; name: string };

export const layers = [
  { id: "db", code: "DB", name: "Databases" },
  { id: "pipe", code: "PIPE", name: "Data pipelines" },
  { id: "ai", code: "AI", name: "AI engineering" },
  { id: "ui", code: "UI", name: "Interface" },
  { id: "api", code: "API", name: "Protocols & APIs" },
  { id: "msg", code: "MSG", name: "Messaging" },
  { id: "pay", code: "PAY", name: "Payments" },
  { id: "num", code: "NUM", name: "Numerics" },
  { id: "os", code: "OS", name: "Kernel" },
] as const satisfies readonly Layer[];

export type LayerId = (typeof layers)[number]["id"];

type Link = { text: string; href: string };

// Private repositories and employer work have no href, so they can never render as links.
export type Proof =
  | { kind: "figure" | "employer" | "private" | "open"; text: string }
  | { kind: "merged"; text: string; href?: string; note?: Link }
  | { kind: "repo" | "repro" | "site" | "demo"; text: string; href: string }
  | { kind: "study"; caseStudy: string };

export type Project = {
  id: string;
  short: string;
  lang?: string;
  layers: LayerId[];
  title: string;
  meta: string;
  built: string;
  tags: string[];
  proofs: Proof[];
};

const GH = "https://github.com/";

export const projects: Project[] = [
  {
    id: "research",
    short: "Isolation research",
    lang: "Java · C#",
    layers: ["db"],
    title: "Database isolation testing",
    meta: "Northeastern Systems Research Group · 2023 – 2024 · Java, C#",
    built:
      "Deterministic generation of transaction schedules and validation of the observed histories against Serializable and Snapshot Isolation, run across relational, document and graph databases. I added the Dgraph and MariaDB integrations and a raw-operations interpreter for replaying schedules from a file.",
    tags: ["Java", "C#", "PostgreSQL", "MySQL", "MongoDB", "Dgraph"],
    proofs: [
      { kind: "figure", text: "More than 1 million transactions across more than 10 database engines." },
      { kind: "merged", text: "DatabaseTester: Dgraph integration, MariaDB integration, raw-ops interpreter." },
      { kind: "private", text: "The research group's repositories are private." },
      { kind: "study", caseStudy: "database-resilience" },
    ],
  },
  {
    id: "witness",
    short: "Witness lab",
    lang: "C# · TS",
    layers: ["db", "pay", "ui"],
    title: "payment-witness-lab: checking payment histories with Elle",
    meta: "Personal project · C#, PostgreSQL, Elle, React · pre-alpha",
    built:
      "Runs concurrent transfer workloads against PostgreSQL at three isolation levels, records every operation, and returns two independent verdicts: Elle's isolation-anomaly checker and payment invariants such as conservation of money. A witness view maps each dependency cycle, with labelled ww, wr and rw edges, back to the operations that formed it.",
    tags: ["C#", "ASP.NET Core", "PostgreSQL", "Elle", "React", "Docker"],
    proofs: [
      { kind: "open", text: "PR #20, naive read-modify-write at Read Committed over 10 seeds: final-state conservation failed in 10 of 10 runs." },
      { kind: "open", text: "Same PR: a golden fixture from a real Read Committed run that Elle reports as G-single-item against serializable." },
      { kind: "demo", text: "Isolation demo: a small version of the witness view", href: "#isolation" },
      { kind: "private", text: "payment-witness-lab is a private repository while pre-alpha." },
    ],
  },
  {
    id: "cdc",
    short: "CDC pipeline",
    lang: "Java",
    layers: ["db", "pipe", "msg"],
    title: "Event notifications from change data capture",
    meta: "Learning project · Java, Spring Boot, Kafka",
    built:
      "Database changes captured with Confluent CDC connectors into Kafka, then Spring Boot consumers classify success and failure events and route notifications by subscription, with no polling of the application's workflow tables.",
    tags: ["Java", "Spring Boot", "Kafka", "Confluent"],
    proofs: [
      { kind: "repo", text: "kafka-confluent-CDC-project", href: GH + "jayaraman-venkatesan/kafka-confluent-CDC-project" },
      { kind: "study", caseStudy: "event-notification-system" },
    ],
  },
  {
    id: "supplytrace",
    short: "SupplyTrace",
    lang: "Python",
    layers: ["pipe", "ui"],
    title: "SupplyTrace: shipment data pipelines for forced-labor research",
    meta: "Northeastern Supply Chain Datahub · Research Scientist · 2023 – 2024 · Python, Airflow, Slurm",
    built:
      "Scheduled Airflow and Slurm workflows prepare shipment evidence for PostgreSQL, separate from the web application's requests. I worked on entity resolution over a 10-million-row shipment dataset with Python pipelines and on geospatial analysis of shipments, and built the React and Django search and map views over a network of more than 100,000 companies.",
    tags: ["Python", "Airflow", "Slurm", "PostgreSQL", "Django", "React"],
    proofs: [
      { kind: "figure", text: "A 10-million-row shipment dataset; a network of more than 100,000 companies." },
      { kind: "site", text: "supplytrace.org", href: "https://supplytrace.org" },
      { kind: "study", caseStudy: "supplytrace" },
    ],
  },
  {
    id: "mcp",
    short: "MCP C# SDK",
    lang: "C#",
    layers: ["ai", "api"],
    title: "Model Context Protocol C# SDK: five merged pull requests",
    meta: "Upstream open source · C# · modelcontextprotocol/csharp-sdk",
    built:
      'Wire-level fixes and spec changes in the official SDK. A stateless HTTP server no longer advertises listChanged, since with no session it can never push the notification. Tool outputSchema may now be any JSON Schema 2020-12 document, which removed the {"result": …} envelope around non-object results. I also reproduced a stateless client that opens a GET stream the server must reject with 405.',
    tags: ["C#", ".NET", "JSON-RPC", "HTTP", "JSON Schema"],
    proofs: [
      { kind: "merged", text: "#1509: stateless transport stops advertising listChanged", href: GH + "modelcontextprotocol/csharp-sdk/pull/1509" },
      {
        kind: "merged",
        text: "#1568: relax outputSchema per SEP-2106",
        href: GH + "modelcontextprotocol/csharp-sdk/pull/1568",
        note: { text: "Wire output before and after: sep-2106-demo", href: GH + "jayaraman-venkatesan/sep-2106-demo" },
      },
      { kind: "merged", text: "#1528: drop charset=utf-8 from application/json", href: GH + "modelcontextprotocol/csharp-sdk/pull/1528" },
      { kind: "merged", text: "#1558: ResourceNotFound to InvalidParams per SEP-2164", href: GH + "modelcontextprotocol/csharp-sdk/pull/1558" },
      { kind: "merged", text: "#1613: application_type in Dynamic Client Registration", href: GH + "modelcontextprotocol/csharp-sdk/pull/1613" },
      { kind: "repro", text: "mcp-get-bug-repro: the unnecessary GET /mcp → 405", href: GH + "jayaraman-venkatesan/mcp-get-bug-repro" },
    ],
  },
  {
    id: "research-to-repo",
    short: "Research-to-Repo",
    layers: ["ai"],
    title: "Research-to-Repo: a Codex and GitHub workflow",
    meta: "Personal project · Codex, GitHub",
    built: "A document-driven Codex and GitHub workflow that turns research into reviewed, verified portfolio projects.",
    tags: ["Codex", "GitHub"],
    proofs: [{ kind: "private", text: "research-to-repo is a private repository." }],
  },
  {
    id: "natsdeck",
    short: "NatsDeck",
    lang: "TS",
    layers: ["ui", "msg"],
    title: "NatsDeck: a desktop and web GUI for NATS and JetStream",
    meta: "Personal project · TypeScript, Electron · unreleased: v1 built, v1.1 in review",
    built:
      "Subject explorer, streams, consumers, KV buckets, and in v1.1 live cluster health and NATS micro-service views. A busy subject can deliver tens of thousands of messages a second, so the backend counts every one but forwards at most 100 a second to the UI, which keeps the latest 10,000 in a virtual list. Read-only connections are enforced by the backend, not only the UI, and monitoring sends a fixed allowlist of read-only requests.",
    tags: ["TypeScript", "Electron", "NATS", "JetStream"],
    proofs: [
      { kind: "merged", text: "nats-ui #26: v1 desktop and web GUI" },
      { kind: "merged", text: "nats-ui #35: v1.1 cluster operations" },
      { kind: "private", text: "nats-ui is private until it moves into the public monorepo." },
    ],
  },
  {
    id: "sinkhorn",
    short: "Sinkhorn",
    lang: "C# · TS",
    layers: ["ui", "num"],
    title: "Sinkhorn: an optimal-transport library and the course built on it",
    meta: "Personal project · C#, TypeScript, React · sinkhorn-dotnet in development",
    built:
      "A C# library with Basic and LogDomain Sinkhorn solvers that keep POT 0.9.6.post1's update and stopping behavior. Every call passes a validation boundary that copies caller arrays, and every result reports its own provenance and an independent marginal-error check, including runs that ran out of iterations. Sinkhorn Lab is a six-chapter course whose browser calls that pinned library through an ASP.NET Core API; there is no second solver in TypeScript.",
    tags: ["C#", ".NET", "Numerics", "React", "Docker"],
    proofs: [
      { kind: "merged", text: "sinkhorn-dotnet #6: verified Basic and LogDomain library", href: GH + "jayaraman-venkatesan/sinkhorn-dotnet/pull/6" },
      { kind: "merged", text: "sinkhorn-lab #7: the interactive learning application", href: GH + "jayaraman-venkatesan/sinkhorn-lab/pull/7" },
      { kind: "repo", text: "sinkhorn-lab: run it with docker compose", href: GH + "jayaraman-venkatesan/sinkhorn-lab" },
    ],
  },
  {
    id: "uwm",
    short: "UWM platform",
    lang: "C#",
    layers: ["api", "msg", "pay"],
    title: "Payment, identity and event platforms at United Wholesale Mortgage",
    meta: "Employer · SDE III · 2024 – present · C#, .NET, Kafka, Kubernetes",
    built:
      "A feature-flagged payment service behind a provider-neutral boundary, with Stripe behind it, so callers do not depend on the provider. An edge authentication gateway, shared identity model and authorization SDK that downstream services adopted instead of each writing their own. Event-driven services on Kafka.",
    tags: ["C#", ".NET", "Stripe", "OIDC", "JWT", "Kafka", "Cosmos DB"],
    proofs: [
      { kind: "figure", text: "4–5K payment transactions a day, about $10M in monthly volume." },
      { kind: "employer", text: "No public code. Figures are from my résumé." },
      { kind: "study", caseStudy: "payment-platform" },
      { kind: "study", caseStudy: "enterprise-identity" },
    ],
  },
  {
    id: "gqlgen",
    short: "gqlgen",
    lang: "Go",
    layers: ["api"],
    title: "gqlgen: a size limit for WebSocket messages",
    meta: "Upstream open source · Go · 99designs/gqlgen",
    built:
      "The WebSocket transport had no cap on incoming message size, so many connections sending large, highly compressible payloads could exhaust a server. I added PayloadReadLimit with a 1 MB default, enforced through gorilla's SetReadLimit so oversized messages close the connection before they are processed. Setting it to 0 restores the old behavior.",
    tags: ["Go", "WebSocket", "GraphQL"],
    proofs: [
      { kind: "merged", text: "#4148: add PayloadReadLimit to the WebSocket transport", href: GH + "99designs/gqlgen/pull/4148" },
    ],
  },
  {
    id: "wiremock",
    short: "WireMock.Net",
    lang: "C#",
    layers: ["api"],
    title: "WireMock.Net: scenario timing and mapping control",
    meta: "Upstream open source · C# · wiremock/WireMock.Net",
    built:
      "Moved the scenario state change ahead of the global response delay, so a test that sends the next request during the delay already sees the new state. Added enabling and disabling individual mappings.",
    tags: ["C#", "HTTP", "Testing"],
    proofs: [
      { kind: "merged", text: "#1436: scenario state change before the response delay", href: GH + "wiremock/WireMock.Net/pull/1436" },
      { kind: "merged", text: "#1437: enable and disable mappings", href: GH + "wiremock/WireMock.Net/pull/1437" },
    ],
  },
  {
    id: "net",
    short: "TCP-like + BGP",
    lang: "Python",
    layers: ["api"],
    title: "A reliable transport over UDP, and a BGP router",
    meta: "Northeastern networks coursework · Python · built on course starter code",
    built:
      "Two course projects: something like TCP on top of UDP (sequencing, acknowledgement and retransmission), and a simple BGP router with its own forwarding table and IP address utilities.",
    tags: ["Python", "UDP", "BGP"],
    proofs: [
      { kind: "repo", text: "reliable-transport-protocol", href: GH + "jayaraman-venkatesan/reliable-transport-protocol" },
      { kind: "repo", text: "simple-bgp-router", href: GH + "jayaraman-venkatesan/simple-bgp-router" },
    ],
  },
  {
    id: "egos",
    short: "EGOS-2k+",
    lang: "C",
    layers: ["os"],
    title: "EGOS-2k+: extending a RISC-V teaching kernel",
    meta: "Personal project · C, RISC-V · about 3,000 lines",
    built:
      "Extended Cornell's EGOS-2000 with user-level threads, file-system support, page tables and a multilevel feedback queue scheduler.",
    tags: ["C", "RISC-V", "Virtual memory", "MLFQ"],
    proofs: [
      { kind: "repo", text: "EGOS-2k-plus", href: GH + "jayaraman-venkatesan/EGOS-2k-plus" },
      { kind: "study", caseStudy: "egos-2k-plus" },
    ],
  },
];

export const defaultProject = "mcp";

export const caseStudyHref = (id: string) => `/work/${id}/`;

// A filled dot means a visitor can open the evidence today.
export const hasPublicEvidence = (p: Project) =>
  p.proofs.some((proof) => "href" in proof && Boolean(proof.href?.startsWith("https://")));
