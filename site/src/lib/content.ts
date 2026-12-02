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
        !entry.data.draft && typeof entry.data.featuredOrder === "number",
    )
    .sort(
      (a, b) =>
        (a.data.featuredOrder ?? Number.MAX_SAFE_INTEGER) -
        (b.data.featuredOrder ?? Number.MAX_SAFE_INTEGER),
    );
}
