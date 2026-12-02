---
title: "An edge authentication gateway and authorization SDK"
summary: "An edge authentication gateway, shared identity model, and reusable authorization SDK that removed repeated security logic from downstream services."
draft: false
publishedAt: 2026-09-18
featuredOrder: 2
category: "platform"
company: "United Wholesale Mortgage"
dateRange: "2024–Present"
technologies: [".NET Core", "C#", "OIDC", "JWT", "Cosmos DB"]
context: "Authentication and authorization behavior had to remain consistent as more services joined the platform."
contribution: "Built an edge authentication gateway, shared identity model, and reusable authorization SDK adopted by downstream services."
outcome: "The shared platform removed duplicated security logic and gave services one consistent authorization pattern."
---

## Context

Security behavior becomes harder to reason about when every service interprets identity and permissions independently.

## Challenge

Downstream teams needed a consistent way to authenticate requests and enforce authorization without rebuilding the same security plumbing in each service.

## Contribution

I built an edge authentication gateway, established a shared identity model, and created a reusable authorization SDK that could be adopted across downstream services.

## Technical decisions

The design separated identity verification at the edge from reusable authorization behavior inside services, using OIDC and JWT-based claims with a shared model. Internal service names and private implementation details are intentionally omitted.

## Outcome

Adoption across downstream services removed duplicated security logic and created a more consistent authorization model.

## Technologies

.NET Core, C#, OIDC, JWT, and Cosmos DB.
