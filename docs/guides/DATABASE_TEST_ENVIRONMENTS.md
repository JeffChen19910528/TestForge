# Disposable databases

A suite can ask for a database that TestForge creates for the run and removes afterwards.

```json
"database": { "provider": "postgres", "reset": "test",
  "schema": ["create table orders(id int primary key, sku varchar(20))"],
  "seed": ["insert into orders values (1, 'seeded')"] }
```

| provider | How | Default image |
| --- | --- | --- |
| sqlite | a temporary file | - |
| postgres | a Docker container | `postgres:17-alpine` |
| sqlserver | a Docker container; requires `"acceptEula": true` | `mcr.microsoft.com/mssql/server:2022-latest` |

`"reset": "test"` recreates the database before each test. There is deliberately no option to connect to an existing
server, so resetting and cleaning up cannot touch real data. Containers left by a crashed run are removed later.
Examples: `examples/db-postgres`, `examples/db-sqlserver`.
