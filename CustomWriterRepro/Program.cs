// Minimal repro for a regression in Asp.Versioning.Http 8.1.1
// (commit 7b4cb60, "Replace registered IProblemDetailsWriter in-place at
// the same index. Fixes #1135") that still ships in 10.0.0.
//
// Setup:
//   1. services.AddProblemDetails()         -> registers DefaultProblemDetailsWriter
//   2. services.AddSingleton<IProblemDetailsWriter, CustomProblemDetailsWriter>()
//                                           -> appends a custom writer
//   3. services.AddApiVersioning()          -> calls TryAddProblemDetailsRfc7231Compliance,
//                                              which swaps Default with the internal
//                                              Rfc7231ProblemDetailsWriter wrapper at the
//                                              SAME index (in 8.1.0 it was appended).
//
// Final writer order consulted by ProblemDetailsService (first CanWrite=true wins):
//   8.1.0  ->  [Custom, Rfc7231(Default)]   - Custom wins, custom body is written. ✅
//   8.1.1+ ->  [Rfc7231(Default), Custom]   - Rfc7231 wins CanWrite (Accept absent / json),
//                                             then delegates WriteAsync to Default. Custom
//                                             is never consulted. ❌
//
// Run:
//   dotnet run                                     # 8.1.1 (default), repros bug
//   dotnet run -p:AspVersioningVersion=8.1.0      # works (custom writer wins)
//
// Probe:
//   curl -s -i http://localhost:5000/problem
//
// Expected: 404 with body {"writer":"custom","status":404}
// Actual on 8.1.1+: 404 with the default RFC 9110 body — custom writer never ran.
//
// On .NET 8/9 the symptom is worse: the default writer's CanWrite often returns
// false, the wrapper's WriteAsync delegates to it, and the response body is
// completely empty (Content-Length: 0). On .NET 10 the underlying ASP.NET Core
// fix (dotnet/aspnetcore#54158) means the default writer now writes a body, so
// the user only sees "wrong writer wins" rather than "empty body" — but the
// custom writer is still silently bypassed either way.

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
