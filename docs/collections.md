---
id: collections
title: Collections
description: Auto-emitted List/array/IEnumerable/IReadOnlyList overloads, nested-element mapping, and the SkipCollectionOverloads opt-out.
sidebar_position: 4
---

# Collections

Real APIs map lists, not single objects. ZeroAlloc.Mapping treats this as the default case: every `[Map<TSrc, TDst>]` declaration emits four collection overloads alongside the single-element method, and every `[TryMap<TSrc, TDst>]` does the same with per-element failure aggregation. You don't write list-returning helpers; the generator does.

## The Four Auto-Emitted Overloads

For every `[Map<TSrc, TDst>]` on a class, the generator emits — in addition to `Map(TSrc) → TDst`:

- `Map(List<TSrc>) → List<TDst>` — capacity-presized `for`-loop, `__dst.Add(Map(src[i]))` per element.
- `Map(TSrc[]) → TDst[]` — `Length`-sized array, indexed write per element.
- `Map(IEnumerable<TSrc>) → IEnumerable<TDst>` — lazy `Enumerable.Select(src, static x => Map(x))`. **No allocation at call time** — the projection is materialised when the consumer enumerates.
- `Map(IReadOnlyList<TSrc>) → IReadOnlyList<TDst>` — array-backed, returned as `IReadOnlyList<TDst>`.

Here's the shape, given `[Map<Src, Dst>]`:

```csharp
public sealed record Src(int X);
public sealed record Dst(int X);

[Map<Src, Dst>]
public static partial class M { }
```

Emits (relevant overloads, formatted from the snapshot):

```csharp
public static List<Dst> Map(List<Src> src)
{
    ArgumentNullException.ThrowIfNull(src);
    var __dst = new List<Dst>(src.Count);
    for (int i = 0; i < src.Count; i++)
        __dst.Add(Map(src[i]));
    return __dst;
}

public static Dst[] Map(Src[] src)
{
    ArgumentNullException.ThrowIfNull(src);
    var __dst = new Dst[src.Length];
    for (int i = 0; i < src.Length; i++)
        __dst[i] = Map(src[i]);
    return __dst;
}

public static IEnumerable<Dst> Map(IEnumerable<Src> src)
{
    ArgumentNullException.ThrowIfNull(src);
    return Enumerable.Select(src, static x => Map(x));
}

public static IReadOnlyList<Dst> Map(IReadOnlyList<Src> src)
{
    ArgumentNullException.ThrowIfNull(src);
    var __dst = new Dst[src.Count];
    for (int i = 0; i < src.Count; i++)
        __dst[i] = Map(src[i]);
    return __dst;
}
```

Two things worth pointing out:

1. The `List<T>` overload **presizes capacity to `src.Count`** before the loop. No re-grow allocations during fill — one backing array, sized once.
2. The `IEnumerable<T>` overload returns a deferred `Select`. Materialisation cost is paid by the consumer's `ToList`/`ToArray`/`foreach`, not at the call site.

## `[TryMap]` Collection Overloads

`[TryMap]` produces fallible mappers that return `Result<TDst, MappingError>`. The collection overloads materialise eagerly and aggregate per-element failures into `MappingError.Children`. The aggregate code is `mapping.collection.elements_failed`, and each child error carries an index-prefixed `PropertyPath` like `[5].Email`.

```csharp
public sealed record SignUpRequest(string Email);
public sealed record User
{
    public User(string email)
    {
        if (string.IsNullOrEmpty(email))
            throw new ArgumentException("Email cannot be empty.");
        Email = email;
    }
    public string Email { get; init; }
}

[TryMap<SignUpRequest, User>]
public static partial class M { }
```

```csharp
var result = M.TryMap(new List<SignUpRequest>
{
    new("ok@example.com"),
    new(""),
    new("ok2@example.com")
});

// result.IsSuccess              == false
// result.Error.Code             == "mapping.collection.elements_failed"
// result.Error.Children![0]     -> PropertyPath "[1]", Code "mapping.constructor.threw"
// result.Error.Reason           == "1 of 3 elements failed"
```

Path concatenation is faithful: if a per-element failure carries a nested path like `Profile.Address.City`, the aggregate child becomes `[1].Profile.Address.City`. `(root)` on the inner error collapses to just `[1]` on the outer.

