namespace FinCore.Domain;

/// <summary>
/// Identity and audit stamps shared by every persisted entity. Ids are UUID v7: they sort by
/// creation time, which keeps B-tree indexes healthy on a table that only ever grows.
/// </summary>
public abstract class AuditableEntity
{
    public Guid Id { get; internal set; } = Guid.CreateVersion7();

    public DateTimeOffset CreatedAt { get; internal set; }

    public DateTimeOffset UpdatedAt { get; internal set; }
}
