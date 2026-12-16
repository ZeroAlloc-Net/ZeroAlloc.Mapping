using ZeroAlloc.TestHelpers;

namespace ZeroAlloc.Mapping.Tests;

/// <summary>
/// The top-level <c>TryMap</c> overloads over a collection allocate the destination collection
/// and its elements, nothing for the failure list unless an element fails. Each happy-path
/// figure is also measured on a hand-written loop and must be the same number.
/// </summary>
public class TryMapCollectionBudgetTests
{
    private const int Count = 16;
    private const int Iterations = 500;

    // The sink keeps results alive, so the JIT cannot put them on the stack.
    private static object? s_sink;

    private static readonly List<SignUpRequest> Requests = Build(valid: true);

    [Fact]
    public void TryMap_List_AllSucceed_AllocatesOnlyTheDestination()
    {
        var src = Requests;
        // 568 B: a List with capacity 16 (32 B list, 152 B array) plus 16 SignedUpUser of 24 B.
        // The failure list is created only when an element fails.
        AssertExact(568,
            () => s_sink = BudgetMappings.TryMap(src).Value,
            () =>
            {
                var list = new List<SignedUpUser>(src.Count);
                for (var i = 0; i < src.Count; i++) list.Add(new SignedUpUser(new BudgetEmail(src[i].Email)));
                s_sink = list;
            },
            "TryMap(List<T>)");
    }

    [Fact]
    public void TryMap_Array_AllSucceed_AllocatesOnlyTheDestination()
    {
        var src = Requests.ToArray();
        // 536 B: a SignedUpUser[16] of 152 B plus 16 SignedUpUser of 24 B.
        AssertExact(536,
            () => s_sink = BudgetMappings.TryMap(src).Value,
            () =>
            {
                var array = new SignedUpUser[src.Length];
                for (var i = 0; i < src.Length; i++) array[i] = new SignedUpUser(new BudgetEmail(src[i].Email));
                s_sink = array;
            },
            "TryMap(T[])");
    }

    [Fact]
    public void TryMap_ReadOnlyList_AllSucceed_AllocatesOnlyTheDestination()
    {
        IReadOnlyList<SignUpRequest> src = Requests;
        // 536 B: the destination is an array behind the interface, as for T[].
        AssertExact(536,
            () => s_sink = BudgetMappings.TryMap(src).Value,
            () =>
            {
                var array = new SignedUpUser[src.Count];
                for (var i = 0; i < src.Count; i++) array[i] = new SignedUpUser(new BudgetEmail(src[i].Email));
                s_sink = array;
            },
            "TryMap(IReadOnlyList<T>)");
    }

    [Fact]
    public void TryMap_Enumerable_AllSucceed_AllocatesOnlyTheDestination()
    {
        IEnumerable<SignUpRequest> src = Requests;
        // 568 B: as for List. A source that knows its count sizes the list up front, so the list
        // does not grow from the default capacity.
        AssertExact(568,
            () => s_sink = BudgetMappings.TryMap(src).Value,
            () =>
            {
                var list = System.Linq.Enumerable.TryGetNonEnumeratedCount(src, out var count)
                    ? new List<SignedUpUser>(count)
                    : new List<SignedUpUser>();
                foreach (var r in src) list.Add(new SignedUpUser(new BudgetEmail(r.Email)));
                s_sink = list;
            },
            "TryMap(IEnumerable<T>)");
    }

    [Fact]
    public void TryMap_List_WithFailures_AllocatesTheFailureListOnlyThen()
    {
        var src = Build(valid: true);
        src[3] = new SignUpRequest("");
        src[11] = new SignUpRequest("");
        // 1512 B per call, measured. Each failed element is a thrown and caught ArgumentException
        // inside the element TryMap, the failure list is created at the first failure, and the
        // 14 elements that succeed are built and then dropped with the failed result. No hand-built
        // equivalent exists for the exceptions, so the figure is pinned, not compared.
        var actual = AllocationGate.MeasureBytesPerCall(Iterations, () => s_sink = BudgetMappings.TryMap(src).Error.Children);
        Assert.True(actual == 1512, $"TryMap(List<T>) with two failures allocates {actual} B per call, expected 1512 B");
    }

    [Fact]
    public void TryMap_List_WithFailures_ReportsEveryFailureAndTheCount()
    {
        var src = Build(valid: true);
        src[3] = new SignUpRequest("");
        src[11] = new SignUpRequest("");

        var result = BudgetMappings.TryMap(src);

        Assert.False(result.IsSuccess);
        Assert.Equal("mapping.collection.elements_failed", result.Error.Code);
        Assert.Equal("2 of 16 elements failed", result.Error.Reason);
        Assert.Equal(2, result.Error.Children!.Count);
        Assert.StartsWith("[3]", result.Error.Children[0].PropertyPath, StringComparison.Ordinal);
        Assert.StartsWith("[11]", result.Error.Children[1].PropertyPath, StringComparison.Ordinal);
    }

    private static void AssertExact(long expected, Action generated, Action handBuilt, string label)
    {
        var hand = AllocationGate.MeasureBytesPerCall(Iterations, handBuilt);
        Assert.True(expected == hand, $"{label}: the hand-built destination allocates {hand} B, expected {expected} B");
        var actual = AllocationGate.MeasureBytesPerCall(Iterations, generated);
        Assert.True(expected == actual, $"{label}: allocates {actual} B per call, expected {expected} B");
    }

    private static List<SignUpRequest> Build(bool valid)
    {
        var list = new List<SignUpRequest>(Count);
        for (var i = 0; i < Count; i++) list.Add(new SignUpRequest(valid ? $"user{i}@example.com" : ""));
        return list;
    }
}
