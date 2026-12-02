type ContentEntry = {
  id: string;
  data: {
    draft: boolean;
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

export function caseStudyEyebrow(data: { company?: string; dateRange?: string }): string {
  if (!data.company) return "Independent project";
  return [data.company, data.dateRange].filter(Boolean).join(" · ");
}
