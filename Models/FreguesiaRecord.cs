using NetTopologySuite.Geometries;

namespace ReverseGeocodeApi.Models;

public sealed record Parish(string Dicofre, string Freguesia, string Concelho, string Distrito);

internal sealed record FreguesiaRecord(
    int Sequence, Parish Parish, double AreaHa, string Descricao, Geometry Geometry);

public sealed record ParishList(string Dataset, int Count, IReadOnlyList<Parish> Items);
