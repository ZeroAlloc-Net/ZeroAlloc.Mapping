using ZeroAlloc.TestHelpers;

namespace ZeroAlloc.Mapping.Tests;

using TestFixtures;

public sealed record OrderRequest(int Id, string Notes);
public sealed record Order(int Id, string Notes);

public readonly record struct BudgetEmail
{
    public BudgetEmail(string value)
    {
        if (string.IsNullOrEmpty(value))
            throw new ArgumentException("empty", nameof(value));
        Value = value;
    }
    public string Value { get; }
}

public sealed record SignUpRequest(string Email);
public sealed record SignedUpUser(BudgetEmail Email);

[Map<OrderRequest, Order>]
[TryMap<SignUpRequest, SignedUpUser>]
public static partial class BudgetMappings
{
    // No-op hooks — fire only on the [Map<OrderRequest, Order>] generated body.
    // Empty bodies must not introduce per-call allocations.
    [BeforeMap]
    public static void NoopBefore(OrderRequest src) { }

    [AfterMap]
    public static void NoopAfter(OrderRequest src, Order dst) { }
}

// Sibling fixture: ReverseMap symmetry.
public sealed record BudgetFwd(int X);
public sealed record BudgetRev(int X);

[ReverseMap<BudgetFwd, BudgetRev>]
public static partial class BudgetReverseFixtures { }

// Sibling fixture: dotted-path flatten.
public sealed record BudgetInner(int Value);
public sealed record BudgetOuter(BudgetInner Nested);
public sealed record BudgetFlat(int Value);

[Map<BudgetOuter, BudgetFlat>]
public static partial class BudgetFlattenFixtures
{
    [MapProperty("Nested.Value", "Value")]
    public static partial BudgetFlat Map(BudgetOuter src);
}

// Sibling fixture: update-in-place void overload (B5).
public sealed class BudgetUpdateDst
{
    public int Id { get; set; }
    public string Notes { get; set; } = "";
}
public sealed record BudgetUpdateSrc(int Id, string Notes);

[Map<BudgetUpdateSrc, BudgetUpdateDst>]
public static partial class BudgetUpdateFixtures
{
    public static partial void Map(BudgetUpdateSrc src, BudgetUpdateDst existingDst);
}

// Sibling fixture: culture-aware parsing (B9).
public sealed record BudgetCultureSrc(string Amount);
public sealed record BudgetCultureDst(decimal Amount);

[Map<BudgetCultureSrc, BudgetCultureDst>]
[MappingCulture("nl-NL")]
public static partial class BudgetCultureFixtures { }

// Sibling fixture: polymorphic dispatch (B2). Derived types redeclare their
// own primary-ctor parameter (no base-record inheritance) so the generator's
// declared-only member scan picks up the property on each derived DTO.
public abstract record BudgetAnimal;
public sealed record BudgetCat(string Name) : BudgetAnimal;
public sealed record BudgetDog(string Name) : BudgetAnimal;
public abstract record BudgetAnimalDto;
public sealed record BudgetCatDto(string Name) : BudgetAnimalDto;
public sealed record BudgetDogDto(string Name) : BudgetAnimalDto;

[Map<BudgetCat, BudgetCatDto>]
[Map<BudgetDog, BudgetDogDto>]
[PolymorphicMap<BudgetAnimal, BudgetAnimalDto>]
public static partial class BudgetPolymorphicFixtures { }

// v1.5 — DeepClone + CycleSafe combined-path fixture.
public sealed class AllocBudgetNode { public int Id { get; set; } public AllocBudgetNode? Next { get; set; } }

[Map<AllocBudgetNode, AllocBudgetNode>(DeepClone = true, CycleSafe = true)]
public static partial class AllocationBudgetMappers { }

public class AllocationBudgetTests
{
    // The self-tests' allocations escape to this field. The gate measures optimised code, and
    // since .NET 10 the JIT puts an object that never leaves the method on the stack, so a
    // discarded `_ = new object()` allocates nothing there.
    private static object? s_sink;

    // ---- 3 self-tests of the gate ----

