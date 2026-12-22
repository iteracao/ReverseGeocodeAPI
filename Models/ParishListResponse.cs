namespace ReverseGeocodeApi.Models;

public sealed record ParishInfo(string Dicofre, string Freguesia, string Concelho, string Distrito);

public sealed record ParishListResponse(string Dataset, int Count, IEnumerable<ParishInfo> Items);
