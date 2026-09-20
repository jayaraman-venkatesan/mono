---
title: "How resilient are our databases?"
summary: "What I learned while building deterministic tests for Serializable and Snapshot Isolation behavior across database engines."
draft: false
publishedAt: 2024-07-15
featuredOrder: 2
category: "research"
tags: ["Databases", "Isolation levels", "Systems research", "Testing"]
---

During the summer of 2023, I reached a wall while searching for internships and began questioning why I had pursued a master's degree. That uncertainty helped me recognize that I genuinely enjoyed research. I approached my operating-systems professor and asked whether we could work on a systems problem together.

He was studying isolation-level defects in databases. The topic initially went over my head, but reading OSDI papers showed me how subtle and persistent these defects can be, even in widely used engines.

We decided to create an automated test suite capable of generating large numbers of SQL interleavings and executing them across different database engines. A Java-based validator used graph simulations to predict expected outcomes and became the center of the project.

The system helped us validate Serializable and Snapshot Isolation behavior and investigate defects. More importantly, the work deepened my understanding of databases and affirmed how much I enjoy systems research.
