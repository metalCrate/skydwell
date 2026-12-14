---
title: "ADR 0002 \u2014 .NET 8, inline storage and asset baking"
status: accepted
last_verified: "2026-12-14"
sources:
  - "../INDEX.md"
---

# ADR 0002 — .NET 8, inline storage and asset baking

Target net8.0 with C# 12 and keep unsafe blocks disabled in the shared build configuration. Store four receiver-arrival slots in a managed `InlineArray` of value types. `SimCli` validates and compiles YAML into versioned `.simdef` files. `SimCore` reads the baked packs. See the [build templates](../BUILD_ENFORCEMENT.md).
