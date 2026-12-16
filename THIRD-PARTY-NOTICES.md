# Third-party notices

DunckOps source code is licensed under Apache-2.0. It depends on, or its
published container images include, third-party software that keeps its own
license. This file summarizes the main components; the authoritative terms are
the ones shipped by each project.

## Libraries

| Component | Used by | License |
|---|---|---|
| .NET / ASP.NET Core, EF Core, Microsoft.Extensions.* | API, Worker, agent | MIT |
| Npgsql, Npgsql.EntityFrameworkCore.PostgreSQL | API, Worker | PostgreSQL License |
| MySqlConnector | API, Worker | MIT |
| MongoDB.Driver | API, Worker | Apache-2.0 |
| CassandraCSharpDriver (DataStax) | API, Worker | Apache-2.0 |
| MediatR 12.x | API, Worker | Apache-2.0 |
| FluentValidation | API, Worker | Apache-2.0 |
| Hangfire.Core / Hangfire.AspNetCore / Hangfire.NetCore | Worker | LGPL-3.0 (used unmodified, dynamically linked) |
| Hangfire.PostgreSql | Worker | MIT |
| Serilog | API, Worker | Apache-2.0 |
| OpenTelemetry .NET | API, Worker | Apache-2.0 |
| prometheus-net | API | MIT |
| Swashbuckle.AspNetCore, Microsoft.OpenApi | API | MIT |
| AWSSDK.S3 | API, Worker | Apache-2.0 |
| Azure.Storage.Blobs | API, Worker | MIT |
| SSH.NET | API, Worker | MIT |
| Docker.DotNet | agent | MIT |
| BCrypt.Net-Next | API | MIT |
| Otp.NET | API | MIT |
| Cronos | Worker | MIT |
| Newtonsoft.Json | API, Worker | MIT |
| React, React DOM | web | MIT |
| React Router, TanStack Query, i18next, react-i18next | web | MIT |
| Tailwind CSS, clsx, tailwind-merge | web | MIT |
| Recharts, lucide-react, qrcode.react, cronstrue | web | MIT (lucide-react: ISC) |
| CodeMirror 6, @uiw/react-codemirror | web | MIT |
| @microsoft/signalr, axios | web | MIT / MIT |

Test-only dependencies (xUnit, Moq, NSubstitute, FluentAssertions 7.x,
coverlet) are not distributed.

## Runtime images

The engine runtime images built from the `Dockerfile.*` files at the repository
root include the upstream database servers and tools. They are distributed
under their own licenses, not Apache-2.0:

| Component | License |
|---|---|
| PostgreSQL | PostgreSQL License |
| WAL-G | Apache-2.0 |
| MySQL Community Server | GPL-2.0 (with the Universal FOSS Exception) |
| Percona XtraBackup | GPL-2.0 |
| MariaDB Server, Mariabackup | GPL-2.0 |
| MongoDB Community Server, Database Tools | SSPL-1.0 (server), Apache-2.0 (tools) |
| Apache Cassandra | Apache-2.0 |
| MinIO (Chainguard image) | AGPL-3.0 |

Operators are responsible for checking that their use of each engine complies
with its license, in particular SSPL for MongoDB and AGPL-3.0 for MinIO.
