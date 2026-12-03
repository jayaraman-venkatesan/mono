export type Role = {
  title: string;
  start: string;
  end: string;
};

export type Experience = {
  organization: string;
  location: string;
  // Newest first.
  roles: Role[];
  summary: string;
};

export const experience: Experience[] = [
  {
    organization: "United Wholesale Mortgage",
    location: "Pontiac, Michigan",
    roles: [{ title: "Software Development Engineer III", start: "Sep 2024", end: "Present" }],
    summary:
      "Payment service behind a provider-neutral boundary (4–5K transactions a day, about $10M a month), an edge authentication gateway and authorization SDK, event-driven services on Kafka.",
  },
  {
    organization: "Flagstar Bank",
    location: "Troy, Michigan",
    roles: [{ title: "Software Developer", start: "May 2024", end: "Sep 2024" }],
    summary:
      "Insights service across more than 20 AWS-hosted microservices; loan-servicing features for more than 1.3 million users.",
  },
  {
    organization: "Northeastern University",
    location: "Boston, Massachusetts",
    roles: [
      { title: "Research Scientist, Supply Chain Datahub", start: "Aug 2023", end: "May 2024" },
      { title: "Research Assistant, Systems Research Group", start: "May 2023", end: "May 2024" },
    ],
    summary:
      "Deterministic isolation-level testing across database engines; data processing for entity resolution and geospatial analysis of shipments.",
  },
  {
    organization: "Visa",
    location: "Bengaluru, India",
    roles: [
      { title: "Software Engineer, Engineering Apps and Analytics", start: "May 2020", end: "Jul 2022" },
      { title: "Software Engineer Intern", start: "May 2019", end: "Jul 2019" },
    ],
    summary:
      "Real-time validation, reporting and certification tooling, and large-scale data processing on Java, Spring and HDFS.",
  },
];
