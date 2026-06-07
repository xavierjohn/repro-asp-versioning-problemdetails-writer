# Repro: custom IProblemDetailsWriter bypassed after AddApiVersioning (8.1.1)

Minimal repro for a regression that exists **only in `Asp.Versioning.Http` 8.1.1**.
**Fixed in 10.0.0** (the `Rfc7231ProblemDetailsWriter` wrapper and
`TryAddProblemDetailsRfc7231Compliance` were removed in
[commit `9e5f4d34`](https://github.com/dotnet/aspnet-api-versioning/commit/9e5f4d34),
"Remove back-compat workarounds used in .NET 8"). Filed as
[dotnet/aspnet-api-versioning#1191](https://github.com/dotnet/aspnet-api-versioning/issues/1191),
closed as already-fixed in 10.0.0.

Kept here as a record of the 8.1.1 patch-version regression in case anyone needs
to back-port a fix for `release/8.1`.

## TL;DR

When a custom `IProblemDetailsWriter` is registered between
`services.AddProblemDetails()` and `services.AddApiVersioning()`, the custom
writer is silently bypassed for every problem response **on 8.1.1**. The
internal `Rfc7231ProblemDetailsWriter` wrapper introduced by
`TryAddProblemDetailsRfc7231Compliance` is inserted at the position of the
default writer (in 8.1.0 it was appended), so it sits ahead of the user's
custom writer in the order that `ProblemDetailsService` consults.

## Run

```
dotnet run                                  # 8.1.1 (default), repros bug
dotnet run -p:AspVersioningVersion=8.1.0    # works (custom writer wins)
dotnet run -p:AspVersioningVersion=10.0.0   # works (wrapper removed)
```

Probe:

```
curl -s -i http://localhost:5000/problem
```

## Expected vs actual

| Version  | Body                                                                            |
| -------- | ------------------------------------------------------------------------------- |
| **8.1.0** | `{"writer":"custom","status":404}` ✅                                           |
| **8.1.1** | default RFC 9110 body — custom writer never runs ❌ (wrapper hijacks via `CanWrite`) |
| **10.0.0** | default RFC 9110 body — but this is **expected** ASP.NET Core DI ordering, not Asp.Versioning interference. To make the custom writer win on 10.0.0, register it before `AddProblemDetails()` or insert it at index 0 of the `IServiceCollection`. |

On .NET 8/9 with 8.1.1 the symptom is worse: `DefaultProblemDetailsWriter.CanWrite`
often returns `false`, the wrapper's `WriteAsync` delegates to it, and the response
body ends up **completely empty** (`Content-Length: 0`). On .NET 10 the
[ASP.NET Core fix for #52577](https://github.com/dotnet/aspnetcore/pull/54158)
means the default writer now writes a body, so the surface symptom on .NET 10 with
8.1.1 changes from "empty body" to "wrong writer wins". Either way the custom
writer is bypassed on 8.1.1.

## Root cause (8.1.1)

[`Rfc7231ProblemDetailsWriter`](https://github.com/dotnet/aspnet-api-versioning/blob/release/8.1/src/AspNetCore/WebApi/src/Asp.Versioning.Http/Rfc7231ProblemDetailsWriter.cs)
has a permissive `CanWrite` (returns `true` for missing `Accept` or JSON Accept)
but its `WriteAsync` only delegates to the wrapped default writer. Because
[`ProblemDetailsService.WriteAsync`](https://github.com/dotnet/aspnetcore/blob/main/src/Http/Http.Extensions/src/ProblemDetailsService.cs)
picks the first writer whose `CanWrite` returns true, the wrapper "claims" every
problem request from missing/JSON Accept clients and prevents any downstream
custom writer from ever running.

Commit
[`7b4cb60`](https://github.com/dotnet/aspnet-api-versioning/commit/7b4cb60)
(["Replace registered IProblemDetailsWriter in-place at the same index. Fixes #1135"](https://github.com/dotnet/aspnet-api-versioning/issues/1135))
moved the wrapper from "appended at the end" to "in place of the default
writer". That fixed one ordering case (custom writer registered before
`AddApiVersioning`) and broke another (custom writer registered between
`AddProblemDetails()` and `AddApiVersioning()`).

The whole `Rfc7231ProblemDetailsWriter` mechanism was a workaround for
[dotnet/aspnetcore#52577](https://github.com/dotnet/aspnetcore/issues/52577),
fixed upstream in
[dotnet/aspnetcore#54158](https://github.com/dotnet/aspnetcore/pull/54158) and
ultimately removed from `Asp.Versioning.Http` for the `net10.0` TFM in
[commit `9e5f4d34`](https://github.com/dotnet/aspnet-api-versioning/commit/9e5f4d34).

## Environment

* SDK: .NET 10.0.300
* OS: Windows 11 (also reproduces on Linux)
* Package under test: `Asp.Versioning.Mvc.ApiExplorer`
  (transitively pulls `Asp.Versioning.Http`, which is where the regression
  lives)

