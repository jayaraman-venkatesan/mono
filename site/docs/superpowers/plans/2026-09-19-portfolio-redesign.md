# Portfolio Redesign Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (- [ ]) syntax for tracking.

**Goal:** Replace the current Next.js portfolio with an editable Astro 7 static site that presents Jayaraman as a systems-and-product engineer through recruiter-friendly case studies, experience, curated open-source work, writing, and contact content.

**Architecture:** Astro statically renders a homepage, work index, case-study pages, writing index, article pages, compatibility redirects, and a custom 404 page. Markdown content collections hold case studies and writing; small typed data modules hold site identity, experience, education, and explicitly reviewed open-source links. Plain CSS provides the approved warm editorial system and a tiny browser script adds progressive reveal motion.

**Tech Stack:** Astro 7.3.3, Node.js 22.12.0 or newer, TypeScript strict mode, Markdown content collections, plain CSS, Vitest, Playwright, axe-core, Linkinator, GitHub Pages

**Spec:** docs/superpowers/specs/2026-09-19-portfolio-redesign-design.md

## Global Constraints

- Execute in an isolated worktree created from origin/main of jayaraman-venkatesan/jayaraman-venkatesan.github.io; use branch codex/portfolio-redesign.
- Copy the approved spec and this plan into that worktree before Task 1 so both documents travel with the implementation.
- Use Node.js 22.12.0 or newer locally and Node.js 24 in GitHub Actions.
- Use Astro 7.3.3 and commit package-lock.json.
- Keep the deployment target https://jayaraman-venkatesan.github.io with no base path.
- Use only public, résumé-level employer information; do not add internal names, private screenshots, private diagrams, or unpublished implementation detail.
- Use the approved palette roles: #F5F1E9 background, #18221D ink, #9F3F2B accent, #FFF8EE surface, and #5A645D secondary text.
- Use a light-first theme with no theme toggle.
- Metrics remain supporting prose or understated evidence callouts; never render animated counters or dashboard-style metric tiles.
- Motion must respect prefers-reduced-motion and must not block reading or interaction.
- Do not add a CMS, analytics, a contact-form backend, a heavy animation library, or client-side framework components.
- Do not fetch GitHub data at build time or in the browser. Keep the reviewed contribution and repository links explicit in typed data.
- Do not render repository counts, contribution graphs, star counts, language percentages, or animated contribution metrics.
- Do not present forks, coursework, tutorials, CRUD samples, or bug-reproduction repositories as portfolio projects.
- Preserve the existing portrait, résumé, thesis PDF, and useful public image assets.
- Every task ends with its listed verification and commit before the next task begins.

## File Map

### Project and tooling

- package.json — scripts, runtime constraints, and Astro/test dependencies.
- package-lock.json — reproducible npm dependency graph.
- .nvmrc — Node.js 22.12.0 local version floor.
- astro.config.mjs — canonical site URL, sitemap integration, static output, trailing-slash policy.
- tsconfig.json — Astro strict TypeScript configuration and path aliases.
- playwright.config.ts — production-preview browser test configuration.
- .github/workflows/pages.yml — build, test, artifact upload, and GitHub Pages deployment.

### Content and data

