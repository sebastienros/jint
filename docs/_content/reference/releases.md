---
title: "Branches and releases"
description: "Which branch makes which release."
---
| Branch | Purpose |
| --- | --- |
| `main` | Development of Jint 5, including breaking changes |
| `4.x` | Fixes for Jint 4, without breaking changes |
| `3.x` | Security and severe-correctness maintenance for the Esprima-based line |

Pull requests target `main` unless they are explicit backports.

Development packages are published to Feedz. See
[Preview packages](../guide/preview-packages.md) for the feed
configuration and installation commands. NuGet releases are created from
version tags on the branch being released.

See [Upgrade from 4.x](../upgrade/index.md) when you move to Jint 5.
