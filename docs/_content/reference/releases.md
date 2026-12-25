---
title: "Branches and Releases"
description: "Which branch makes which release."
---
| Branch | Purpose |
| --- | --- |
| `main` | Development of Jint 5, including breaking changes |
| `4.x` | Compatible correctness and conformance fixes for Jint 4.16 |
| `3.x` | Security and severe-correctness maintenance for the Esprima-based line |

Pull requests target `main` unless they are explicit backports.

Development packages are published to Feedz. See
[Using Jint 5 Preview Packages](../guide/preview-packages.md) for the feed
configuration and installation commands. NuGet releases are created from
version tags on the branch being released.

See [Migrating to Jint 5](../upgrade/index.md) when moving from the `4.x` line.
