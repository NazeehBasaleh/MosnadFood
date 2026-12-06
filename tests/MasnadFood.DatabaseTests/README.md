# MasnadFood Database Integration Tests

Reusable SQL Server integration and regression test suite (`DB-001` through `DB-102`) validating `MasnadFood.Core` and `MasnadFood.EF` against an isolated SQL Server test database (`MasnadFood_Test`).

## Coverage Summary

- `DB-001` .. `DB-060`: Core schema, Identity, unique indexes, CHECK constraints, non-cascading deletes, append-only protection for `OrderApproval`/`AuditLog`/`ApplicationUser`, concurrency tokens, UTC timestamps, and EF Core sentinel hardening (`InitialCreate`).
- `DB-061` .. `DB-092`: `OrderPayments` schema, CHECK constraints, unique filtered reversal index, `OperationId` uniqueness, non-cascading FKs, `AppendOnlySaveChangesInterceptor` on `OrderPayment`, recollection after reversal, decimal(18,2) precision & overflow hardening, `DateTimeKind.Utc` validation, reversal reason validation, and net collection SQL aggregations (`AddOrderPayments`).
- `DB-093` .. `DB-102`: Zero-order `Closed -> Completed` completion with NULL export metadata and `DeliveryFee = 0`, rejection of `Exported` without export metadata, rejection of incomplete export pairs, rejection of missing completion metadata or positive delivery fee without export, preservation of normal `Exported -> Completed` historical records, and verification that child-order count invariants remain a future service-layer lock responsibility (`AllowZeroOrderSessionCompletion`).

## Safety Guard

The runner strictly refuses to run unless `MASNADFOOD_TEST_CONNECTION_STRING` targets the isolated `MasnadFood_Test` database (it never runs against `MasnadFood_Dev`, system databases, or production databases).

## How to Run

1. Ensure `20261205203525_InitialCreate`, `20261205213811_AddOrderPayments`, and `20261205221326_AllowZeroOrderSessionCompletion` migrations have been applied to `MasnadFood_Test`.
2. Set the connection string environment variable and run:

```powershell
$env:MASNADFOOD_TEST_CONNECTION_STRING = "Server=localhost;Database=MasnadFood_Test;Trusted_Connection=True;TrustServerCertificate=True;"
dotnet run --project "tests/MasnadFood.DatabaseTests/MasnadFood.DatabaseTests.csproj"
```
