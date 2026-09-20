# Portfolio Redesign Design

**Date:** 2026-09-19  
**Status:** Approved in conversation; awaiting review of this written specification

## Purpose

Redesign Jayaraman Venkatesan's portfolio into a clean, distinctive, recruiter-focused site that communicates both systems depth and product delivery. The portfolio should help a recruiter understand Jayaraman's positioning and strongest evidence in under one minute, while giving technical hiring managers deeper case studies to explore.

The site will position Jayaraman as a **senior software engineer who builds reliable, high-scale systems end to end**. Backend and platform engineering will provide the strongest signal; full-stack delivery and research work will demonstrate range.

## Goals

- Present a clear “Systems + Product” identity.
- Lead with engineering impact rather than a generic technology inventory.
- Turn selected work into concise, credible engineering stories.
- Remain useful for backend/platform, full-stack, and general senior software-engineering opportunities.
- Make content updates straightforward through Markdown and small data files.
- Preserve GitHub Pages deployment with a fast, static output.
- Add restrained motion without compromising readability, accessibility, or performance.
- Improve mobile behavior, navigation, metadata, visual consistency, and link reliability.

## Non-goals

- No content-management system or database.
- No contact-form backend; contact actions link to email, LinkedIn, and GitHub.
- No analytics in the initial release.
- No elaborate WebGL, scroll hijacking, cursor effects, typewriter animation, animated metric counters, or other showcase effects that compete with the content.
- No disclosure of confidential employer information. Employer work uses only résumé-level facts already public.

## Audience and Primary Journey

The primary audience is recruiters hiring for backend/platform, full-stack, and general senior software-engineering roles. The secondary audience is technical hiring managers.

A recruiter should be able to:

1. Understand Jayaraman's positioning from the hero.
2. See evidence of scale and ownership in the first featured case study.
3. Scan career progression and technical strengths.
4. Open a résumé or contact link without searching.

A technical hiring manager should be able to open a case study, understand the problem and Jayaraman's contribution, and follow links to public source code where available.

## Information Architecture

The primary navigation is:

- Work
- Experience
- Writing
- About
- Contact

The homepage contains, in order:

1. **Hero** — positioning, short introduction, portrait, résumé action, and selected-work action.
2. **Selected Work** — narrative case-study previews led by employer-scale systems work.
3. **Experience** — a compact career progression from Visa through Northeastern, Flagstar Bank, and United Wholesale Mortgage.
4. **Writing** — featured systems and research articles first, with personal book notes presented separately and more quietly.
5. **About** — a concise personal story, education, focused technical strengths, and interests.
6. **Contact** — email, LinkedIn, GitHub, résumé, and a direct invitation to connect.

Education will no longer occupy primary navigation. It becomes part of About. Projects and articles receive dedicated, shareable routes.

## Content Hierarchy

### Featured Engineering Stories

1. **Payment Platform** — pluggable provider architecture, reliability, payment processing, and provider-migration flexibility.
2. **Enterprise Identity** — edge authentication, shared authorization patterns, and removal of duplicated security logic.
3. **SupplyTrace** — React and Django product work, data processing, geospatial analysis, and social impact.
4. **Database Resilience Research** — deterministic testing, transaction interleavings, and isolation-level defects.

Each case study uses the same structure:

1. Context
2. Challenge
3. Jayaraman's contribution
4. Technical decisions
5. Outcome
6. Technologies

Employer stories remain high-level and use no internal screenshots, internal names, private diagrams, or unpublished implementation details. Public academic and personal projects may link to source repositories and contain deeper implementation detail.

### Project Archive

The smaller archive includes:

- EGOS-2k+
- Event Notification System
- Come Sell With Me
- Secure File Sharing and Retrieval thesis
- Smart Attendance System

### Writing

Technical writing is prioritized in this order:

1. Supply-chain technology and social impact
2. Database isolation research
3. Building EGOS-2k+
4. Binary-search perspective

Book reviews remain available under a distinct “Personal Notes” label. Existing copy will be edited for grammar, spelling, clarity, and concision without changing factual claims or inventing results.

## Visual Direction

The visual direction combines the narrative structure of the selected case-study concept with the warm palette of the editorial concept.

### Character

- Warm, confident, and technically credible
- Editorial rather than dashboard-like
- Generous whitespace and clear reading rhythm
- Strong serif display typography paired with a highly readable sans serif
- Restrained borders, natural off-white surfaces, deep ink text, and a muted terracotta accent

### Color Roles

- Warm off-white (`#F5F1E9`): primary page background
- Deep green-black (`#18221D`): primary text and dark surfaces
- Muted terracotta (`#9F3F2B`): labels, rules, and selected accents
- Pale sand (`#FFF8EE`): cards and secondary surfaces
- Neutral gray-green (`#5A645D`): secondary text

Implementation may darken a text color when necessary to meet WCAG AA contrast, but it will preserve these color roles. The theme will be light-first. A dark-mode toggle is not required for the initial redesign because it adds visual and maintenance complexity without helping the primary recruiter journey.

### Typography and Imagery

- A serif display face provides personality in headings.
- A neutral sans serif handles body copy, navigation, metadata, and controls.
- The existing portrait is retained and cropped without distortion at target breakpoints. If a crop would hide the subject, the uncropped image is shown within a neutral frame.
- Case studies use designed abstract art or restrained project imagery, not generic stock illustrations.

