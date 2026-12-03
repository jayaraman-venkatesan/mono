---
title: "Building an operating system in roughly 3,000 lines"
summary: "Lessons from extending Cornell's compact EGOS-2000 microkernel with threading, scheduling, exceptions, and virtual memory."
draft: false
publishedAt: 2024-07-01
featuredOrder: 3
category: "systems"
tags: ["Operating systems", "RISC-V", "Microkernel", "EGOS-2k+"]
---

During my master's program at Northeastern University, I had the opportunity to explore operating-system implementation in depth. The highlight was developing EGOS-2k+, a lightweight microkernel for RISC-V systems.

EGOS-2k+ incrementally expands EGOS-2000, a 2,000-line operating system originally created by Yunhao Zhang at Cornell University. Working from a deliberately compact foundation made it possible to understand the system as a whole while adding richer behavior.

We added a user-level threading library with cooperative scheduling. We also implemented a kernel scheduler using a multilevel feedback queue, system calls through environment calls, and exception handling for user and system processes.

The virtual-memory work added a two-level page table for address translation. Together, these additions made the system more capable while preserving the educational clarity of the original design.

I am grateful for Professor Cheng Tan's guidance and Yunhao Zhang's foundational work. The experience deepened my understanding of operating systems and affirmed my interest in systems engineering.
