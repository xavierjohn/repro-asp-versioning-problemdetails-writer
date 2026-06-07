// Minimal repro for a regression in Asp.Versioning.Http 8.1.1
// (commit 7b4cb60, "Replace registered IProblemDetailsWriter in-place at
// the same index. Fixes #1135").
//
// FIXED in 10.0.0: the Rfc7231ProblemDetailsWriter wrapper and
// TryAddProblemDetailsRfc7231Compliance were removed in commit 9e5f4d34
// ("Remove back-compat workarounds used in .NET 8"). Filed and confirmed-as-fixed
// in dotnet/aspnet-api-versioning#1191.
//
// Setup:
//   1. services.AddProblemDetails()         -> registers DefaultProblemDetailsWriter
//   2. services.AddSingleton<IProblemDetailsWriter, CustomProblemDetailsWriter>()
//                                           -> appends a custom writer
//   3. services.AddApiVersioning()          -> on 8.1.1 only, calls
//                                              TryAddProblemDetailsRfc7231Compliance,
//                                              which swaps Default with the internal
//                                              Rfc7231ProblemDetailsWriter wrapper at the
//                                              SAME index (in 8.1.0 it was appended;
//                                              in 10.0.0 the wrapper is gone entirely).
//
// Final writer order consulted by ProblemDetailsService (first CanWrite=true wins):
//   8.1.0  ->  [Custom, Rfc7231(Default)]   - Custom wins, custom body is written. ✅
//   8.1.1  ->  [Rfc7231(Default), Custom]   - Rfc7231 wins CanWrite (Accept absent / json),
//                                             then delegates WriteAsync to Default. Custom
//                                             is never consulted. ❌
//   10.0.0 ->  [Default, Custom]            - Default wins by virtue of being registered
//                                             first. NOT an Asp.Versioning bug -- this is
//                                             standard ASP.NET Core DI ordering. To make
//                                             Custom win on 10.0.0, register it before
//                                             AddProblemDetails() or Insert(0, ...).
//
// Run:
//   dotnet run                                     # 8.1.1 (default), repros 8.1.1 bug
//   dotnet run -p:AspVersioningVersion=8.1.0      # works (custom writer wins)
//   dotnet run -p:AspVersioningVersion=10.0.0     # works (wrapper gone; see note above)
//
// Probe:
//   curl -s -i http://localhost:5000/problem
//
// Expected on 8.1.0: 404 with body {"writer":"custom","status":404}
// Actual on 8.1.1:   404 with the default RFC 9110 body — custom writer never ran.
//
// On .NET 8/9 the 8.1.1 symptom is worse: the default writer's CanWrite often
// returns false, the wrapper's WriteAsync delegates to it, and the response
// body is completely empty (Content-Length: 0). On .NET 10 the underlying
// ASP.NET Core fix (dotnet/aspnetcore#54158) means the default writer writes
// a body, so the surface symptom changes to "wrong writer wins" -- but the
// custom writer is still silently bypassed on 8.1.1 either way.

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
