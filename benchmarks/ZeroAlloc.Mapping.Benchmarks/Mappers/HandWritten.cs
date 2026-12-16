using ZeroAlloc.Mapping.Benchmarks.Models;

namespace ZeroAlloc.Mapping.Benchmarks.Mappers;

public static class HandWritten
{
    public static FlatDst MapFlat(FlatSrc s) => new(
        s.Id, s.Name, s.Email, s.Age, s.Active, s.Score, s.Version, s.Country);

    public static ConvDst MapConv(ConvSrc s) => new(
        new OrderId(s.Id),
        Enum.Parse<Status>(s.Status),
        s.Count,
        DateTime.Parse(s.Created, System.Globalization.CultureInfo.InvariantCulture),
        int.Parse(s.Quantity, System.Globalization.CultureInfo.InvariantCulture));

    public static OrderFlat MapFlatten(OrderSrc s) => new(
        s.OrderId, s.Customer.Id, s.Customer.Name,
        s.Customer.Address.Street, s.Customer.Address.City, s.Customer.Address.Zip,
        s.Total);

    public static OrderDto MapOrder(Order s)
    {
        var items = new List<LineItemDto>(s.Items.Count);
        for (var i = 0; i < s.Items.Count; i++)
        {
            var item = s.Items[i];
            items.Add(new LineItemDto(item.Id, item.Sku, item.Quantity, item.Price));
        }
        return new OrderDto(s.Id, s.Customer, items);
    }

    /// <summary>
    /// What <c>TryMap(List)</c> promises, written by hand: every element is mapped, a throwing
    /// element is reported with its index, and the failure list exists only after the first failure.
    /// </summary>
    public static ZeroAlloc.Results.Result<List<ConvDst>, MappingError> TryMapConvList(List<ConvSrc> src)
    {
        var dst = new List<ConvDst>(src.Count);
        List<MappingError>? failures = null;
        for (var i = 0; i < src.Count; i++)
        {
            try
            {
                dst.Add(MapConv(src[i]));
            }
            catch (Exception ex)
            {
                (failures ??= new List<MappingError>()).Add(new MappingError("mapping.exception", $"[{i}]", ex.Message));
            }
        }

        return failures is null
            ? ZeroAlloc.Results.Result<List<ConvDst>, MappingError>.Success(dst)
            : ZeroAlloc.Results.Result<List<ConvDst>, MappingError>.Failure(
                new MappingError("mapping.collection.elements_failed", "(root)", $"{failures.Count} of {src.Count} elements failed", failures));
    }

    public static List<FlatDst> MapList(List<FlatSrc> src)
    {
        var dst = new List<FlatDst>(src.Count);
        for (var i = 0; i < src.Count; i++) dst.Add(MapFlat(src[i]));
        return dst;
    }

    public static AnimalDto MapAnimal(Animal a) => a switch
    {
        Dog d => new DogDto(d.Name, d.Breed),
        Cat c => new CatDto(c.Name, c.Indoor),
        Bird b => new BirdDto(b.Name, b.Wingspan),
        _ => throw new NotSupportedException()
    };

    public static void UpdateInPlace(FlatSrc s, FlatDstMutable d)
    {
        d.Id = s.Id; d.Name = s.Name; d.Email = s.Email; d.Age = s.Age;
        d.Active = s.Active; d.Score = s.Score; d.Version = s.Version; d.Country = s.Country;
    }
}
