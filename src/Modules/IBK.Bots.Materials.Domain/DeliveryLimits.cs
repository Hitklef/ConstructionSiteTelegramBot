namespace IBK.Bots.Materials.Domain;

/// <summary>
/// What the columns of <c>materials.deliveries</c> hold (DB_SCHEMA §4) — checked where a person types the value, so
/// that a long sentence is refused on the screen and not by the database after the document exists.
/// </summary>
public static class DeliveryLimits
{
    /// <summary><c>deliveries.supplier</c>.</summary>
    public const int SupplierLength = 200;

    /// <summary><c>deliveries.doc_no</c>.</summary>
    public const int DocNoLength = 64;
}
