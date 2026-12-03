---
title: "Tracing forced labor through global supply chains"
summary: "A search and mapping experience that connects forced-labor evidence to a network of more than 100,000 companies."
draft: false
publishedAt: 2026-09-17
featuredOrder: 3
category: "product"
company: "Northeastern University — Supply Chain Datahub"
dateRange: "2023–2024"
technologies: ["React", "Django", "Python", "Airflow", "PostgreSQL", "Slurm"]
context: "Investigators needed to connect evidence of forced labor with companies and shipments across complex global supply chains."
contribution: "Built full-stack search and mapping capabilities and supported entity resolution over a 10-million-row shipment dataset."
outcome: "The platform supports investigation across a network of more than 100,000 companies."
externalUrl: "https://supplytrace.org"
---

## Context

Evidence about forced labor is fragmented across reports, shipment records, and corporate relationships. SupplyTrace brings those signals together for researchers and the public.

## Challenge

The product needed to make a large, imperfect supply-chain dataset searchable and understandable without losing the evidence behind each relationship.

## Contribution

I built React and Django product capabilities for search and geographic exploration, and worked on entity resolution over a 10-million-row shipment dataset using Python data pipelines.

## Technical decisions

The system separated interactive product requests from scheduled data processing, using Airflow and Slurm-backed workflows to prepare evidence for PostgreSQL and the web application.

## Outcome

The resulting experience supports investigation across a network of more than 100,000 companies while keeping the underlying forced-labor evidence visible.

## Technologies

React, Django, Python, Airflow, PostgreSQL, and Slurm.
