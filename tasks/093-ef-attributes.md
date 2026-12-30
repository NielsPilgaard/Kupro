---
title: 'Task 093: EF rules as attributes on the entity'
description: >-
  Column lengths, table names, keys and plain indexes are set in a configuration class away from the property they
  describe. Move them to attributes on the entity, as ADR-002 IMP-003 says. The database does not change.
status: 'Todo'
phase: 1
depends_on: ['091']
purpose: 'Implementation spec for task 093.'
---

# Task 093: EF rules as attributes on the entity

## TL;DR

- **Why**: to learn how long a title may be, you have to read a second class. An attribute sits on the property itself.
- **What**: move every EF rule that has an attribute from `IEntityTypeConfiguration` to the entity.
- **Where**: the 28 entity files under `src/Kupro.Api` that still set such rules in a configuration class. `Decision.cs`
  is done and shows the pattern.
- **Not**: any change to the database, a migration, or new navigation properties to make more attributes possible.

## Scope

The rule itself is [ADR-002](../docs/adr/ADR-002-backend-stack.md) IMP-003. Counted on 2026-12-30, without migrations:

| In the configuration | Uses | On the entity |
|---|---:|---|
| `HasMaxLength` | 148 | `[MaxLength]` |
| `HasIndex` without a filter or method | 86 | `[Index]` |
| `ToTable` | 28 | `[Table]` |
| `HasPrecision` | 12 | `[Precision]` |
| `HasKey` | 8 | `[PrimaryKey]`, or `[Key]` for one column |
| `HasColumnType("jsonb")` | 7 | `[Column(TypeName = "jsonb")]` |
| `IsConcurrencyToken` | 1 | `[ConcurrencyCheck]` |

These stay in the configuration class, because no attribute can express them here:

- foreign keys: they are composite with the workspace (`HasWorkspaceForeignKey`, ADR-009) and have no navigation property
- conversions, including enums stored as text; the length of such a column still moves to `[MaxLength]`
- indexes with a filter or a method (GIN), computed columns and default values in the database
- shadow properties, such as the row version on an issue

Delete a configuration class that ends up empty.

## Acceptance criteria

- [ ] `dotnet ef migrations has-pending-model-changes --project src/Kupro.Api` reports no changes, and no migration is added.
- [ ] No rule from the table is left in a configuration class, except on a shadow property or where an attribute gives a
      different model. Each of those has a comment that says why.
- [ ] The OpenAPI document is unchanged.

## Testing

- The model check above after each feature folder, so a difference is easy to place.
- The existing integration tests, unchanged. No new tests: behaviour stays the same.
