---
title: "Deterministic isolation testing across database engines"
summary: "Deterministic transaction testing used to validate Serializable and Snapshot Isolation behavior across database engines."
draft: false
publishedAt: 2026-09-16
featuredOrder: 4
category: "research"
company: "Northeastern University, Systems Research Group"
dateRange: "2023–2024"
technologies: ["Java", "C#", "MySQL", "PostgreSQL", "MongoDB", "Dgraph"]
context: "Database isolation guarantees can diverge from their documented behavior under carefully arranged concurrent transactions."
contribution: "Developed deterministic test generation and validation across relational, document, and graph database systems."
outcome: "The research executed more than one million transactions across more than ten database engines and validated Serializable and Snapshot Isolation behavior."
---

## Context

Applications depend on database isolation guarantees, but subtle implementation defects can appear only under specific transaction interleavings.

## Challenge

The research needed a repeatable way to generate concurrent histories, execute them across very different database engines, and decide whether the observed results were valid.

## Contribution

I developed deterministic test generation and validation tooling in Java and C#, adapting execution across relational, document, and graph database systems.

## Technical decisions

The approach made transaction schedules reproducible and compared observed histories with modelled expectations for Serializable and Snapshot Isolation behavior.

## Outcome

The work executed more than one million transactions across more than ten database engines and surfaced isolation-level behavior for systematic validation.

## Technologies

Java, C#, MySQL, PostgreSQL, MongoDB, and Dgraph.
