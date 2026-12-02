---
title: "Event notification with change data capture"
summary: "A near-real-time notification service that uses change data capture and Kafka to process database events without polling application workflows."
draft: false
publishedAt: 2023-08-06
category: "project"
technologies: ["Java", "Spring Boot", "Kafka", "AWS"]
context: "Workflow events stored in a database needed to become timely customer notifications without tightly coupling producers and consumers."
contribution: "Designed a change-data-capture pipeline with Kafka messaging and Spring Boot consumers for event classification and delivery."
outcome: "Created an asynchronous design for processing success and failure events and routing notifications according to subscriptions."
repositoryUrl: "https://github.com/jayaraman-venkatesan/kafka-confluent-CDC-project"
---

## Context

Customer workflows continuously add success and failure events to a database, and subscribers need near-real-time notifications about the outcomes they care about.

## Challenge

The notification path needed to observe changes without adding load to the source workflow and had to decouple event production from email delivery.

## Contribution

I designed a change-data-capture pipeline with Kafka for event messaging and Spring Boot consumers for classifying and delivering notifications.

## Technical decisions

Change data capture separates database observation from the application workflow, while the message queue gives consumers an asynchronous boundary for processing and retries.

## Outcome

The project produced a documented design and implementation for routing success and failure notifications according to user subscription preferences.

## Technologies

Java, Spring Boot, Kafka, and AWS-compatible email delivery.
