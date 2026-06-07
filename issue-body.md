### Describe the bug

A custom `IProblemDetailsWriter` registered between `services.AddProblemDetails()` and `services.AddApiVersioning()` is silently bypassed for problem responses when `Accept` is missing or includes `application/json` / `application/problem+json`. This is a regression from `Asp.Versioning.Http` **8.1.1** ([commit `7b4cb60`](https://github.com/dotnet/aspnet-api-versioning/commit/7b4cb60), follow-up fix for #1135) that still ships in **10.0.0**.

`TryAddProblemDetailsRfc7231Compliance` now swaps `DefaultProblemDetailsWriter` with the internal `Rfc7231ProblemDetailsWriter` wrapper **at the same index** (in 8.1.0 the wrapper was appended at the end). The wrapper sits ahead of any user-registered writer in the order that [`ProblemDetailsService.WriteAsync`](https://github.com/dotnet/aspnetcore/blob/main/src/Http/Http.Extensions/src/ProblemDetailsService.cs) consults — and its `CanWrite` is permissive enough to claim almost every request before user writers ever get asked.

Final writer order seen by `ProblemDetailsService` for the layout above:

| Version | Order | Result |
|---|---|---|
| **8.1.0** | `[Custom, Rfc7231(Default)]` | Custom wins → user's body is written ✅ |
| **8.1.1, 10.0.0** | `[Rfc7231(Default), Custom]` | Wrapper wins `CanWrite` for missing/JSON `Accept`, delegates `WriteAsync` to `DefaultProblemDetailsWriter`, custom writer never runs ❌ |

On .NET 8/9 the symptom is worse: `DefaultProblemDetailsWriter.CanWrite` often returns `false`, the wrapper's `WriteAsync` delegates to it, and the response body is **completely empty** (`Content-Length: 0`). On .NET 10 the [ASP.NET Core fix](https://github.com/dotnet/aspnetcore/pull/54158) means the default writer now writes a body, so the user-visible symptom becomes "wrong writer wins" rather than "empty body" — but the custom writer is still silently bypassed either way.

This is the surfacing of [#1135](https://github.com/dotnet/aspnet-api-versioning/issues/1135)'s acknowledged design limitation (*"It's kind of yucky and I wish I had a better answer… an unsafe assumption to decorate any registered instance"*), now visible to a different category of consumers — anyone who registers a custom `IProblemDetailsWriter` after `AddProblemDetails()` and before `AddApiVersioning()`.

### Expected Behavior

A custom `IProblemDetailsWriter` registered before `AddApiVersioning` should keep its priority. `AddApiVersioning()` should not silently reorder or pre-empt writers the user explicitly registered.

### Steps To Reproduce

Public minimal repro: **https://github.com/xavierjohn/repro-asp-versioning-problemdetails-writer**

```
git clone https://github.com/xavierjohn/repro-asp-versioning-problemdetails-writer
cd repro-asp-versioning-problemdetails-writer/CustomWriterRepro

# Broken (default — 8.1.1)
dotnet run
curl -s -i http://localhost:5127/problem
#   → 404 with the default RFC 9110 body; custom writer never ran ❌

# Works (8.1.0)
dotnet run -p:AspVersioningVersion=8.1.0
curl -s -i http://localhost:5127/problem
#   → 404 with {"writer":"custom","status":404} ✅

# Also works on 8.1.1+ when Accept doesn't match the wrapper's heuristic:
curl -s -i -H "Accept: text/html" http://localhost:5127/problem
#   → 404 with {"writer":"custom","status":404} ✅  (wrapper skips, custom takes over)
```

`Program.cs` (also in the repro repo, ~12 substantive lines):

```csharp
using Asp.Versioning;
using Microsoft.AspNetCore.Http;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddSingleton<IProblemDetailsWriter, CustomProblemDetailsWriter>();
builder.Services.AddApiVersioning();

var app = builder.Build();
app.UseStatusCodePages();
app.MapGet("/problem", () => Results.Problem(statusCode: 404, title: "not found"));
app.Run();

internal sealed class CustomProblemDetailsWriter : IProblemDetailsWriter
{
    public bool CanWrite(ProblemDetailsContext context) => true;

    public ValueTask WriteAsync(ProblemDetailsContext context)
    {
        var response = context.HttpContext.Response;
        response.ContentType = "application/problem+json";
        return new ValueTask(response.WriteAsync(
            $$"""{"writer":"custom","status":{{response.StatusCode}}}"""));
    }
}
```

### Exceptions (if any)

None — the failure is silent, which is what makes this nasty to diagnose in larger apps.

### .NET Version

10.0.300

### Anything else?

* **ASP.NET Core version:** 10.0.8
* **OS:** Windows 11 (also reproduces on Linux based on identical SDK + package behavior)
* **Affected versions:** `Asp.Versioning.Http` 8.1.1 → 8.1.1 (last 8.x), 10.0.0 (current). 8.1.0 is unaffected.
* **Bisects to:** [`7b4cb60`](https://github.com/dotnet/aspnet-api-versioning/commit/7b4cb60) "Replace registered IProblemDetailsWriter in-place at the same index. Fixes #1135"
* **Real-world impact discovered in:** a Trellis-based service (`xavierjohn/BuberDinner`) where the side effect is empty 401/403/404/422 bodies — exact same root cause.

#### Suggested directions

1. Now that .NET 10 ships [the upstream fix](https://github.com/dotnet/aspnetcore/pull/54158), drop `Rfc7231ProblemDetailsWriter` from the `net10.0` TFM entirely — the workaround it provides is no longer needed. (You noted in #1135 you intended to do this once .NET 10 shipped.)
2. If the wrapper must stay (for `net8.0`/`net9.0`), have its `WriteAsync` actually write the problem body itself instead of delegating, so the response is never empty even when the inner writer's strict `CanWrite` returns false.
3. Or tighten the wrapper's `CanWrite` to match the inner writer's so it never pre-empts user-registered writers — and register it via `TryAddEnumerable` rather than replacing-by-index so user writers retain priority.

Happy to send a PR for any of these once you've picked a direction.