    [Fact]
    public void Gate_DetectsAllocation_WhenActionAllocates()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            AllocationGate.AssertBudget(
                budgetBytes: 0,
                iterations: 1000,
                action: () => s_sink = new object(),
                label: "test-allocator"));

        Assert.Contains("test-allocator", ex.Message, StringComparison.Ordinal);
        Assert.Contains("budget is 0", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Gate_TolerantOfWarmupOnlyAllocations()
    {
        var firstCall = true;
        AllocationGate.AssertBudget(0, 1000, () =>
        {
            if (firstCall) { firstCall = false; s_sink = new object(); }
        }, "warmup-only-allocator");
    }

    [Fact]
    public void Gate_RejectsZeroIterations()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            AllocationGate.AssertBudget(0, 0, () => { }, "zero-iter"));
    }

    // ---- exact budgets ----
    //
    // Every figure below is measured with MeasureBytesPerCall (TestHelpers waits for tier-up, so it
    // is the optimised-code cost) and compared with equality, so a regression of a single object
    // fails. Results are written to s_sink: a discarded result that never escapes is put on the
    // stack by the JIT and would read as 0. Where the figure is the cost of the destination, the
    // test also measures a hand-built destination and requires the same number.

    [Fact]
    public void Map_OrderRequestToOrder_FlatRecord_AllocatesExactlyTheDestination()
    {
        var req = new OrderRequest(42, "n");
        // 32 B: the Order record, 16 B header + string reference + int. Was 80 B.
        AssertExact(32, 1000, () => s_sink = BudgetMappings.Map(req), () => s_sink = new Order(req.Id, req.Notes),
            "[Map<OrderRequest, Order>]");
    }

    [Fact]
    public void TryMap_HappyPath_AllocatesExactlyTheDestination()
    {
        var req = new SignUpRequest("user@example.com");
        // 24 B: the SignedUpUser record. The Result struct and the BudgetEmail struct add nothing. Was 120 B.
        AssertExact(24, 1000, () => s_sink = BudgetMappings.TryMap(req).Value,
            () => s_sink = new SignedUpUser(new BudgetEmail(req.Email)), "[TryMap] happy");
    }

    [Fact]
    public void TryMap_NestedTryMap_HappyPath_AllocatesExactlyTheDestinations()
    {
        // 56 B: the outer and the nested destination, 32 B and 24 B; the chain allocates nothing more. Was 120 B.
        var req = new TryMapChain.Outer(1, new TryMapChain.Inner("a@b"));
        AssertExact(56, 1000, () => s_sink = TryMapChain.ChainMappings.TryMap(req).Value,
            () => s_sink = new TryMapChain.OuterDto(req.Id, new TryMapChain.InnerDto(new TryMapChain.NonEmpty(req.Child.Value))),
            "[TryMap] nested happy");
    }

    [Fact]
    public void TryMap_NestedCollection_HappyPath_AllocatesExactlyTheDestinations()
    {
        // 112 B: the destination 24 B, its InnerDto[2] 40 B and two InnerDto 24 B each; no failure list
        // on the happy path. Was 200 B.
        var req = new TryMapChain.Batch(new List<TryMapChain.Inner> { new("a"), new("b") });
        AssertExact(112, 1000, () => s_sink = TryMapChain.ChainMappings.TryMap(req).Value,
            () =>
            {
                var items = new TryMapChain.InnerDto[req.Items.Count];
                for (var i = 0; i < items.Length; i++) items[i] = new TryMapChain.InnerDto(new TryMapChain.NonEmpty(req.Items[i].Value));
                s_sink = new TryMapChain.BatchDto(items);
            },
            "[TryMap] nested collection happy");
    }

    [Fact]
    public void TryMap_DenyPath_AllocatesExactly()
    {
        var req = new SignUpRequest("");
        // 336 B: the deny path throws and catches an ArgumentException, so the exception object, its
        // message and the stack trace dominate. There is no hand-built destination to compare with.
        // Was 1024 B.
        Assert.Equal(336, AllocationGate.MeasureBytesPerCall(1000, () => _ = BudgetMappings.TryMap(req)));
    }

    [Fact]
    public void Map_HappyPath_RepeatedCall_AllocatesExactlyTheDestination()
    {
        var req = new OrderRequest(1, "x");
        // 32 B, as above, over 5000 calls. Was 80 B.
        Assert.Equal(32, AllocationGate.MeasureBytesPerCall(5000, () => s_sink = BudgetMappings.Map(req)));
    }

    [Fact]
    public void TryMap_HappyPath_RepeatedCall_AllocatesExactlyTheDestination()
    {
        var req = new SignUpRequest("a@b.com");
        // 24 B, as above, over 5000 calls. Was 120 B.
        Assert.Equal(24, AllocationGate.MeasureBytesPerCall(5000, () => s_sink = BudgetMappings.TryMap(req).Value));
    }

    // ---- v1-extension features ----

    [Fact]
    public void Map_With_BeforeAfterHooks_AllocatesExactlyTheDestination()
    {
        var req = new OrderRequest(1, "n");
        // 32 B: the empty hooks add nothing. Was 80 B.
        AssertExact(32, 1000, () => s_sink = BudgetMappings.Map(req), () => s_sink = new Order(req.Id, req.Notes),
            "[Map] with hooks");
    }

    [Fact]
    public void Map_Reverse_AllocatesExactlyTheDestination()
    {
        var fwd = new BudgetFwd(7);
        // 24 B: the BudgetRev record, 16 B header + int, padded. Was 80 B.
        AssertExact(24, 1000, () => s_sink = BudgetReverseFixtures.Map(fwd), () => s_sink = new BudgetRev(fwd.X),
            "[ReverseMap] forward");
    }

    [Fact]
    public void Map_With_Flattening_AllocatesExactlyTheDestination()
    {
        var outer = new BudgetOuter(new BudgetInner(42));
        // 24 B: the BudgetFlat record. Was 80 B.
        AssertExact(24, 1000, () => s_sink = BudgetFlattenFixtures.Map(outer),
            () => s_sink = new BudgetFlat(outer.Nested.Value), "[MapProperty] flatten");
    }

    // ---- v1.2-extension features ----

    [Fact]
    public void Map_UpdateInPlace_AllocatesNothing()
    {
        // Update-in-place writes into a caller-supplied destination, so the whole public call
        // allocates nothing. The README promises zero destination allocation; this pins it.
        var src = new BudgetUpdateSrc(1, "n");
        var dst = new BudgetUpdateDst { Id = 0, Notes = "" };
        Assert.Equal(0, AllocationGate.MeasureBytesPerCall(1000, () => { BudgetUpdateFixtures.Map(src, dst); s_sink = dst; }));
    }

    [Fact]
    public void Map_With_MappingCulture_AllocatesExactlyTheDestinationAndTheParse()
    {
        var src = new BudgetCultureSrc("12,34");
        // 64 B: the destination record plus what decimal.Parse with a non-invariant culture allocates in
        // the BCL. The hand-built version calls the same Parse, so the mapping adds nothing. Was 256 B.
        AssertExact(64, 1000, () => s_sink = BudgetCultureFixtures.Map(src),
            () => s_sink = new BudgetCultureDst(decimal.Parse(src.Amount, System.Globalization.CultureInfo.GetCultureInfo("nl-NL"))),
            "[Map] with culture");
    }

    [Fact]
    public void Map_Polymorphic_Dispatch_AllocatesExactlyTheDestination()
    {
        BudgetAnimal cat = new BudgetCat("Whiskers");
        // 24 B: the BudgetCatDto record; the type switch allocates nothing. Was 96 B.
        AssertExact(24, 1000, () => s_sink = BudgetPolymorphicFixtures.Map(cat),
            () => s_sink = new BudgetCatDto(((BudgetCat)cat).Name), "[PolymorphicMap] dispatch");
    }

    [Fact]
    public void Map_List_Overload_AllocatesExactlyTheDestination()
    {
        // 2056 B: a List with capacity 50 (32 B list, 424 B array) plus 50 Order records of 32 B.
        // The overload sizes the list up front, so it matches a hand-written loop. Was 2200 B.
        var src = new System.Collections.Generic.List<OrderRequest>();
        for (int i = 0; i < 50; i++) src.Add(new OrderRequest(i, "n"));
        AssertExact(2056, 200, () => s_sink = BudgetMappings.Map(src),
            () =>
            {
                var list = new System.Collections.Generic.List<Order>(src.Count);
                for (var i = 0; i < src.Count; i++) list.Add(new Order(src[i].Id, src[i].Notes));
                s_sink = list;
            },
            "[Map] List<T> overload (50 elements)");
    }

    [Fact]
    public void Map_IEnumerable_Overload_AllocatesExactlyTheLazyIterator()
    {
        // 72 B: the Enumerable.Select iterator over a list, the same as a hand-written Select with a
        // static lambda. Nothing is enumerated at call time. Was 96 B.
        var src = new System.Collections.Generic.List<OrderRequest>();
        for (int i = 0; i < 50; i++) src.Add(new OrderRequest(i, "n"));
        AssertExact(72, 1000, () => s_sink = BudgetMappings.Map((System.Collections.Generic.IEnumerable<OrderRequest>)src),
            () => s_sink = System.Linq.Enumerable.Select(src, static r => new Order(r.Id, r.Notes)),
            "[Map] IEnumerable<T> overload (lazy, no enumeration)");
    }

    // ---- v1.4-extension features ----

    [Fact]
    public void Map_CycleSafe_AllocatesExactlyTheTrackerAndDestination()
    {
        // 248 B: the tracker Dictionary with its buckets and entries after one Add
        // (the cost of one hand-built tracker) plus the NodeDst. Was 512 B.
        var src = new NodeSrc { Name = "x" };
        src.Self = src;
        AssertExact(248, 100, () => s_sink = NodeMappings.Map(src),
            () =>
            {
                var tracker = new System.Collections.Generic.Dictionary<object, object>(System.Collections.Generic.ReferenceEqualityComparer.Instance);
                var dst = new NodeDst { Name = src.Name };
                tracker.Add(src, dst);
                dst.Self = dst;
                s_sink = dst;
            },
            "[CycleSafe] Map self-cycle");
    }

    [Fact]
    public void Map_DeepClone_Collection_AllocatesExactlyTheClone()
    {
        // 2088 B: the DcDst, a List<Tag> sized to 50 and 50 cloned Tag objects; the same as a
        // hand-written clone. Was 4096 B.
        var src = new DcSrc { OrderId = 1, Tags = new System.Collections.Generic.List<Tag>() };
        for (int i = 0; i < 50; i++) src.Tags.Add(new() { Name = "t", Id = i });
        AssertExact(2088, 100, () => s_sink = DcMappings.Map(src),
            () =>
            {
                var tags = new System.Collections.Generic.List<Tag>(src.Tags.Count);
                for (var i = 0; i < src.Tags.Count; i++) tags.Add(new Tag { Name = src.Tags[i].Name, Id = src.Tags[i].Id });
                s_sink = new DcDst { OrderId = src.OrderId, Tags = tags };
            },
            "[DeepClone] Map List(50)");
    }

    [Fact]
    public void Projection_Static_Property_Is_ZeroAlloc_On_Access()
    {
        // The static property itself is allocated once at class init; accessing it should not allocate.
        Assert.Equal(0, AllocationGate.MeasureBytesPerCall(1000, () => s_sink = ProjMappings.Projection));
    }

    // ---- v1.5 DeepClone+CycleSafe combined path ----

    [Fact]
    public void DeepCloneCycleSafe_TenNodeGraph_AllocatesExactlyTheTrackerAndClone()
    {
        // 1312 B: the tracker, grown to hold 10 entries, plus 10 cloned nodes. A hand-built walk of
        // the ring with the same kind of tracker allocates the same. Was 4096 B.
        var root = BuildTenNodeCyclicGraph();

        AssertExact(1312, 1000, () => s_sink = AllocationBudgetMappers.Map(root),
            () =>
            {
                var tracker = new System.Collections.Generic.Dictionary<object, object>(System.Collections.Generic.ReferenceEqualityComparer.Instance);
                var rootDst = new AllocBudgetNode { Id = root.Id };
                tracker.Add(root, rootDst);
                var cur = root.Next;
                var curDst = rootDst;
                while (!ReferenceEquals(cur, root))
                {
                    var next = new AllocBudgetNode { Id = cur!.Id };
                    tracker.Add(cur, next);
                    curDst.Next = next;
                    curDst = next;
                    cur = cur.Next;
                }
                curDst.Next = rootDst;
                s_sink = rootDst;
            },
            "CycleSafeMappers.Map (DeepClone+CycleSafe, 10-node cyclic graph)");
    }

    private static AllocBudgetNode BuildTenNodeCyclicGraph()
    {
        var nodes = new AllocBudgetNode[10];
        for (int i = 0; i < 10; i++) nodes[i] = new AllocBudgetNode { Id = i };
        for (int i = 0; i < 10; i++) nodes[i].Next = nodes[(i + 1) % 10];   // ring cycle.
        return nodes[0];
    }

    /// <summary>
    /// The generated call allocates exactly <paramref name="expected"/> bytes, and so does the
    /// hand-built destination, so the figure is the cost of the destination and nothing else.
    /// </summary>
    private static void AssertExact(long expected, int iterations, Action generated, Action handBuilt, string label)
    {
        Assert.True(expected == AllocationGate.MeasureBytesPerCall(iterations, handBuilt),
            $"{label}: the hand-built destination does not allocate {expected} B");
        var actual = AllocationGate.MeasureBytesPerCall(iterations, generated);
        Assert.True(expected == actual, $"{label}: allocates {actual} B per call, expected {expected} B");
    }
}
