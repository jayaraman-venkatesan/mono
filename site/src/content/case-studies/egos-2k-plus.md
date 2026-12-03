---
title: "Building a microkernel in roughly 3,000 lines"
summary: "An extension of Cornell's EGOS-2000 for RISC-V with threading, file-system support, virtual memory, and multilevel feedback queue scheduling."
draft: false
publishedAt: 2024-02-17
category: "project"
technologies: ["C", "RISC-V", "MLFQ", "Virtual memory"]
context: "A compact teaching operating system makes kernel behavior small enough to inspect while remaining rich enough to extend."
contribution: "Extended EGOS-2000 with user-level threading, file-system support, page-table support, and multilevel feedback queue scheduling."
outcome: "Produced a working microkernel extension in roughly 3,000 lines while developing a deeper understanding of kernel internals."
repositoryUrl: "https://github.com/jayaraman-venkatesan/EGOS-2k-plus"
---

## Context

EGOS-2000 is a compact RISC-V operating system designed to make the layers of an operating system understandable.

## Challenge

The project had to add meaningful process, memory, scheduling, and file-system capabilities without losing the clarity of the small original system.

## Contribution

I added user-level threading, file-system support, page-table support, and process scheduling based on a multilevel feedback queue.

## Technical decisions

The extensions preserved the layered organization of the original microkernel and kept each kernel mechanism small enough to inspect and debug.

## Outcome

The resulting EGOS-2k+ implementation delivered a working operating-system extension in roughly 3,000 lines of C.

## Technologies

C, RISC-V, multilevel feedback queue scheduling, and virtual memory.