The lazy `IEnumerable<TSrc>` overload still materialises eagerly under `[TryMap]` — there is no streaming `Result<IEnumerable<...>>` story. The generator allocates a `List<TDst>` internally, sized from the source when it knows its count, drives the projection to completion, and returns the materialised list typed as `IEnumerable<TDst>`.

## Nested Element Mapping

When a destination property is itself a collection of a different type than the source's collection element, the generator wires the per-element mapper from a sibling `[Map<TElem, UElem>]` declaration on the same class.

```csharp
public sealed record OrderItemRequest(int Sku);
public sealed record OrderItem(int Sku);

public sealed record OrderRequest(int Id, List<OrderItemRequest> Items);
public sealed record Order(int Id, List<OrderItem> Items);

[Map<OrderRequest, Order>]
[Map<OrderItemRequest, OrderItem>]
public static partial class M { }
```

The generator finds `[Map<OrderItemRequest, OrderItem>]` on the same class and maps the member with a `for` loop that calls the element mapper directly:

```csharp
Items: __MapToList0(src.Items)
```

`__MapToList0`, `__MapToArray1` and so on are private helpers the generator adds to the class, one per distinct member mapping; members that map identically share one. The element mapping is written into the loop body, so the call to `Map` is a direct call the JIT can inline. The helpers size the destination from the source's `Count` or `Length` and fill it in order, so the member allocates exactly its destination collection and elements: no LINQ iterator, no re-grown list, and no delegate. Every collection shape works on either side: `List<T>`, `T[]`, `IList<T>`, `IReadOnlyList<T>`, `ICollection<T>`, `IReadOnlyCollection<T>` and `IEnumerable<T>`. An array destination gets a `T[]`, every other destination a `List<T>`. A source typed as an interface is still walked by index when it is a list at runtime; one that can only be enumerated is presized when it knows its count. A `null` source collection throws `ArgumentNullException`. No reflection, no DI, no registration step; the wiring is resolved at compile time from the attributes on the class. The same loops serve `CycleSafe` and `DeepClone` mappings, and the element conversion below.

This composes the same way for nested object properties (not collections) — declare `[Map<CustomerRequest, Customer>]` alongside the outer mapping and the generator chains the sibling call automatically.

## Element Conversion

Without a nested mapper, a collection property still maps when its elements convert implicitly, the same rule as for a single property. `List<int>` maps to `List<long>`, `long[]` or `IReadOnlyList<long>`, and `List<int>` maps to `int[]`. The generator copies the collection into the destination kind and converts each element. A `null` source collection maps to `null` when the destination property is nullable.

When the elements convert only explicitly, such as `long` to `int`, or not at all, such as `string` to `Guid`, the property gets [ZAMP002](diagnostics.md#zamp002--no-conversion-path-between-source-and-destination-property), and the message names the element types. Declare a nested mapper for the elements, or change one of the types.

## Opt-Out — `[SkipCollectionOverloads]`

Class-level marker. Suppresses generation of the four collection overloads for **every** `[Map]`/`[TryMap]` on the class. The single-element method still emits.

```csharp
[Map<OrderRequest, Order>]
[SkipCollectionOverloads]
public static partial class M { }
// Only Map(OrderRequest) → Order is emitted.
```

When you'd reach for it:

- **Hot-path mappers** that only ever receive a single element. Cuts four method bodies of dead weight.
- **Smaller assembly size** — relevant for native-AOT footprint or library packages where surface area matters.
- **Surface-area control** — if a public mapper class shouldn't expose collection overloads (e.g. you want callers to drive the loop themselves with custom error handling), the marker keeps the surface tight.

`[SkipCollectionOverloads]` applies symmetrically to `[TryMap]`. The single-element `TryMap(TSrc) → Result<TDst, MappingError>` always emits; the four fallible collection overloads do not.

## Allocation Costs

The success path for collection overloads allocates exactly the destination container — `List<TDst>` (capacity-presized, single backing array), `TDst[]`, or the array surfaced as `IReadOnlyList<TDst>`. The `IEnumerable<TDst>` lazy overload allocates only the `Select` iterator until the consumer materialises it. A nested collection member allocates exactly its destination collection and elements, for every shape.

For the per-budget numbers and BenchmarkDotNet baselines, see [Performance](performance.md).

## Where to Next

- **Bidirectional mappers** — declare both directions with one attribute via [Reverse Mapping](reverse-mapping.md).
- **Performance baselines** — allocation budgets and BenchmarkDotNet results in [Performance](performance.md).
