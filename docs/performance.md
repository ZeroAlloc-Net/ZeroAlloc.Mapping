---
id: performance
title: Performance
description: Zero-allocation internals, allocation-budget table, and Native AOT compatibility.
sidebar_position: 11
---

# Performance

## Why zero-alloc?

The generator emits direct property assignments at compile time. There is no reflection, no `Expression<Func<>>` compilation, no per-call dictionary lookup, and no virtual dispatch through a runtime mapper interface. A flat `Map(src)` resolves to a single `new Dst(src.A, src.B, ...)` expression.

Per-call allocation therefore reduces to:

- The destination instance itself (24 B for a record of an int or a string, 32 B for one of an int and a string).
- Any conversion path's BCL allocations (`decimal.Parse` with a non-Invariant culture, `int.Parse(string)`, etc.).
- Zero closure or delegate overhead — the generated body is plain straight-line code.

`[TryMap<,>]` allocates the destination and nothing else: `Result<TDestination, MappingError>` and `MappingError` are structs, so a successful call costs the same as the hand-written constructor call. A failed call pays for the exception the destination's constructor threw. `[BeforeMap]`/`[AfterMap]` hooks add nothing if the bodies are empty.

## Allocation budget

Every entry below is enforced by `tests/ZeroAlloc.Mapping.Tests/AllocationBudgetTests.cs` and is exact: the test measures the call and compares with equality, so a single extra object fails it. Where the figure is the cost of the destination, the test also measures a hand-built destination and requires the same number. Numbers are for .NET 10.

| Path | Bytes per call | What it is |
|---|---|---|
| `[Map<,>]` flat | 32 | The destination record (an int and a string) |
| `[TryMap<,>]` happy | 24 | The destination record; the result struct adds nothing |
| `[TryMap<,>]` nested | 56 | The outer and the nested destination |
| `[TryMap<,>]` nested collection, 2 elements | 112 | The destination, its array and two element records |
| `[TryMap<,>]` deny | 336 | The exception the constructor throws; no hand-built equivalent |
| `[Map<,>]` with hooks | 32 | Empty `[BeforeMap]`/`[AfterMap]` add nothing |
| `[ReverseMap<,>]` forward | 24 | Same as flat, desugars to `[Map<,>]` |
| `[Map<,>]` flatten | 24 | `Outer.Nested.Value` is a property access, no allocation |
| `[Map<,>]` update-in-place | 0 | The caller supplies the destination; only field writes |
| `[Map<,>]` with `[MappingCulture]` | 64 | The destination plus what `decimal.Parse` allocates for a non-Invariant culture; the same as calling it by hand |
| `[PolymorphicMap<,>]` dispatch | 24 | The destination record; the type test allocates nothing |
| `[Map<,>]` `List<T>` overload, 50 elements | 2056 | A sized list and its array (456 B) plus 50 destination records |
| `[Map<,>]` `IEnumerable<T>` lazy | 72 | The `Enumerable.Select` iterator; the same as a hand-written `Select` |
| `[Map<,>(CycleSafe = true)]`, self-cycle | 248 | The tracker dictionary after one entry plus the destination |
| `[Map<,>(DeepClone = true)]` `List<T>` of 50 | 2088 | A sized list plus 50 cloned elements and the destination |
| `[Map<,>(DeepClone = true, CycleSafe = true)]`, 10-node ring | 1312 | The tracker grown to ten entries plus ten clones |

`tests/ZeroAlloc.Mapping.Tests/TryMapCollectionBudgetTests.cs` holds the top-level `TryMap` collection overloads to their destination in the same way, over 16 elements that all succeed: a `List<T>` source, or an `IEnumerable<T>` source that knows its count, costs 568 B (a sized list and 16 records; an iterator that cannot report its count grows the list from the default capacity and costs more), a `T[]` or an `IReadOnlyList<T>` source 536 B (an array and 16 records). The failure list is created when the first element fails, so the happy path pays nothing for it.

`tests/ZeroAlloc.Mapping.Tests/NestedCollectionBudgetTests.cs` holds a nested collection member to exactly its destination. Each budget is the measured cost of building the same destination by hand, so there is no headroom: a LINQ iterator, a closure or a re-grown list fails the test.