- src/content.config.ts — validated case-study and writing collection schemas.
- src/content/case-studies/*.md — four featured stories and five archived public projects.
- src/content/writing/*.md — seven migrated technical and personal entries.
- src/data/site.ts — identity, positioning, navigation, social/contact links, and résumé path.
- src/data/experience.ts — chronological employment and research history.
- src/data/education.ts — Northeastern and Madras Institute of Technology records.
- src/data/openSource.ts — reviewed upstream contribution groups and selected owned repositories.
- src/lib/content.ts — published/featured sorting helpers.
- src/lib/content.test.ts — unit tests for publication and sorting behavior.

### Layout and visual system

- src/styles/global.css — reset, tokens, typography, layout utilities, focus, motion, and responsive rules.
- src/layouts/BaseLayout.astro — document metadata, canonical URL, skip link, header, footer, and reveal bootstrap.
- src/layouts/ContentLayout.astro — shared long-form case-study/article shell.
- src/components/SiteHeader.astro — primary navigation and compact mobile behavior.
- src/components/SiteFooter.astro — contact and source links.
- src/components/Hero.astro — approved positioning, portrait, and calls to action.
- src/components/SectionHeading.astro — consistent section titles and optional eyebrow.
- src/components/CaseStudyCard.astro — featured and archive card variants.
- src/components/ExperienceList.astro — compact career progression.
- src/components/OpenSourceSection.astro — upstream contribution groups and selected-repository shelf.
- src/components/WritingCard.astro — technical-writing and personal-note variants.
- src/components/AboutSection.astro — biography, education, and focused strengths.
- src/components/ContactSection.astro — email, LinkedIn, GitHub, and résumé actions.
- src/components/Reveal.astro — progressive enhancement wrapper for intersection reveals.

### Routes and tests

- src/pages/index.astro — recruiter-first homepage.
- src/pages/work/index.astro — complete engineering-work archive.
- src/pages/work/[id].astro — generated case-study pages.
- src/pages/writing/index.astro — writing archive.
- src/pages/writing/[id].astro — generated article pages.
- src/pages/404.astro — custom not-found page.
- src/pages/Blog/index.astro — compatibility redirect to /writing/.
- src/pages/education/index.astro — compatibility redirect to /#about.
- src/pages/work-experience/index.astro — compatibility redirect to /#experience.
- src/pages/academic-projects/index.astro — compatibility redirect to /work/.
- src/components/RedirectPage.astro — accessible static redirect document.
- public/og/home.svg — deterministic social preview artwork.
- public/robots.txt — crawler policy and sitemap URL.
- tests/home.spec.ts — homepage content, navigation, keyboard, and reduced-motion checks.
- tests/routes.spec.ts — generated routes, compatibility pages, metadata, and 404 checks.
- README.md — editing, development, build, and deployment instructions.

---

### Task 1: Migrate the repository shell from Next.js to Astro

**Files:**
- Replace: package.json
- Replace: package-lock.json
- Create: .nvmrc
- Create: astro.config.mjs
- Replace: tsconfig.json
- Remove: next.config.js
- Remove: postcss.config.js
- Remove: tailwind.config.ts
- Remove: src/app/
- Create: src/pages/index.astro
- Create: src/styles/global.css
- Replace: .github/workflows/nextjs.yml with .github/workflows/pages.yml

**Interfaces:**
- Consumes: existing public/ assets and the GitHub Pages repository root.
- Produces: npm scripts dev, check, test, test:e2e, build, preview, and check:links; a static dist/ directory; @/* mapped to src/*.

- [ ] **Step 1: Record the current production baseline**

Run:

    npm ci
    npm run build

Expected: the existing Next.js build succeeds and produces out/. If it fails before any migration changes, save the complete failure in the task notes and continue only when the failure is understood.

- [ ] **Step 2: Remove the Next.js application shell**

Run:

    git rm -r src/app
    git rm next.config.js postcss.config.js tailwind.config.ts .github/workflows/nextjs.yml

Expected: public/ remains untouched and git status shows only the old application/configuration files as deleted.

- [ ] **Step 3: Create the Astro package manifest and Node version**

Write package.json:

    {
      "name": "jayaraman-portfolio",
      "version": "2.0.0",
      "private": true,
      "type": "module",
      "engines": {
        "node": ">=22.12.0"
      },
      "scripts": {
        "dev": "astro dev",
        "check": "astro check",
        "test": "vitest run",
        "test:e2e": "playwright test",
        "build": "astro check && astro build",
        "preview": "astro preview",
        "check:links": "linkinator dist --recurse --skip 'mailto:|linkedin.com|amazon.com|a.co'"
      },
      "dependencies": {
        "@astrojs/sitemap": "^3.6.0",
        "astro": "7.3.3"
      },
      "devDependencies": {
        "@astrojs/check": "^0.9.0",
        "@axe-core/playwright": "^4.10.0",
        "@playwright/test": "^1.55.0",
        "linkinator": "^7.5.0",
        "typescript": "^5.9.0",
        "vitest": "^4.0.0"
      }
    }

Write .nvmrc:

    22.12.0

Run:

    npm install

Expected: package-lock.json is regenerated for Astro and npm exits successfully.

- [ ] **Step 4: Add strict Astro configuration**

Write astro.config.mjs:

    import { defineConfig } from "astro/config";
    import sitemap from "@astrojs/sitemap";

    export default defineConfig({
      site: "https://jayaraman-venkatesan.github.io",
      output: "static",
      trailingSlash: "always",
      integrations: [sitemap()],
    });

Write tsconfig.json:

    {
      "extends": "astro/tsconfigs/strict",
      "compilerOptions": {
        "baseUrl": ".",
        "paths": {
          "@/*": ["src/*"]
        }
      }
    }

- [ ] **Step 5: Add the smallest buildable page and global stylesheet**

Write src/pages/index.astro:

    ---
    import "@/styles/global.css";
    ---

    <!doctype html>
    <html lang="en">
      <head>
        <meta charset="UTF-8" />
        <meta name="viewport" content="width=device-width" />
        <title>Jayaraman Venkatesan — Software Engineer</title>
      </head>
      <body>
        <main>
          <h1>Jayaraman Venkatesan</h1>
        </main>
      </body>
    </html>

Write src/styles/global.css:

    :root {
      color-scheme: light;
      font-family: system-ui, sans-serif;
      color: #18221d;
      background: #f5f1e9;
    }

    * {
      box-sizing: border-box;
    }

    body {
      margin: 0;
    }

- [ ] **Step 6: Replace the Pages workflow**

Write .github/workflows/pages.yml:

    name: Deploy Astro site to Pages

    on:
      push:
        branches: [main]
      workflow_dispatch:

    permissions:
      contents: read
      pages: write
      id-token: write

    concurrency:
      group: pages
      cancel-in-progress: false

    jobs:
      build:
        runs-on: ubuntu-latest
        steps:
          - name: Checkout
            uses: actions/checkout@v6
          - name: Install, test, build, and upload
            uses: withastro/action@v6
            with:
              node-version: 24
              package-manager: npm
              build-cmd: npm run test && npm run build

      deploy:
        needs: build
        runs-on: ubuntu-latest
        environment:
          name: github-pages
          url: ${{ steps.deployment.outputs.page_url }}
        steps:
          - name: Deploy
            id: deployment
            uses: actions/deploy-pages@v5

- [ ] **Step 7: Verify the migrated shell**

Run:

    npm run check
    npm run build

Expected: both commands exit 0 and dist/index.html exists.

- [ ] **Step 8: Commit**

Run:

    git add package.json package-lock.json .nvmrc astro.config.mjs tsconfig.json src/pages/index.astro src/styles/global.css .github/workflows/pages.yml
    git add -u
    git commit -m "build: migrate portfolio shell to Astro"

---

### Task 2: Add validated content collections and typed site data

**Files:**
- Create: src/content.config.ts
- Create: src/data/site.ts
- Create: src/data/experience.ts
- Create: src/data/education.ts
- Create: src/data/openSource.ts
- Create: src/lib/content.ts
- Create: src/lib/content.test.ts

**Interfaces:**
- Consumes: Astro glob loader and public asset paths /images/my-pic.jpeg and /resume.pdf.
- Produces: collections caseStudies and writing; types SiteConfig, Experience, Education, OpenSourceGroup, and SelectedRepository; functions getPublished(entries) and getFeatured(entries).

- [ ] **Step 1: Write failing sorting tests**

Write src/lib/content.test.ts:

    import { describe, expect, it } from "vitest";
    import { getFeatured, getPublished } from "./content";

    const entries = [
      { id: "draft", data: { draft: true, featuredOrder: 1, publishedAt: new Date("2026-01-01") } },
      { id: "second", data: { draft: false, featuredOrder: 2, publishedAt: new Date("2026-03-01") } },
      { id: "first", data: { draft: false, featuredOrder: 1, publishedAt: new Date("2026-02-01") } },
      { id: "unfeatured", data: { draft: false, publishedAt: new Date("2026-04-01") } },
    ];

    describe("content selectors", () => {
      it("removes drafts and sorts newest first", () => {
        expect(getPublished(entries).map((entry) => entry.id)).toEqual([
          "unfeatured",
          "second",
          "first",
        ]);
      });

      it("returns featured entries in explicit order", () => {
        expect(getFeatured(entries).map((entry) => entry.id)).toEqual([
          "first",
          "second",
        ]);
      });
    });

- [ ] **Step 2: Run the unit test and verify failure**

Run:

    npm test -- src/lib/content.test.ts

Expected: FAIL because src/lib/content.ts does not exist.

- [ ] **Step 3: Implement deterministic content selectors**

Write src/lib/content.ts:

    type ContentEntry = {
      id: string;
      data: {
        draft: boolean;
        featuredOrder?: number;
        publishedAt?: Date;
      };
    };

    export function getPublished<T extends ContentEntry>(entries: T[]): T[] {
      return entries
        .filter((entry) => !entry.data.draft)
        .sort(
          (a, b) =>
            (b.data.publishedAt?.getTime() ?? 0) -
            (a.data.publishedAt?.getTime() ?? 0),
        );
    }

    export function getFeatured<T extends ContentEntry>(entries: T[]): T[] {
      return entries
        .filter(
          (entry) =>
            !entry.data.draft &&
            typeof entry.data.featuredOrder === "number",
        )
        .sort(
          (a, b) =>
            (a.data.featuredOrder ?? Number.MAX_SAFE_INTEGER) -
            (b.data.featuredOrder ?? Number.MAX_SAFE_INTEGER),
        );
    }

- [ ] **Step 4: Run the selector tests**

Run:

    npm test -- src/lib/content.test.ts

Expected: 2 tests pass.

- [ ] **Step 5: Define collection schemas**

Write src/content.config.ts:

    import { defineCollection } from "astro:content";
    import { glob } from "astro/loaders";
    import { z } from "astro/zod";

    const shared = {
      title: z.string().min(1),
      summary: z.string().min(1),
      draft: z.boolean().default(false),
      publishedAt: z.coerce.date(),
      featuredOrder: z.number().int().positive().optional(),
      image: z.string().optional(),
      imageAlt: z.string().optional(),
    };

    const caseStudies = defineCollection({
      loader: glob({ pattern: "**/*.md", base: "./src/content/case-studies" }),
      schema: z.object({
        ...shared,
        category: z.enum(["platform", "product", "research", "project"]),
        company: z.string().optional(),
        dateRange: z.string().optional(),
        technologies: z.array(z.string()).min(1),
        context: z.string().min(1),
        contribution: z.string().min(1),
        outcome: z.string().min(1),
        repositoryUrl: z.string().url().optional(),
        externalUrl: z.string().url().optional(),
      }).superRefine((data, context) => {
        if ((data.image && !data.imageAlt) || (!data.image && data.imageAlt)) {
          context.addIssue({
            code: "custom",
            message: "image and imageAlt must be supplied together",
          });
        }
      }),
    });

    const writing = defineCollection({
      loader: glob({ pattern: "**/*.md", base: "./src/content/writing" }),
      schema: z.object({
        ...shared,
        category: z.enum(["research", "systems", "algorithms", "personal-note"]),
        tags: z.array(z.string()).min(1),
        rating: z.number().min(0).max(5).optional(),
        externalUrl: z.string().url().optional(),
      }),
    });

    export const collections = { caseStudies, writing };

