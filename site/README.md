# Jayaraman Venkatesan, portfolio

## Overview

A portfolio built with Astro and Markdown. The homepage maps projects to the layers they touch, with the evidence for each, and includes a serializability demo whose checker lives in `src/lib/isolation.ts`. Astro generates a static site for GitHub Pages. Browser JavaScript runs only the map selection and the demo.

## Requirements

Node.js 22.12.0 or newer.

## Install

```bash
npm ci
```

## Develop

```bash
npm run dev
```

## Validate

Run the checks independently while editing:

```bash
npm run check
npm test
npm run build
npm run test:e2e
npm run check:links
```

The browser tests and link checker expect a completed `dist/` build.

## Edit homepage and links

Update `src/data/site.ts` for the name, homepage copy, email address, social links, résumé path, and shared site metadata. `src/lib/copy.test.ts` fails on em dashes and on phrases the owner rejected.

## Edit experience

Update `src/data/experience.ts`. Keep employer descriptions limited to public, résumé-safe information.

## Edit projects and layers

Update `src/data/projects.ts`. It holds the layers and every project on the map, with its evidence. A case study is referenced by its file name in `src/content/case-studies`, and the build fails if that file does not exist. Private repositories and employer work have no `href`, so they render as text. `src/data/figures.ts` holds the figures under the demo.

## Edit education

Update `src/data/education.ts`.

## Add a case study

Copy an existing file in `src/content/case-studies`, choose a unique filename, complete every required frontmatter field, and run:

```bash
npm run check
```

## Add writing

Copy an existing file in `src/content/writing`, choose a unique filename, complete every required frontmatter field, and run:

```bash
npm run check
```

## Replace résumé

Overwrite `public/resume.pdf` without changing its filename so existing links remain valid.

## Deployment

Pushes to `main` run `.github/workflows/pages.yml`. The workflow builds the Astro site and publishes `dist` through GitHub Pages.
