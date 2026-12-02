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
  schema: z
    .object({
      ...shared,
      category: z.enum(["platform", "product", "research", "project"]),
      company: z.string().optional(),
      dateRange: z.string().optional(),
      technologies: z.array(z.string()).min(1),
      context: z.string().min(1),
      contribution: z.string().min(1),
      outcome: z.string().min(1),
      repositoryUrl: z.url().optional(),
      externalUrl: z.url().optional(),
    })
    .superRefine((data, context) => {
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
  schema: z
    .object({
      ...shared,
      category: z.enum([
        "research",
        "systems",
        "algorithms",
        "personal-note",
      ]),
      tags: z.array(z.string()).min(1),
      rating: z.number().min(0).max(5).optional(),
      externalUrl: z.url().optional(),
    })
    .superRefine((data, context) => {
      if ((data.image && !data.imageAlt) || (!data.image && data.imageAlt)) {
        context.addIssue({
          code: "custom",
          message: "image and imageAlt must be supplied together",
        });
      }
    }),
});

export const collections = { caseStudies, writing };