- [ ] **Step 6: Add site identity and navigation data**

Write src/data/site.ts:

    export type NavItem = {
      label: string;
      href: string;
    };

    export type SocialLink = {
      label: string;
      href: string;
    };

    export type SiteConfig = {
      name: string;
      title: string;
      description: string;
      eyebrow: string;
      headline: string;
      introduction: string;
      location: string;
      portrait: string;
      resume: string;
      email: string;
      nav: NavItem[];
      social: SocialLink[];
    };

    export const site: SiteConfig = {
      name: "Jayaraman Venkatesan",
      title: "Jayaraman Venkatesan — Software Engineer",
      description:
        "Software engineer building dependable platforms, distributed services, and thoughtful product experiences.",
      eyebrow: "Systems + Product",
      headline: "I engineer complex systems into clear outcomes.",
      introduction:
        "I build dependable platforms, distributed services, and thoughtful product experiences—from enterprise payments and identity to research tools with social impact.",
      location: "Detroit, Michigan",
      portrait: "/images/my-pic.jpeg",
      resume: "/resume.pdf",
      email: "jayvenkat1998@gmail.com",
      nav: [
        { label: "Work", href: "/#work" },
        { label: "Experience", href: "/#experience" },
        { label: "Open Source", href: "/#open-source" },
        { label: "Writing", href: "/#writing" },
        { label: "About", href: "/#about" },
        { label: "Contact", href: "/#contact" },
      ],
      social: [
        {
          label: "LinkedIn",
          href: "https://www.linkedin.com/in/jayaraman-venkatesan/",
        },
        {
          label: "GitHub",
          href: "https://github.com/jayaraman-venkatesan",
        },
      ],
    };

- [ ] **Step 7: Add exact experience and education types**

Write src/data/experience.ts with this interface and six records in reverse chronological order, migrating the current public bullet text without adding new claims:

    export type Experience = {
      organization: string;
      role: string;
      location: string;
      start: string;
      end: string;
      highlights: string[];
      technologies: string[];
    };

    export const experience: Experience[] = [
      {
        organization: "United Wholesale Mortgage",
        role: "Software Development Engineer III",
        location: "Pontiac, Michigan",
        start: "September 2024",
        end: "Present",
        highlights: [
          "Built payment, identity, authorization, event-driven, and service-modernization capabilities used across enterprise systems.",
          "Improved reliability and delivery by standardizing shared platform patterns and containerized deployment.",
        ],
        technologies: [".NET", "C#", "Kubernetes", "Docker", "Cosmos DB", "Kafka"],
      },
      {
        organization: "Flagstar Bank",
        role: "Software Developer",
        location: "Troy, Michigan",
        start: "May 2024",
        end: "September 2024",
        highlights: [
          "Built an insights service for more than 20 AWS-hosted microservices.",
          "Delivered loan-servicing product improvements for more than 1.3 million users.",
        ],
        technologies: ["Java", "Spring Boot", "Kafka", "React", "Redux", "AWS"],
      },
      {
        organization: "Northeastern University",
        role: "Research Scientist — Supply Chain Datahub",
        location: "Boston, Massachusetts",
        start: "August 2023",
        end: "May 2024",
        highlights: [
          "Built full-stack and data-processing capabilities for SupplyTrace.",
          "Processed shipment data for entity resolution and geospatial analysis.",
        ],
        technologies: ["Python", "Django", "React", "Airflow", "Slurm", "PostgreSQL"],
      },
      {
        organization: "Northeastern University",
        role: "Research Assistant — Systems Research Group",
        location: "Boston, Massachusetts",
        start: "May 2023",
        end: "May 2024",
        highlights: [
          "Developed deterministic database tests for isolation-level behavior across multiple database engines.",
        ],
        technologies: ["Java", "C#", "MySQL", "PostgreSQL", "MongoDB", "Dgraph"],
      },
      {
        organization: "Visa",
        role: "Software Engineer — Engineering Apps and Analytics",
        location: "Bengaluru, India",
        start: "May 2020",
        end: "July 2022",
        highlights: [
          "Built real-time validation, reporting, certification, and large-scale data processing capabilities.",
        ],
        technologies: ["Java", "Spring", "Angular", "ActiveMQ", "HDFS", "SQL"],
      },
      {
        organization: "Visa",
        role: "Software Engineer Intern",
        location: "Bengaluru, India",
        start: "May 2019",
        end: "July 2019",
        highlights: [
          "Evaluated recommendation approaches and developed personalized internal job suggestions.",
        ],
        technologies: ["Java", "Angular", "Apache Mahout", "AEM"],
      },
    ];

Write src/data/education.ts:

    export type Education = {
      school: string;
      degree: string;
      location: string;
      start: string;
      end: string;
      distinction: string;
    };

    export const education: Education[] = [
      {
        school: "Northeastern University, Khoury College of Computer Sciences",
        degree: "Master of Science in Computer Science",
        location: "Boston, Massachusetts",
        start: "August 2022",
        end: "April 2024",
        distinction: "GPA 4.00",
      },
      {
        school: "Madras Institute of Technology",
        degree: "Bachelor of Engineering in Computer Science",
        location: "Chennai, Tamil Nadu",
        start: "August 2016",
        end: "August 2020",
        distinction: "GPA 8.33/10",
      },
    ];

- [ ] **Step 8: Add the reviewed open-source data**

