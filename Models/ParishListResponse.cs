namespace ReverseGeocodeApi.Models;

/// <summary>Parish in the active CAOP edition.</summary>
/// <param name="Dicofre">Parish code. Preserve leading zeros and letters.</param>
/// <param name="Freguesia">Parish name.</param>
/// <param name="Concelho">Municipality name.</param>
/// <param name="Distrito">District name.</param>
public sealed record ParishInfo(string Dicofre, string Freguesia, string Concelho, string Distrito);

/// <summary>Parishes in the active CAOP edition.</summary>
/// <param name="Dataset">Active CAOP edition.</param>
/// <param name="Count">Number of parishes returned.</param>
/// <param name="Items">Parish codes and administrative names.</param>
public sealed record ParishListResponse(string Dataset, int Count, IEnumerable<ParishInfo> Items);
