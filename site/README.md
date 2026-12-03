# Jayaraman Venkatesan — Portfolio

## Overview

An editorial, recruiter-first portfolio built with Astro and Markdown. The site presents selected engineering case studies, experience, reviewed open-source contributions, writing, and durable links to the résumé and thesis. Astro generates a static site for GitHub Pages with only a small amount of browser-side JavaScript for progressive reveal motion.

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

Update `src/data/site.ts` for the name, homepage copy, email address, social links, résumé path, and shared site metadata.

## Edit experience

Update `src/data/experience.ts`. Keep employer descriptions limited to public, résumé-safe information.

## Edit education

Update `src/data/education.ts`.

## Edit open-source contributions and selected repositories

Update `src/data/openSource.ts`. Include only reviewed public links, and never label a fork as an owned project. Keep experiments, tutorials, coursework, and test repositories out of the selected repository shelf.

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

## Replace portrait

Overwrite `public/images/my-pic.jpeg`, then verify its crop at desktop and mobile sizes.

## Deployment

Pushes to `main` run `.github/workflows/pages.yml`. The workflow builds the Astro site and publishes `dist` through GitHub Pages.
