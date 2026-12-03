---
title: "A reusable perspective on binary search"
summary: "A simple template that reframed binary search as a tool for finding feasible answers, not only values in sorted arrays."
draft: false
publishedAt: 2024-06-15
category: "algorithms"
tags: ["Algorithms", "Binary search", "Problem solving"]
externalUrl: "https://leetcode.com/problems/capacity-to-ship-packages-within-d-days/solutions/769698/python-clear-explanation-powerful-ultimate-binary-search-template-solved-many-problems"
---

While solving the “Capacity to Ship Packages Within D Days” problem, I found a community explanation that changed how I approached binary search.

Binary search is easy to associate only with looking up a value in a sorted collection. The more useful perspective is to define an ordered answer space and a predicate that tells us whether a candidate answer is feasible. Once that boundary is clear, the same template applies to a surprisingly broad family of problems.

The explanation was memorable because it reduced several seemingly different problems to one repeatable idea. It is a reminder that a strong mental model is often more valuable than memorizing individual solutions.
