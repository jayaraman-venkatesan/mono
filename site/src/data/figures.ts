export type Figure = {
  value: string;
  label: string;
  text: string;
  caseStudy?: string;
};

export const figures: Figure[] = [
  {
    value: "10 / 10",
    label: "runs broke conservation at Read Committed",
    text: "payment-witness-lab (pre-alpha) runs a naive read-modify-write against PostgreSQL. Over 10 seeds, ledger entries were lost and the final sum never matched the expected 300. Elle flagged 9 runs; on the tenth the checker ran out of memory, a caveat the write-up keeps.",
  },
  {
    value: "54–61%",
    label: "aborted at Repeatable Read and Serializable, nothing lost",
    text: "The same code at PostgreSQL's Repeatable Read (snapshot isolation) and Serializable fails more than half its transactions instead, mostly serialization failures, and conservation holds. That is the lost-update history: snapshot isolation refuses it, and the application has to retry.",
  },
  {
    value: "> 1M",
    label: "transactions across > 10 engines",
    text: "At Northeastern's Systems Research Group I built deterministic schedule generation and validation in Java and C#, run against relational, document and graph databases to test their Serializable and Snapshot Isolation claims.",
    caseStudy: "database-resilience",
  },
];