Write src/data/openSource.ts with explicit types for contribution links, grouped upstream work, and owned repositories. Use these exact public links:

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
          { label: "JSON Schema compliance", href: "https://github.com/modelcontextprotocol/csharp-sdk/pull/1568" },
          { label: "Dynamic client registration", href: "https://github.com/modelcontextprotocol/csharp-sdk/pull/1613" },
          { label: "Stateless transport capabilities", href: "https://github.com/modelcontextprotocol/csharp-sdk/pull/1509" },
        ],
      },
      {
        project: "gqlgen",
        owner: "99designs",
        summary:
          "Added a configurable WebSocket payload-read limit to close an unbounded-message denial-of-service path.",
        links: [
          { label: "WebSocket payload limit", href: "https://github.com/99designs/gqlgen/pull/4148" },
        ],
      },
      {
        project: "WireMock.Net",
        owner: "WireMock-Net",
        summary:
          "Added mapping controls and corrected scenario-state transitions during delayed responses.",
        links: [
          { label: "Mapping controls", href: "https://github.com/wiremock/WireMock.Net/pull/1437" },
          { label: "Scenario-state fix", href: "https://github.com/wiremock/WireMock.Net/pull/1436" },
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

Do not add the user's forks as repositories. Do not add `stateless-verify`, `mcp-get-bug-repro`, `sep-2106-demo`, networking assignments, Tuiter applications, or CRUD practice repositories.

- [ ] **Step 9: Verify schemas, types, and tests**

Run:

    npm test
    npm run check

Expected: all unit tests pass and Astro reports no content or TypeScript errors.

- [ ] **Step 10: Commit**

Run:

    git add src/content.config.ts src/data src/lib
    git commit -m "feat: add typed portfolio content model"

---

### Task 3: Migrate engineering work into Markdown case studies

**Files:**
- Create: src/content/case-studies/payment-platform.md
- Create: src/content/case-studies/enterprise-identity.md
- Create: src/content/case-studies/supplytrace.md
- Create: src/content/case-studies/database-resilience.md
- Create: src/content/case-studies/egos-2k-plus.md
- Create: src/content/case-studies/event-notification-system.md
- Create: src/content/case-studies/come-sell-with-me.md
- Create: src/content/case-studies/secure-file-sharing.md
- Create: src/content/case-studies/smart-attendance.md

**Interfaces:**
- Consumes: caseStudies schema from src/content.config.ts and public résumé-level facts from the current repository.
- Produces: four featured entries ordered 1–4 and five unfeatured archive entries.

- [ ] **Step 1: Add an intentionally incomplete case study and verify schema failure**

Create src/content/case-studies/payment-platform.md containing only:

    ---
    title: "Building a payment platform with room to change"
    ---

Run:

    npm run check

Expected: FAIL with missing schema fields including summary, publishedAt, category, technologies, context, contribution, and outcome.

- [ ] **Step 2: Complete the payment case study**

Replace src/content/case-studies/payment-platform.md:

    ---
    title: "Building a payment platform with room to change"
    summary: "A provider-neutral payment service designed to keep daily operations dependable while preserving migration flexibility."
    draft: false
    publishedAt: 2026-09-19
    featuredOrder: 1
    category: "platform"
    company: "United Wholesale Mortgage"
    dateRange: "2024–Present"
    technologies: [".NET Core", "C#", "Stripe", "Feature flags"]
    context: "Payment infrastructure needs reliability today without making tomorrow's provider decisions irreversible."
    contribution: "Designed a feature-flagged service with a pluggable vendor abstraction and integrated Stripe APIs."
    outcome: "The service supports 4–5K transactions per day and roughly $10M in monthly payment volume."
    ---

    ## Context

    Payment systems sit at the intersection of operational reliability and changing business constraints. Provider-specific logic can make future migrations risky and expensive.

    ## Challenge

    The service needed to support existing payment volume while allowing providers to change without forcing callers to understand vendor-specific behavior.

    ## Contribution

    I designed a feature-flagged payment service around a pluggable provider boundary and integrated Stripe behind that interface. The boundary kept orchestration separate from provider details and allowed migration behavior to be controlled safely.

    ## Technical decisions

    The public description focuses on the provider abstraction, feature-controlled rollout, and separation between payment orchestration and vendor integration. Internal service names and private implementation details are intentionally omitted.

    ## Outcome

    The service supports 4–5K transactions per day and roughly $10M in monthly payment volume. This public case study intentionally omits internal system names and implementation details.

    ## Technologies

    .NET Core, C#, Stripe APIs, and feature flags.

- [ ] **Step 3: Add the other three featured case studies**

Create enterprise-identity.md with featuredOrder 2, category platform, technologies [.NET Core, C#, OIDC, JWT, Cosmos DB], and these exact public claims: an edge authentication gateway, a reusable authorization SDK, a shared identity model, adoption across downstream services, and removal of duplicated security logic.

Create supplytrace.md with featuredOrder 3, category product, technologies [React, Django, Python, Airflow, PostgreSQL, Slurm], and these exact public claims: a search and mapping experience for forced-labor evidence, a network of more than 100,000 companies, and entity resolution over a 10-million-row shipment dataset.

Create database-resilience.md with featuredOrder 4, category research, technologies [Java, C#, MySQL, PostgreSQL, MongoDB, Dgraph], and these exact public claims: deterministic test generation, more than one million transaction executions, more than ten database engines, and validation of Serializable and Snapshot Isolation behavior.

Each file must use the same six body headings as payment-platform.md: Context, Challenge, Contribution, Technical decisions, Outcome, and Technologies. Employer content must include the confidentiality sentence used in payment-platform.md.

- [ ] **Step 4: Add the five archive entries**

Create the following unfeatured entries with draft false and category project:

| File | Title | Technologies | Public link |
|---|---|---|---|
| egos-2k-plus.md | Building a microkernel in roughly 3,000 lines | C, RISC-V, MLFQ, Virtual memory | https://github.com/jayaraman-venkatesan/EGOS-2k-plus |
| event-notification-system.md | Event notification with change data capture | Java, Spring Boot, Kafka, AWS | https://github.com/jayaraman-venkatesan/kafka-confluent-CDC-project |
| come-sell-with-me.md | Come Sell With Me | React, Node.js, Express, MongoDB, Azure Storage | https://github.com/jayaraman-venkatesan/CS5610-web-app |
| secure-file-sharing.md | Secure file sharing in cyber-physical cloud systems | Java, Angular, Elliptic Curve Cryptography | /Team17_FinalThesis.pdf |
| smart-attendance.md | Smart Attendance System | Raspberry Pi, Computer vision, Python | no link field |

For each entry, migrate the current project summary into Context, rewrite it into complete sentences, and set contribution and outcome only from claims already present in src/app/data/projects.ts on origin/main.

- [ ] **Step 5: Verify collection validation and ordering**

Run:

    npm run check
    npm test

Expected: all nine case studies validate; getFeatured returns payment-platform, enterprise-identity, supplytrace, and database-resilience in that order.

- [ ] **Step 6: Commit**

Run:

    git add src/content/case-studies
    git commit -m "content: add engineering case studies"

---

### Task 4: Migrate and organize writing content

**Files:**
- Create: src/content/writing/social-good-through-technology.md
- Create: src/content/writing/database-resilience-research.md
- Create: src/content/writing/building-egos-2k-plus.md
- Create: src/content/writing/binary-search-perspective.md
- Create: src/content/writing/song-of-achilles.md
- Create: src/content/writing/kafka-on-the-shore.md
- Create: src/content/writing/midnight-library.md

**Interfaces:**
- Consumes: writing schema and the seven entries from origin/main src/app/data/blog.ts.
- Produces: four technical entries and three personal-note entries with valid dates, tags, summaries, and ratings where applicable.

- [ ] **Step 1: Migrate the seven article bodies deterministically**

For each source entry, create the mapped Markdown file below. Join the source summary array paragraphs with one blank line, preserve the original meaning and factual claims, and apply the listed frontmatter:

| File | Title | Category | Published date | Rating |
|---|---|---|---|---|
| social-good-through-technology.md | Technology for social good: tracing forced labor | research | 2024-08-01 | omit |
| database-resilience-research.md | How resilient are our databases? | research | 2024-07-15 | omit |
| building-egos-2k-plus.md | Building an operating system in roughly 3,000 lines | systems | 2024-07-01 | omit |
| binary-search-perspective.md | A reusable perspective on binary search | algorithms | 2024-06-15 | omit |
| song-of-achilles.md | The Song of Achilles | personal-note | 2024-06-01 | 4.5 |
| kafka-on-the-shore.md | Kafka on the Shore | personal-note | 2024-05-15 | 4 |
| midnight-library.md | The Midnight Library | personal-note | 2024-05-01 | 3.5 |

All entries use draft false. Set featuredOrder 1, 2, and 3 on the first three technical entries only. Preserve the existing external links for the binary-search article and book notes.

- [ ] **Step 2: Apply the copy-edit checklist**

Edit every migrated body using these rules:

- Correct spelling, including “rigorously,” “Microsoft,” “genuinely,” and “unparalleled.”
- Replace “dump of everything” framing with “notes on engineering, research, learning, and books.”
- Split run-on sentences into complete sentences.
- Preserve first-person voice.
- Do not introduce results, partnerships, funding claims, or technical details absent from the source.
- Use “forced labor” consistently.
- Use “EGOS-2k+” consistently.

- [ ] **Step 3: Verify writing content**

Run:

    npm run check

Expected: all seven writing entries validate with no schema errors.

Run:

    rg -n "rigourously|Microsft|genuienly|Unparalled|dump of everything" src/content/writing

Expected: no matches.

- [ ] **Step 4: Commit**

Run:

    git add src/content/writing
    git commit -m "content: migrate and edit portfolio writing"

---

### Task 5: Build the editorial design system and shared page shell

**Files:**
- Expand: src/styles/global.css
- Create: src/layouts/BaseLayout.astro
- Create: src/layouts/ContentLayout.astro
- Create: src/components/SiteHeader.astro
- Create: src/components/SiteFooter.astro
- Create: src/components/SectionHeading.astro
- Create: public/og/home.svg
- Create: public/robots.txt
- Modify: src/pages/index.astro

**Interfaces:**
- Consumes: site config from src/data/site.ts.
- Produces: BaseLayout props title, description, image?, article?; ContentLayout props title, summary, eyebrow, date?; reusable header/footer/heading markup and global CSS tokens.

- [ ] **Step 1: Write a failing Playwright shell test**

Create playwright.config.ts:

    import { defineConfig, devices } from "@playwright/test";

    export default defineConfig({
      testDir: "./tests",
      webServer: {
        command: "npm run preview -- --host 127.0.0.1",
        port: 4321,
        reuseExistingServer: !process.env.CI,
      },
      use: {
        baseURL: "http://127.0.0.1:4321",
        trace: "retain-on-failure",
      },
      projects: [
        { name: "desktop", use: { ...devices["Desktop Chrome"] } },
        { name: "mobile", use: { ...devices["iPhone 13"] } },
      ],
    });

Create tests/home.spec.ts:

    import { expect, test } from "@playwright/test";

    test("renders recruiter-first shell and primary navigation", async ({ page }) => {
      await page.goto("/");
      await expect(page.getByRole("heading", {
        level: 1,
        name: "I engineer complex systems into clear outcomes.",
      })).toBeVisible();
      await expect(page.getByRole("navigation", { name: "Primary" })).toBeVisible();
      await expect(page.getByRole("link", { name: "Skip to content" })).toHaveAttribute(
        "href",
        "#main-content",
      );
      await expect(page.getByRole("link", { name: "View résumé" })).toHaveAttribute(
        "href",
        "/resume.pdf",
      );
    });

- [ ] **Step 2: Build and run the shell test to verify failure**

Run:

    npm run build
    npx playwright install chromium
    npm run test:e2e -- tests/home.spec.ts

Expected: FAIL because the approved heading, navigation landmark, skip link, and résumé action do not exist.

- [ ] **Step 3: Implement BaseLayout and semantic shell**

BaseLayout.astro must:

- Accept title, description, image defaulting to /og/home.svg, and article defaulting to false.
- Generate canonical URL with new URL(Astro.url.pathname, Astro.site).
- Emit description, canonical, Open Graph, and Twitter card metadata.
- Render a visible-on-focus “Skip to content” link pointing to #main-content.
- Render SiteHeader, main#main-content, and SiteFooter.
- Import global.css exactly once.

Use this title pattern for nested pages:

    const documentTitle =
      title === site.title ? title : `${title} — ${site.name}`;

- [ ] **Step 4: Implement header, footer, and content layout**

SiteHeader.astro renders site.name linked to /, a nav with aria-label Primary, and site.nav links. SiteFooter.astro renders the current year, GitHub, LinkedIn, email, résumé, and repository-source links. External links receive target="_blank" and rel="noreferrer".

ContentLayout.astro wraps BaseLayout and renders:

    <article class="longform">
      <header class="longform__header">
        <p class="eyebrow">{eyebrow}</p>
        <h1>{title}</h1>
        <p class="lede">{summary}</p>
        {date && <time datetime={date.toISOString()}>{formattedDate}</time>}
      </header>
      <div class="prose">
        <slot />
      </div>
    </article>

- [ ] **Step 5: Implement approved design tokens and responsive primitives**

Expand global.css with:

    :root {
      --color-canvas: #f5f1e9;
      --color-ink: #18221d;
      --color-accent: #9f3f2b;
      --color-surface: #fff8ee;
      --color-muted: #5a645d;
      --color-rule: #cec5b8;
      --font-display: Georgia, "Times New Roman", serif;
      --font-body: Inter, ui-sans-serif, system-ui, sans-serif;
      --content-width: 72rem;
      --reading-width: 44rem;
      --radius-sm: 0.5rem;
      --radius-lg: 1rem;
      --shadow-soft: 0 1.5rem 4rem rgb(73 61 47 / 10%);
    }

Add a reset, body defaults, responsive container, typography scale with clamp(), skip-link behavior, :focus-visible outline using --color-accent, button/link primitives, .eyebrow, .section, .prose, and media queries at 48rem and 72rem. All body text must achieve at least 4.5:1 contrast against its background.

- [ ] **Step 6: Add crawler and social-preview assets**

Write public/robots.txt:

    User-agent: *
    Allow: /
    Sitemap: https://jayaraman-venkatesan.github.io/sitemap-index.xml

Create public/og/home.svg as a 1200×630 SVG using the approved background, ink, and accent colors with the text “Jayaraman Venkatesan”, “Systems + Product”, and “I engineer complex systems into clear outcomes.”

- [ ] **Step 7: Verify the shell**

Run:

    npm run check
    npm run build
    npm run test:e2e -- tests/home.spec.ts

Expected: all commands pass in both desktop and mobile projects.

- [ ] **Step 8: Commit**

Run:

    git add src/styles src/layouts src/components/SiteHeader.astro src/components/SiteFooter.astro src/components/SectionHeading.astro src/pages/index.astro public/og public/robots.txt playwright.config.ts tests/home.spec.ts
    git commit -m "feat: add editorial portfolio shell"

---

### Task 6: Build the recruiter-first homepage

**Files:**
- Create: src/components/Hero.astro
- Create: src/components/CaseStudyCard.astro
- Create: src/components/ExperienceList.astro
- Create: src/components/OpenSourceSection.astro
- Create: src/components/WritingCard.astro
- Create: src/components/AboutSection.astro
- Create: src/components/ContactSection.astro
- Replace: src/pages/index.astro
- Expand: tests/home.spec.ts

**Interfaces:**
- Consumes: site, experience, education, openSourceGroups, selectedRepositories, getCollection("caseStudies"), getCollection("writing"), getFeatured().
- Produces: homepage anchors #work, #experience, #open-source, #writing, #about, #contact and card variants featured/archive.

- [ ] **Step 1: Expand the failing homepage test**

Add to tests/home.spec.ts:

    test("orders the homepage for recruiter scanning", async ({ page }) => {
      await page.goto("/");
      const mainText = await page.locator("main").innerText();
      expect(mainText.indexOf("Selected work")).toBeLessThan(
        mainText.indexOf("Experience"),
      );
      expect(mainText.indexOf("Experience")).toBeLessThan(
        mainText.indexOf("Open source"),
      );
      expect(mainText.indexOf("Open source")).toBeLessThan(
        mainText.indexOf("Writing"),
      );
      await expect(page.locator("#work article")).toHaveCount(4);
      await expect(page.getByText("Payment infrastructure")).toBeVisible();
      await expect(page.getByText("United Wholesale Mortgage")).toBeVisible();
      await expect(page.getByText("Northeastern University")).toBeVisible();
    });

    test("shows reviewed upstream work without an activity dashboard", async ({ page }) => {
      await page.goto("/");
      const section = page.locator("#open-source");
      await expect(section.getByText("Model Context Protocol C# SDK")).toBeVisible();
      await expect(section.getByText("gqlgen", { exact: true })).toBeVisible();
      await expect(section.getByText("WireMock.Net", { exact: true })).toBeVisible();
      await expect(section.getByText("Research-to-Repo", { exact: true })).toBeVisible();
      await expect(section.getByText("EGOS-2k+", { exact: true })).toBeVisible();
      await expect(section.locator('a[href="https://github.com/modelcontextprotocol/csharp-sdk/pull/1568"]')).toHaveCount(1);
      await expect(section.locator('[data-contribution-count], [data-github-stars], [data-language-chart]')).toHaveCount(0);
    });

    test("keeps metrics as supporting copy", async ({ page }) => {
      await page.goto("/");
      await expect(page.getByText(/4–5K transactions per day/)).toBeVisible();
      await expect(page.locator("[data-counter]")).toHaveCount(0);
    });

- [ ] **Step 2: Run the homepage tests and verify failure**

Run:

    npm run build
    npm run test:e2e -- tests/home.spec.ts

Expected: FAIL because the homepage sections and four cards are not implemented.

- [ ] **Step 3: Implement focused components**

Hero.astro renders the approved eyebrow, headline, introduction, portrait, “Explore selected work”, and “View résumé” actions.

CaseStudyCard.astro accepts:

    type Props = {
      entry: CollectionEntry<"caseStudies">;
      featured?: boolean;
    };

It renders category, title, summary, company when present, technologies, and a link to /work/{entry.id}/. The featured variant may show an abstract CSS artwork panel; it must not use metric tiles.

When entry.data.image and entry.data.imageAlt both exist, render the image with explicit width, height, and alt attributes. When they are absent, render the abstract CSS artwork with aria-hidden="true"; never emit an img element with an empty or missing source.

ExperienceList.astro accepts items: Experience[] and renders an ordered list with organization, role, dates, location, no more than two concise highlights, and no more than six focused technologies per entry.

OpenSourceSection.astro accepts groups: OpenSourceGroup[] and repositories: SelectedRepository[]. It renders a semantic section with id="open-source", the heading “Useful changes, upstream”, one featured MCP card, two supporting contribution cards, and a compact “Selected repositories” shelf. Each contribution link names the change and opens the upstream pull request. Each repository link names the owned repository. The component does not render contribution totals, stars, charts, language percentages, or fork cards.

WritingCard.astro accepts entry: CollectionEntry<"writing"> and renders category, title, summary, tags, date, and /writing/{entry.id}/.

AboutSection.astro accepts education: Education[] and renders a short biography, both degrees, and these focused strength groups: Platform engineering; Distributed systems; Product delivery; Research and data.

ContactSection.astro renders email, GitHub, LinkedIn, and résumé actions with the heading “Let’s build something dependable.”

- [ ] **Step 4: Compose the homepage**

In src/pages/index.astro:

    ---
    import { getCollection } from "astro:content";
    import AboutSection from "@/components/AboutSection.astro";
    import CaseStudyCard from "@/components/CaseStudyCard.astro";
    import ContactSection from "@/components/ContactSection.astro";
    import ExperienceList from "@/components/ExperienceList.astro";
    import Hero from "@/components/Hero.astro";
    import OpenSourceSection from "@/components/OpenSourceSection.astro";
    import SectionHeading from "@/components/SectionHeading.astro";
    import WritingCard from "@/components/WritingCard.astro";
    import BaseLayout from "@/layouts/BaseLayout.astro";
    import { education } from "@/data/education";
    import { experience } from "@/data/experience";
    import { openSourceGroups, selectedRepositories } from "@/data/openSource";
    import { site } from "@/data/site";
    import { getFeatured } from "@/lib/content";

    const featuredWork = getFeatured(await getCollection("caseStudies"));
    const featuredWriting = getFeatured(await getCollection("writing"));
    ---

    <BaseLayout title={site.title} description={site.description}>
      <Hero />
      <section class="section" id="work" aria-labelledby="work-title">
        <SectionHeading id="work-title" eyebrow="Selected work" title="Systems that earned their complexity" />
        <div class="work-grid">
          {featuredWork.map((entry, index) => (
            <CaseStudyCard entry={entry} featured={index === 0} />
          ))}
        </div>
        <a class="text-link" href="/work/">View all engineering work →</a>
      </section>
      <section class="section" id="experience" aria-labelledby="experience-title">
        <SectionHeading id="experience-title" eyebrow="Experience" title="A career across platforms, products, and research" />
        <ExperienceList items={experience} />
      </section>
      <OpenSourceSection groups={openSourceGroups} repositories={selectedRepositories} />
      <section class="section" id="writing" aria-labelledby="writing-title">
        <SectionHeading id="writing-title" eyebrow="Writing" title="Notes from building and learning" />
        <div class="writing-grid">
          {featuredWriting.map((entry) => <WritingCard entry={entry} />)}
        </div>
        <a class="text-link" href="/writing/">Read all writing →</a>
      </section>
      <AboutSection education={education} />
      <ContactSection />
    </BaseLayout>

- [ ] **Step 5: Add homepage responsive styling**

Add component-scoped CSS so:

- Hero is two-column above 48rem and single-column below it.
- The portrait uses object-fit: cover, object-position: center, and a rounded editorial frame.
- The first case study spans two columns above 72rem; all cards become one column below 48rem.
- Experience uses a simple vertical rule without fixed-width date blocks.
- Open-source cards use the approved asymmetric three-column desktop layout and collapse to one column below 48rem; the repository shelf uses two columns on desktop and one on mobile.
- Technology lists wrap and never overflow.
- At 375 px viewport width, no horizontal scrollbar is present.

- [ ] **Step 6: Verify the homepage**

Run:

    npm run check
    npm run build
    npm run test:e2e -- tests/home.spec.ts

Expected: all checks pass for desktop and mobile.

- [ ] **Step 7: Commit**

Run:

    git add src/components src/pages/index.astro tests/home.spec.ts
    git commit -m "feat: build recruiter-first homepage"

---

### Task 7: Add work, writing, compatibility, and not-found routes

**Files:**
- Create: src/pages/work/index.astro
- Create: src/pages/work/[id].astro
- Create: src/pages/writing/index.astro
- Create: src/pages/writing/[id].astro
- Create: src/components/RedirectPage.astro
- Create: src/pages/Blog/index.astro
- Create: src/pages/education/index.astro
- Create: src/pages/work-experience/index.astro
- Create: src/pages/academic-projects/index.astro
- Create: src/pages/404.astro
- Create: tests/routes.spec.ts

**Interfaces:**
- Consumes: BaseLayout, ContentLayout, CaseStudyCard, WritingCard, getPublished(), and both content collections.
- Produces: static routes for every published content entry and four backward-compatible routes.

- [ ] **Step 1: Write failing route tests**

Write tests/routes.spec.ts:

    import { expect, test } from "@playwright/test";

    test("renders work and writing archives", async ({ page }) => {
      await page.goto("/work/");
      await expect(page.getByRole("heading", { level: 1, name: "Engineering work" })).toBeVisible();
      await expect(page.locator("main article")).toHaveCount(9);

      await page.goto("/writing/");
      await expect(page.getByRole("heading", { level: 1, name: "Writing" })).toBeVisible();
      await expect(page.locator("main article")).toHaveCount(7);
    });

    test("renders generated detail routes", async ({ page }) => {
      await page.goto("/work/payment-platform/");
      await expect(page.getByRole("heading", {
        level: 1,
        name: "Building a payment platform with room to change",
      })).toBeVisible();

      await page.goto("/writing/building-egos-2k-plus/");
      await expect(page.getByRole("heading", {
        level: 1,
        name: "Building an operating system in roughly 3,000 lines",
      })).toBeVisible();
    });

    for (const [legacy, target] of [
      ["/Blog/", "/writing/"],
      ["/education/", "/#about"],
      ["/work-experience/", "/#experience"],
      ["/academic-projects/", "/work/"],
    ]) {
      test(`keeps ${legacy} compatible`, async ({ page }) => {
        await page.goto(legacy);
        await expect(page.locator('link[rel="canonical"]')).toHaveAttribute(
          "href",
          new RegExp(target.replace("#", "#?")),
        );
        await expect(page.getByRole("link", { name: "Continue" })).toBeVisible();
      });
    }
    test("renders a useful not-found page", async ({ page }) => {
      await page.goto("/404.html");
      await expect(page.getByRole("heading", { level: 1, name: "Page not found" })).toBeVisible();
      await expect(page.getByRole("link", { name: "View selected work" })).toBeVisible();
    });

- [ ] **Step 2: Run route tests and verify failure**

Run:

    npm run build
    npm run test:e2e -- tests/routes.spec.ts

Expected: FAIL because the routes do not exist.

- [ ] **Step 3: Implement archive routes**

work/index.astro loads getPublished(await getCollection("caseStudies")) and renders every entry through CaseStudyCard under an h1 “Engineering work”.

writing/index.astro loads getPublished(await getCollection("writing")), separates category personal-note from technical entries, and renders the sections “Technical notes” and “Personal notes” through WritingCard.

- [ ] **Step 4: Implement generated detail routes**

Both [id].astro routes import getCollection, render, and CollectionEntry from astro:content, then export getStaticPaths() from published collection entries:

    export async function getStaticPaths() {
      const entries = getPublished(await getCollection("caseStudies"));
      return entries.map((entry) => ({
        params: { id: entry.id },
        props: { entry },
      }));
    }

The writing route uses writing instead of caseStudies. Each route calls render(entry), passes metadata to ContentLayout, renders the Content component, and presents technologies/tags plus public links after the body.

- [ ] **Step 5: Implement compatibility pages**

Write RedirectPage.astro:

    ---
    interface Props {
      target: string;
      label: string;
    }

    const { target, label } = Astro.props;
    const canonical = new URL(target, Astro.site);
    ---

    <!doctype html>
    <html lang="en">
      <head>
        <meta charset="UTF-8" />
        <meta name="viewport" content="width=device-width" />
        <meta http-equiv="refresh" content={`0;url=${target}`} />
        <link rel="canonical" href={canonical} />
        <title>This page has moved — Jayaraman Venkatesan</title>
      </head>
      <body>
        <main>
          <h1>This page has moved</h1>
          <p>{label}</p>
          <a href={target}>Continue</a>
        </main>
      </body>
    </html>

Use exact mappings:

    /Blog/ -> /writing/
    /education/ -> /#about
    /work-experience/ -> /#experience
    /academic-projects/ -> /work/

- [ ] **Step 6: Implement the custom 404 page**

Render “Page not found”, a short explanation, “View selected work” linking to /#work, and “Return home” linking to /.

- [ ] **Step 7: Verify all routes**

Run:

    npm run check
    npm run build
    npm run test:e2e -- tests/routes.spec.ts
    npm run check:links

Expected: all checks pass; no internal links are broken.

- [ ] **Step 8: Commit**

Run:

    git add src/pages src/components/RedirectPage.astro tests/routes.spec.ts
    git commit -m "feat: add portfolio content routes"

---

### Task 8: Add restrained motion and accessibility verification

**Files:**
- Create: src/components/Reveal.astro
- Modify: src/layouts/BaseLayout.astro
- Modify: src/components/Hero.astro
- Modify: src/components/CaseStudyCard.astro
- Modify: src/pages/index.astro
- Modify: src/styles/global.css
- Expand: tests/home.spec.ts

**Interfaces:**
- Consumes: data-reveal and data-reveal-delay attributes.
- Produces: .is-visible state set by IntersectionObserver; no-op readable baseline without JavaScript; reduced-motion override.

- [ ] **Step 1: Add failing motion and accessibility tests**

Append to tests/home.spec.ts:

    import AxeBuilder from "@axe-core/playwright";

    test("has no automatically detectable accessibility violations", async ({ page }) => {
      await page.goto("/");
      const results = await new AxeBuilder({ page }).analyze();
      expect(results.violations).toEqual([]);
    });

    test("disables reveal transforms for reduced motion", async ({ page }) => {
      await page.emulateMedia({ reducedMotion: "reduce" });
      await page.goto("/");
      const transform = await page.locator("[data-reveal]").first().evaluate(
        (element) => getComputedStyle(element).transform,
      );
      expect(transform).toBe("none");
    });

    test("supports keyboard navigation with visible focus", async ({ page }) => {
      await page.goto("/");
      await page.keyboard.press("Tab");
      await expect(page.getByRole("link", { name: "Skip to content" })).toBeFocused();
      await page.keyboard.press("Enter");
      await expect(page.locator("#main-content")).toBeFocused();
    });

- [ ] **Step 2: Run the tests and verify failure**

Run:

    npm run build
    npm run test:e2e -- tests/home.spec.ts

Expected: at least the reveal and focus tests fail before implementation.

- [ ] **Step 3: Implement progressive reveal behavior**

Write Reveal.astro:

    ---
    interface Props {
      delay?: number;
      class?: string;
    }

    const { delay = 0, class: className } = Astro.props;
    ---

    <div
      class:list={["reveal", className]}
      data-reveal
      style={`--reveal-delay: ${delay}ms`}
    >
      <slot />
    </div>

In BaseLayout.astro, add one inline module script at the end of body:

    <script>
      const reduced = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
      const elements = document.querySelectorAll<HTMLElement>("[data-reveal]");

      if (reduced || !("IntersectionObserver" in window)) {
        elements.forEach((element) => element.classList.add("is-visible"));
      } else {
        const observer = new IntersectionObserver(
          (entries) => {
            entries.forEach((entry) => {
              if (entry.isIntersecting) {
                entry.target.classList.add("is-visible");
                observer.unobserve(entry.target);
              }
            });
          },
          { threshold: 0.14 },
        );
        elements.forEach((element) => observer.observe(element));
      }
    </script>

- [ ] **Step 4: Add motion CSS and reduced-motion behavior**

Add:

    .reveal {
      opacity: 0;
      transform: translateY(1rem);
      transition:
        opacity 500ms ease var(--reveal-delay, 0ms),
        transform 500ms ease var(--reveal-delay, 0ms);
    }

    .reveal.is-visible {
      opacity: 1;
      transform: translateY(0);
    }

    .case-study-card__art {
      transition: transform 450ms ease;
    }

    .case-study-card:hover .case-study-card__art,
    .case-study-card:focus-within .case-study-card__art {
      transform: scale(1.015) translateY(-0.125rem);
    }

    @media (prefers-reduced-motion: reduce) {
      *,
      *::before,
      *::after {
        scroll-behavior: auto !important;
        animation-duration: 0.01ms !important;
        animation-iteration-count: 1 !important;
        transition-duration: 0.01ms !important;
      }

      .reveal,
      .case-study-card__art {
        opacity: 1;
        transform: none;
      }
    }

- [ ] **Step 5: Apply motion only to major content groups**

Wrap the hero text, portrait, each homepage section heading, and case-study groups in Reveal. Use delays of 0, 80, 160, and 240 milliseconds only in the hero and first selected-work row. Do not animate paragraphs individually.

- [ ] **Step 6: Verify motion and accessibility**

Run:

    npm run check
    npm run build
    npm run test:e2e -- tests/home.spec.ts

Expected: accessibility, keyboard, default motion, and reduced-motion tests pass on desktop and mobile.

- [ ] **Step 7: Commit**

Run:

    git add src/components/Reveal.astro src/layouts/BaseLayout.astro src/components/Hero.astro src/components/CaseStudyCard.astro src/pages/index.astro src/styles/global.css tests/home.spec.ts
    git commit -m "feat: add accessible editorial motion"

---

### Task 9: Preserve assets, document editing, and complete production verification

**Files:**
- Verify/rename: public/Jayaram_resume.pdf or public/resume.pdf -> public/resume.pdf
- Preserve: public/Team17_FinalThesis.pdf
- Preserve: public/images/my-pic.jpeg
- Replace: README.md
- Modify: tests/routes.spec.ts
- Modify: .gitignore

**Interfaces:**
- Consumes: complete Astro site and existing public files.
- Produces: stable asset URLs, contributor editing guide, passing production verification.

- [ ] **Step 1: Add failing asset checks**

Append to tests/routes.spec.ts:

    test("serves durable public assets", async ({ request }) => {
      for (const path of [
        "/resume.pdf",
        "/Team17_FinalThesis.pdf",
        "/images/my-pic.jpeg",
        "/og/home.svg",
        "/robots.txt",
        "/sitemap-index.xml",
      ]) {
        const response = await request.get(path);
        expect(response.ok(), `${path} should resolve`).toBe(true);
      }
    });

    test("uses unique canonical metadata", async ({ page }) => {
      await page.goto("/work/payment-platform/");
      await expect(page).toHaveTitle(
        "Building a payment platform with room to change — Jayaraman Venkatesan",
      );
      await expect(page.locator('link[rel="canonical"]')).toHaveAttribute(
        "href",
        "https://jayaraman-venkatesan.github.io/work/payment-platform/",
      );
      await expect(page.locator('meta[property="og:description"]')).toHaveAttribute(
        "content",
        /provider-neutral payment service/,
      );
    });

- [ ] **Step 2: Run the asset checks and verify failure**

Run:

    npm run build
    npm run test:e2e -- tests/routes.spec.ts

Expected: FAIL if the résumé has not been normalized to public/resume.pdf or any metadata/asset path is incorrect.

- [ ] **Step 3: Normalize and verify public assets**

If origin/main contains Jayaram_resume.pdf but not resume.pdf, run:

    git mv public/Jayaram_resume.pdf public/resume.pdf

If origin/main already contains public/resume.pdf, keep it without modification. Remove obsolete duplicate résumé PDFs only after confirming public/resume.pdf opens and matches the latest résumé. Keep Team17_FinalThesis.pdf and images/my-pic.jpeg.

Run:

    file public/resume.pdf public/Team17_FinalThesis.pdf public/images/my-pic.jpeg

Expected: two PDF documents and one JPEG image are identified successfully.

- [ ] **Step 4: Write the editing guide**

README.md must include these exact sections:

- Overview
- Requirements: Node.js 22.12.0 or newer
- Install: npm ci
- Develop: npm run dev
- Validate: npm run check, npm test, npm run build, npm run test:e2e, npm run check:links
- Edit homepage and links: src/data/site.ts
- Edit experience: src/data/experience.ts
- Edit education: src/data/education.ts
- Edit open-source contributions and selected repositories: src/data/openSource.ts; include only reviewed public links and never label a fork as an owned project
- Add a case study: copy an existing file in src/content/case-studies, choose a unique filename, complete every required frontmatter field, and run npm run check
- Add writing: copy an existing file in src/content/writing, choose a unique filename, complete every required frontmatter field, and run npm run check
- Replace résumé: overwrite public/resume.pdf without changing its filename
- Replace portrait: overwrite public/images/my-pic.jpeg and verify desktop/mobile crops
- Deployment: pushes to main run .github/workflows/pages.yml and publish dist through GitHub Pages

- [ ] **Step 5: Keep generated files out of version control**

Ensure .gitignore contains:

    node_modules/
    dist/
    .astro/
    test-results/
    playwright-report/
    .superpowers/

- [ ] **Step 6: Run the full production verification**

Run:

    npm ci
    npm run check
    npm test
    npm run build
    npm run test:e2e
    npm run check:links
    git diff --check
    git status --short

Expected:

- npm ci exits 0 from the committed lockfile.
- Astro check reports no errors.
- All Vitest tests pass.
- dist/ builds successfully.
- All Playwright tests pass in desktop and mobile projects.
- Linkinator reports no broken internal links.
- git diff --check prints nothing.
- git status shows only the intentional Task 9 changes before commit.

- [ ] **Step 7: Perform a visual QA pass**

Inspect the built site at 375×812, 768×1024, 1440×900, and 1920×1080. Confirm:

- no horizontal overflow;
- hero headline and portrait remain balanced;
- all body copy is readable without zoom;
- selected-work hierarchy remains clear;
- open-source cards follow Experience, remain readable without metric-style decoration, and expose descriptive pull-request links;
- experience dates and technology tags wrap cleanly;
- focus indicators are visible;
- reduced-motion mode has no entrance transforms;
- case-study and writing pages have comfortable reading width;
- no image is stretched, clipped across the face, or missing;
- 404 and compatibility pages provide visible onward navigation.

Record screenshots for each viewport in the task review; do not commit generated screenshots.

- [ ] **Step 8: Commit**

Run:

    git add README.md .gitignore public/resume.pdf tests/routes.spec.ts
    git add -u public
    git commit -m "docs: finalize portfolio editing and verification"

---

## Final Review Checklist

- Compare the completed branch against every acceptance criterion in docs/superpowers/specs/2026-09-19-portfolio-redesign-design.md.
- Confirm four featured case studies and five archive projects are present.
- Confirm four technical articles and three personal notes are present.
- Confirm employer content contains no non-public detail.
- Confirm homepage order is Hero, Selected Work, Experience, Open Source, Writing, About, Contact.
- Confirm the homepage shows the three approved upstream groups and only Research-to-Repo and EGOS-2k+ in the selected-repository shelf.
- Confirm no fork, coursework repository, tutorial app, CRUD sample, bug-reproduction repository, GitHub counter, star count, or language chart appears.
- Confirm metrics appear only as supporting prose or evidence callouts.
- Confirm all old public routes resolve through compatibility pages.
- Confirm GitHub Pages workflow uses the official Astro action and uploads dist.
- Confirm the README editing workflow works by making and reverting one harmless local content edit.
- Run the complete Task 9 verification suite immediately before requesting code review.
