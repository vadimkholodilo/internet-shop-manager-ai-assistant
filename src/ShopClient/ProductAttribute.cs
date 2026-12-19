namespace ShopClient;

/// <summary>One characteristic of a product, such as "Вес" = "1 кг".</summary>
public sealed record ProductAttribute(string Name, string Value);
