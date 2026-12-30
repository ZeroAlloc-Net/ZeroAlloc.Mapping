using BenchmarkDotNet.Attributes;
using ZeroAlloc.Mapping.Benchmarks.Mappers;
using ZeroAlloc.Mapping.Benchmarks.Models;
using ZeroAlloc.Results;

namespace ZeroAlloc.Mapping.Benchmarks.Scenarios;

/// <summary>
/// The top-level <c>TryMap(List&lt;T&gt;)</c> overload over 16 elements that all succeed, against a
/// hand-written loop that keeps the same contract: a result, and a failure list that exists only
/// once an element fails. Mapperly and AutoMapper have no equivalent, so they are not measured.
/// </summary>
[MemoryDiagnoser]
public class TryMapCollectionBench
{
    private const int ItemCount = 16;

    private List<ConvSrc> _src = null!;

    [GlobalSetup]
    public void Setup()
    {
        _src = Enumerable.Range(0, ItemCount)
            .Select(i => new ConvSrc(i, "Active", 100, "2026-05-09T12:00:00Z", "200"))
            .ToList();
    }

    [Benchmark(Baseline = true)]
    public Result<List<ConvDst>, MappingError> HandWritten_() => HandWritten.TryMapConvList(_src);

    [Benchmark]
    public Result<List<ConvDst>, MappingError> ZeroAlloc_() => ZaTry.TryMap(_src);
}