| Nested collection member, 16 elements | Budget | Covers |
|---|---|---|
| `[Map<,>]` | destination | `List<T>`, `T[]`, `IList<T>`, `IReadOnlyList<T>`, `ICollection<T>`, `IReadOnlyCollection<T>`, `IEnumerable<T>`, and `List<T>` into `T[]` |
| `[Map<,>]` update-in-place | destination list | `List<T>` member |
| `[Map<,>]` / `[TryMap<,>]` element conversion | destination | `List<int>` into `List<long>`, `int[]` into `long[]` |
| `[Map<,>(CycleSafe = true)]` | tracker + destination | `List<T>` and `T[]` members |
| `[Map<,>(DeepClone = true)]` | destination | `List<T>` and `T[]` members |
| `[Map<,>(DeepClone = true, CycleSafe = true)]` | tracker + destination | `List<T>` of `T[]` members |

The deny path has no hand-built equivalent, so its 336 B is pinned as measured. It is the exception object, its message and its stack trace, which is why a deny-heavy workload should not be a hot path.

## Methodology

The gates use `AllocationGate` from the [`ZeroAlloc.TestHelpers`](https://www.nuget.org/packages/ZeroAlloc.TestHelpers) package, which the test projects reference as source.

```csharp
public static long MeasureBytesPerCall(int iterations, Action action);
public static void AssertBudget(int budgetBytes, int iterations, Action action, string label);
```

`MeasureBytesPerCall` runs the action until tiered compilation has settled and two consecutive windows read the same, then returns the bytes allocated per call, taken from the thread-local `GC.GetAllocatedBytesForCurrentThread()` counter. Waiting for tier-up matters: the first calls run unoptimised code, and the JIT puts an object that never leaves the optimised method on the stack, so a gate that measured too early or let the result be discarded would read a figure that the running application never sees. `AssertBudget` is an upper bound, not an equality. The mapping gates compare `MeasureBytesPerCall` with an exact figure.

Typical use:

```csharp
private static object? s_sink;

[Fact]
public void Map_FlatRecord_AllocatesExactlyTheDestination()
{
    var req = new OrderRequest(42, "n");
    var generated = AllocationGate.MeasureBytesPerCall(1000, () => s_sink = BudgetMappings.Map(req));
    var handBuilt = AllocationGate.MeasureBytesPerCall(1000, () => s_sink = new Order(req.Id, req.Notes));
    Assert.Equal(32, generated);
    Assert.Equal(generated, handBuilt);
}
```

The result is written to a field so it escapes; a discarded result can be stack-allocated and would read 0. The AOT smoke sample under `samples/ZeroAlloc.Mapping.AotSmoke/` pins a flat `Map` (32 B) and a `TryMap` (24 B) exactly with `MeasureBytesPerCall` in a published Native AOT binary. The figures equal the JIT ones.

## Native AOT

Fully compatible. The AOT smoke binary at `samples/ZeroAlloc.Mapping.AotSmoke/` exercises every feature documented across the rest of the manual under `<PublishAot>true</PublishAot>` and treats trim/AOT warnings (`IL2026`, `IL2067`, `IL2075`, `IL2091`, `IL3050`, `IL3051`) as errors. CI's `aot-smoke` job is the ground truth: if the binary publishes and runs there, AOT is fine.

One configuration note: `[MappingCulture]` requires real culture data, so the AOT sample sets:

```xml
<InvariantGlobalization>false</InvariantGlobalization>
```

Without it, `CultureInfo.GetCultureInfo("nl-NL")` resolves to the invariant culture and `decimal.Parse("12,34")` will misparse. If your AOT app does not use `[MappingCulture]`, leave invariant globalization on and ship a smaller binary.

The generator emits no reflection, no `MakeGenericType`, no `Activator.CreateInstance`, and no expression compilation. There is nothing for the trimmer to be uncertain about.

## Comparison with reflection-based mappers

Reflection-based mappers (AutoMapper, Mapster's expression mode) build a runtime expression tree the first time a pair is mapped and cache it. That has three costs source generators avoid:

- **Startup**: the first call pays an expression-compilation hit (tens of milliseconds in pathological cases). The generator's first call is the same as the millionth — straight-line code, JITted once.
- **Allocations**: cached expression trees still box value-typed property reads in some configurations and allocate per-call closures over rule lookups. The generator's emitted body has no boxing and no closures.
- **AOT compatibility**: reflection-based mappers either don't work under Native AOT or require extensive `[DynamicallyAccessedMembers]` annotations and trim hints. Source generators emit code the trimmer can see and prove safe.

Mapperly is the closest peer — also a source generator, also zero-reflection. Concrete BenchmarkDotNet numbers comparing all four (ZeroAlloc.Mapping, Mapperly, AutoMapper, hand-written) are below.

## Benchmarks

### Methodology

The harness lives at `benchmarks/ZeroAlloc.Mapping.Benchmarks/`. It compares four mappers across seven scenarios using BenchmarkDotNet's default JIT job on .NET 10, with `[MemoryDiagnoser]` enabled. The results below ran out of process in three launches on an otherwise idle machine, pinned to two performance cores; `Ratio` is each row's mean time relative to the hand-written mapper in the same run. Each scenario uses identical source/destination types across all mappers; AutoMapper's `IMapper` is built once in `[GlobalSetup]` so profile compilation is excluded from per-iteration cost. Hand-written rows use inline `new Dst(...)` with no helper indirection.

AutoMapper 16.x is commercially licensed; the benchmark project is dev-only and not distributed (`IsPackable=false`). Cited numbers are evaluation-fair-use only.

### Results

<!-- BENCH:START -->
_Last refreshed: 2026-10-17_

```

BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.9711)
12th Gen Intel Core i9-12900HK 2.50GHz, 1 CPU, 20 logical and 14 physical cores
.NET SDK 10.0.402
  [Host]     : .NET 10.0.13 (10.0.13, 10.0.1326.50504), X64 RyuJIT x86-64-v3
  Job-WGASOM : .NET 10.0.13 (10.0.13, 10.0.1326.50504), X64 RyuJIT x86-64-v3

Affinity=00000000000000010100  LaunchCount=3  

```

> Allocations are exact. Speed is shown as same-run ratios against the hand-written mapper; absolute timings are not published.

### FlatIdentity

| Method | Ratio | Allocated |
|---|---:|---:|
| HandWritten_ | 1.00 | 72 B |
| ZeroAlloc_ | 0.96 | 72 B |
| Mapperly_ | 0.98 | 72 B |
| AutoMapper_ | 3.93 | 72 B |

### FlatConversion

| Method | Ratio | Allocated |
|---|---:|---:|
| HandWritten_ | 1.00 | 48 B |
| ZeroAlloc_ | 0.97 | 48 B |
| Mapperly_ | 0.93 | 48 B |
| AutoMapper_ | 1.28 | 48 B |

### Flattening

| Method | Ratio | Allocated |
|---|---:|---:|
| HandWritten_ | 1.00 | 72 B |
| ZeroAlloc_ | 0.98 | 72 B |
| Mapperly_ | 0.98 | 72 B |
| AutoMapper_ | 4.34 | 72 B |

### Collection

Re-measured 2026-12-16, see the machine label under the table.

| Method | Ratio | Launch range | Allocated |
|---|---:|---:|---:|
| HandWritten_ | 1.00 | | 80,056 B |
| ZeroAlloc_ | 1.07 | 1.00–1.16 | 80,056 B |
| Mapperly_ | 1.13 | 1.05–1.22 | 80,128 B |
| AutoMapper_ | 1.22 | 1.14–1.33 | 88,600 B |

### Polymorphic

| Method | Ratio | Allocated |
|---|---:|---:|
| HandWritten_ | 1.00 | 32 B |
| ZeroAlloc_ | 1.00 | 32 B |
| Mapperly_ | 0.96 | 32 B |
| AutoMapper_ | 5.67 | 32 B |

### UpdateInPlace

| Method | Ratio | Allocated |
|---|---:|---:|
| HandWritten_ | 1.00 | - |
| ZeroAlloc_ | 0.88 | - |
| Mapperly_ | 0.98 | - |
| AutoMapper_ | 6.10 | - |

### TryMap

| Method | Ratio | Allocated |
|---|---:|---:|
| HandWritten_ | 1.00 | 48 B |
| ZeroAlloc_ | 1.01 | 48 B |
| Mapperly_ | 0.96 | 48 B |

<!-- BENCH:END -->

The Collection table above and the two tables below were re-measured on 2026-12-16 on a dedicated
laptop, on AC power in the high performance plan: 12th Gen Intel Core i9-12900HK, Windows 11
10.0.26300, .NET SDK 11.0.101 running .NET 10.0.16, BenchmarkDotNet 0.15.8, three launches
(`--launchCount 3`), not pinned to cores. `Ratio` is the mean of the per-launch ratios against the hand-written
mapper in the same run, and the allocations are bytes per call. The other scenarios were measured on
2026-10-17 as described at the top of the block.

### NestedCollectionBench

A nested collection member, mapped by the generated direct loop, with the hand-written loop as baseline.

| Method | Ratio | Launch range | Allocated |
|---|---:|---:|---:|
| HandWritten_ | 1.00 | | 864 B |
| ZeroAlloc_ | 0.94 | 0.94–0.95 | 864 B |
| Mapperly_ | 0.98 | 0.97–0.98 | 864 B |
| AutoMapper_ | 1.62 | 1.61–1.63 | 1,008 B |

The generated nested loop allocates exactly what the hand-written one does and is as fast. The
top-level `CollectionBench` above, a loop over 1,000 items, runs at 1.07× in this run, so the nested
shape is not slower than the top-level one. No run of the code before the change was made, so this
shows the state after it.

### TryMapCollectionBench

`TryMap` over a collection where every element succeeds, against a hand-written loop.

| Method | Ratio | Launch range | Allocated |
|---|---:|---:|---:|
| HandWritten_ | 1.00 | | 952 B |
| ZeroAlloc_ | 1.00 | 1.00–1.01 | 952 B |

### Caveats

- **Allocation column, checked per thread.** In this run BenchmarkDotNet reported 0 B for three rows in which Gen0 collections happened: FlatConversion Mapperly, Polymorphic AutoMapper and TryMap HandWritten. Re-runs moved the false zeros to other rows, and once reported 530 B and 1,167 B for a 48 B row, in the two scenarios that parse dates and numbers. Every row in those scenarios was re-measured with `GC.GetAllocatedBytesForCurrentThread()` over a million calls, the method `AllocationGate` uses, and the table shows those values: each conversion row allocates exactly its 48 B result. `tools/import-benchmarks.ps1` now refuses to publish a row that reports no allocation while Gen0 collections happened.

- **TryMap row, Mapperly column.** Mapperly has no native fallible-mapping primitive; this row measures its non-fallible `Map` call as a reference point for the cost ZA's `TryMap` pays beyond happy-path mapping. AutoMapper is omitted entirely since it has no equivalent.
- **Collection row, Mapperly column.** The Collection scenario's Mapperly row uses `Select(...).ToList()` rather than Mapperly's auto-emitted `partial List<FlatDst> Map(List<FlatSrc>)` overload. Numbers reflect the LINQ-fallback path, not the bulk-overload path.

### Reproducing

```bash
dotnet run -c Release --project benchmarks/ZeroAlloc.Mapping.Benchmarks -- --filter "*" --launchCount 3
pwsh tools/import-benchmarks.ps1
```

The first command takes ~30 minutes; the second is instant, and keeps only the ratio and allocation columns. Re-commit `docs/performance.md` after the splice.

```bash
# If you switched branches recently, clear stale generator output:
rm -rf benchmarks/ZeroAlloc.Mapping.Benchmarks/generated
```

### Reading the numbers

- **HandWritten** is the speed-of-light. ZeroAlloc.Mapping should match it (or be within noise) for FlatIdentity and UpdateInPlace.
- **Mapperly** should be within ~30% of ZeroAlloc.Mapping on most scenarios — both are source generators emitting nearly identical IL, so any large gap is worth investigating. In this run it lands at 0.95×–1.21× ZeroAlloc.Mapping's time.
- **AutoMapper** lands 1.3×–5.7× the hand-written baseline on the single-object scenarios above and 6.1× on update-in-place, where ZeroAlloc.Mapping stays within 0.88×–1.01× of it. On the 1,000-item collection AutoMapper takes 1.22× and allocates 88,600 B against 80,056 B; on every other scenario all four mappers allocate the same. The time gap is the cost of runtime expression-tree compilation and per-call rule lookup.
- The `Allocated` column is the load-bearing one for "zero-allocation" claims. If ZeroAlloc.Mapping shows non-zero bytes, the destination type itself is being measured (records allocate; structs don't) — see the budget table above for per-shape baselines.
- Differences of a few percent between the source-generated rows are within the spread between launches; the headline is the UpdateInPlace ratio (6.10× for AutoMapper).

### What's not measured here

- **Startup tax** — AutoMapper's first-call profile compilation (~tens of ms) isn't reflected in steady-state numbers. If you map once per process lifetime, the comparison flips.
- **AOT** — BDN doesn't run under Native AOT; `samples/ZeroAlloc.Mapping.AotSmoke/` covers correctness there. The generated mapping body is identical between JIT and AOT, so steady-state perf is the same.
- **Multi-threaded contention** — single-threaded numbers only. Mapping has no shared mutable state; multi-threaded would just measure thread-pool noise.

## Where to next

- Diagnostics: [Diagnostics](diagnostics.md).
- Testing: [Testing](testing.md).
