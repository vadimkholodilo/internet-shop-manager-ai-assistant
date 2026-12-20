namespace ShopClient;

/// <summary>A category as a shop's catalog shows it to readers. Only enabled categories are read.</summary>
/// <param name="Slug">Stable key.</param>
/// <param name="Parent">Slug of the parent category, or null for a top-level category. The parent may be disabled.</param>
public sealed record CategoryView(string Slug, string Name, string? Parent);
