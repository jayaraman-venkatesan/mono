---
title: "A provider-neutral payment service"
summary: "A feature-flagged, provider-neutral payment service with Stripe behind the boundary, so callers do not depend on the payment provider."
draft: false
publishedAt: 2026-09-19
featuredOrder: 1
category: "platform"
company: "United Wholesale Mortgage"
dateRange: "2024–Present"
technologies: [".NET Core", "C#", "Stripe", "Feature flags"]
context: "Payment infrastructure needs reliability today without making tomorrow's provider decisions irreversible."
contribution: "Designed a feature-flagged service with a pluggable vendor abstraction and integrated Stripe APIs."
outcome: "The service supports 4–5K transactions per day and roughly $10M in monthly payment volume."
---

## Context

Payment systems sit at the intersection of operational reliability and changing business constraints. Provider-specific logic can make future migrations risky and expensive.

## Challenge

The service needed to support existing payment volume while allowing providers to change without forcing callers to understand vendor-specific behavior.

## Contribution

I designed a feature-flagged payment service around a pluggable provider boundary and integrated Stripe behind that interface. The boundary kept orchestration separate from provider details and allowed migration behavior to be controlled safely.

## Technical decisions

The public description focuses on the provider abstraction, feature-controlled rollout, and separation between payment orchestration and vendor integration. Internal service names and private implementation details are intentionally omitted.

## Outcome

The service supports 4–5K transactions per day and roughly $10M in monthly payment volume. This public case study intentionally omits internal system names and implementation details.

## Technologies

.NET Core, C#, Stripe APIs, and feature flags.
