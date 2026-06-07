# Repro: custom IProblemDetailsWriter bypassed after AddApiVersioning (8.1.1+)

Minimal repro for a `Asp.Versioning.Http` regression introduced in **8.1.1** and
still present in **10.0.0**.

## TL;DR

When a custom `IProblemDetailsWriter` is registered between
`services.AddProblemDetails()` and `services.AddApiVersioning()`, the custom
writer is silently bypassed for every problem response. The internal
`Rfc7231ProblemDetailsWriter` wrapper introduced by
`TryAddProblemDetailsRfc7231Compliance` is inserted at the position of the
default writer (in 8.1.0 it was appended), so it sits ahead of the user's
custom writer in the order that `ProblemDetailsService` consults.

## Run

```
dotnet run                                  # 8.1.1 (default), repros bug
dotnet run -p:AspVersioningVersion=8.1.0    # works (custom writer wins)
```

Probe:

```
curl -s -i http://localhost:5000/problem
```

## Expected vs actual

| Version          | Body                                |
| ---------------- | ----------------------------------- |
| **8.1.0**        | `{"writer":"custom","status":404}` ✅ |
| **8.1.1, 10.x**  | the default RFC 9110 body — custom writer never runs ❌ |

On .NET 8/9 the symptom is worse: `DefaultProblemDetailsWriter.CanWrite` often
returns `false`, the wrapper's `WriteAsync` delegates to it, and the response
body ends up **completely empty** (`Content-Length: 0`). On .NET 10 the
[ASP.NET Core fix for #52577](https://github.com/dotnet/aspnetcore/pull/54158)
means the default writer now writes a body, so the surface symptom changes from
"empty body" to "wrong writer wins" — but the custom writer is still silently
bypassed either way.

## Root cause

[`Rfc7231ProblemDetailsWriter`](https://github.com/dotnet/aspnet-api-versioning/blob/main/src/AspNetCore/WebApi/src/Asp.Versioning.Http/Rfc7231ProblemDetailsWriter.cs)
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

## Suggested directions

* Now that .NET 10 ships the upstream fix
  ([dotnet/aspnetcore#54158](https://github.com/dotnet/aspnetcore/pull/54158)),
  drop `Rfc7231ProblemDetailsWriter` from the `net10.0` TFM altogether — the
  workaround it provides is no longer needed.
* If the wrapper must stay, tighten its `CanWrite` to mirror the default
  writer's so it does not pre-empt other writers, and/or register the wrapper
  via `TryAddEnumerable` after the default writer so user writers retain
  priority.
* Alternatively, the wrapper's `WriteAsync` could write the problem body itself
  instead of delegating, so at least the response is never empty.

## Environment

* SDK: .NET 10.0.300 (`global.json` not pinned)
* OS: Windows 11 (also reproduces on Linux)
* Package under test: `Asp.Versioning.Mvc.ApiExplorer`
  (transitively pulls `Asp.Versioning.Http`, which is where the regression
  lives)