### Metrics

Metrics support the narrative inside body copy or understated evidence callouts. They do not appear as oversized counters, dashboards, or animated figures.

## Motion System

Motion is understated and editorial:

- Hero copy and portrait enter with a short stagger on initial load.
- Sections fade and rise slightly when entering the viewport.
- Project artwork shifts or scales subtly on hover.
- Link underlines and arrows respond to hover and keyboard focus.
- Expanded details and filters transition smoothly.

Typical durations range from 300 to 700 milliseconds. Motion runs once where practical and never blocks reading or interaction. `prefers-reduced-motion` disables nonessential transforms and transitions. The implementation will not include typewriter effects, cursor trails, dramatic parallax, scroll hijacking, spinning technology icons, or animated metric counters.

## Technical Architecture

The redesign will use **Astro with Markdown content** and generate a static site for GitHub Pages.

### Proposed Structure

```text
src/
  content/
    case-studies/
    writing/
  data/
    site.ts
    experience.ts
    education.ts
  components/
  layouts/
  pages/
public/
```

- Each case study and article is a Markdown file with validated frontmatter.
- `site.ts` holds identity, homepage copy, résumé path, social links, and contact information.
- `experience.ts` and `education.ts` hold structured chronological data.
- Astro layouts generate consistent metadata, navigation, footer, and article shells.
- Reusable components isolate hero, case-study preview, experience entry, writing card, about, contact, and motion-reveal behavior.
- Client-side JavaScript is limited to features that require interaction. CSS handles simple hover and entrance transitions.

### Content Schemas

Case studies require:

- title
- slug
- category
- summary
- featured order
- publication state
- technologies
- context
- contribution
- outcome

Optional fields include company, repository URL, external URL, image, image alt text, and date range.

Writing entries require:

- title
- slug
- summary
- category
- publication date
- publication state
- tags

Optional fields include rating, external URL, and cover image.

Astro's content validation will fail the build when required content is missing or malformed.

## Routes and Data Flow

At build time, Astro reads Markdown collections and structured data, validates them, sorts published entries, and creates static HTML pages.

Primary routes:

- `/` — homepage
- `/work/` — all engineering stories and projects
- `/work/[slug]/` — individual case study
- `/writing/` — technical writing and personal notes
- `/writing/[slug]/` — individual article
- `/404.html` — custom not-found page

Homepage content is assembled from `site.ts`, featured published case studies, selected writing, experience, and education data. Draft content never appears in production output.

## Error Handling and Resilience

- Content-schema failures stop production builds with actionable messages.
- Optional images render a designed fallback block instead of broken image UI.
- Missing optional links omit the action rather than rendering empty controls.
- External links clearly indicate that they leave the site and use safe new-tab attributes when opening a new tab.
- A custom 404 page returns visitors to selected work or the homepage.
- The deployment workflow fails when the production build fails.

## Accessibility, SEO, and Performance

- Semantic landmarks and a logical heading hierarchy.
- A skip-to-content link and visible keyboard focus states.
- WCAG AA color contrast for text and controls.
- Descriptive alternative text for meaningful images; decorative art remains hidden from assistive technology.
- Responsive layouts designed for approximately 375 px, 768 px, and 1440 px viewports.
- Reduced-motion support.
- Unique titles, descriptions, canonical URLs, Open Graph data, and social preview imagery for the homepage, case studies, and articles.
- Sitemap and robots metadata suitable for a public portfolio.
- Optimized images with explicit dimensions to reduce layout shift.
- Minimal client JavaScript and no heavy animation dependency.

## Migration and Deployment

The existing Next.js application will be replaced by the Astro implementation while preserving public content and useful assets. Existing project and article content will be migrated into Markdown and edited for clarity. Because GitHub Pages does not provide application-level server redirects, Astro will generate compatibility pages with canonical targets, immediate refresh behavior, and visible fallback links:

- `/Blog/` → `/writing/`
- `/education/` → `/#about`
- `/work-experience/` → `/#experience`
- `/academic-projects/` → `/work/`

GitHub Actions will build the static Astro output and publish it to GitHub Pages. The repository README will document:

- local installation
- development preview
- production build
- adding a case study
- adding an article
- editing homepage, experience, education, and contact content
- replacing images and the résumé

## Verification

Before deployment, the implementation must pass:

- Astro content validation and TypeScript checks
- Production static build
- Internal link validation and a focused external-link check
- Keyboard-only navigation review
- Reduced-motion review
- Responsive review at phone, tablet, laptop, and wide desktop sizes
- Image, résumé, GitHub, LinkedIn, and email-link verification
- Metadata and social-preview verification
- Browser console review for errors
- Lighthouse-sensitive accessibility and performance review

## Acceptance Criteria

- A recruiter can identify Jayaraman's positioning, current level, and primary strengths from the first viewport.
- The homepage presents selected work before a broad technology inventory.
- Four approved engineering stories are available with consistent narrative structure.
- Employer work contains only public, non-confidential detail.
- Experience, education, contact details, résumé, and external links are accurate and easy to update.
- Technical writing is prominent; book reviews are visually secondary but still accessible.
- Motion is subtle, performant, and disabled appropriately for reduced-motion users.
- The site works at the defined responsive sizes and is fully keyboard navigable.
- A new case study or article can be added by copying and editing a Markdown file.
- The production build deploys successfully to GitHub Pages.
