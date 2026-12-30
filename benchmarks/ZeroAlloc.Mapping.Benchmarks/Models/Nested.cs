namespace ZeroAlloc.Mapping.Benchmarks.Models;

public sealed record LineItem(int Id, string Sku, int Quantity, double Price);

public sealed record LineItemDto(int Id, string Sku, int Quantity, double Price);

public sealed record Order(int Id, string Customer, List<LineItem> Items);

public sealed record OrderDto(int Id, string Customer, List<LineItemDto> Items);
