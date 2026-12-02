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
