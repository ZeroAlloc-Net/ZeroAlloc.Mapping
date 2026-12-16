using AutoMapper;
using BenchmarkDotNet.Attributes;
using ZeroAlloc.Mapping.Benchmarks.Mappers;
using ZeroAlloc.Mapping.Benchmarks.Models;

namespace ZeroAlloc.Mapping.Benchmarks.Scenarios;

/// <summary>
/// An order with 16 line items: a collection member whose elements are mapped by a nested
/// <c>[Map]</c>. Compare the ratio with <see cref="CollectionBench"/>, the top-level overload, to
/// see what the nested path costs over the same loop.
/// </summary>
[MemoryDiagnoser]
public class NestedCollectionBench
{
    private const int ItemCount = 16;

    private Order _src = null!;
    private IMapper _autoMapper = null!;

    [GlobalSetup]
    public void Setup()
    {
        _src = new Order(
            1,
            "Ada",
            Enumerable.Range(0, ItemCount).Select(i => new LineItem(i, $"sku-{i}", i + 1, i * 1.5)).ToList());
        _autoMapper = AutoMapperFactory.Build();
    }

    [Benchmark(Baseline = true)] public OrderDto HandWritten_() => HandWritten.MapOrder(_src);
    [Benchmark] public OrderDto ZeroAlloc_() => ZaOrder.Map(_src);
    [Benchmark] public OrderDto Mapperly_() => MapperlyOrder.Map(_src);
    [Benchmark] public OrderDto AutoMapper_() => _autoMapper.Map<OrderDto>(_src);
}
