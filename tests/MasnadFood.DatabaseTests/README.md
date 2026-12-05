# MasnadFood Database Integration Tests

Reusable SQL Server integration and regression test suite (`DB-001` through `DB-060`) validating `MasnadFood.Core` and `MasnadFood.EF` against an isolated SQL Server test database (`MasnadFood_Test`).

## Safety Guard

The runner strictly refuses to run unless `MASNADFOOD_TEST_CONNECTION_STRING` targets the isolated `MasnadFood_Test` database (it never runs against `MasnadFood_Dev`, system databases, or production databases).

## How to Run

1. Ensure `InitialCreate` migration has been applied to `MasnadFood_Test`.
2. Set the connection string environment variable and run:

```powershell
$env:MASNADFOOD_TEST_CONNECTION_STRING = "Server=localhost;Database=MasnadFood_Test;Trusted_Connection=True;TrustServerCertificate=True;"
dotnet run --project "tests/MasnadFood.DatabaseTests/MasnadFood.DatabaseTests.csproj"
```
