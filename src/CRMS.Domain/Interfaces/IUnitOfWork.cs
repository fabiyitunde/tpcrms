namespace CRMS.Domain.Interfaces;

public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken ct = default);

    /// <summary>
    /// Forgets every change not yet saved. For a save the database refused (a unique index lost a
    /// race, say): the unit of work is shared for the whole circuit or request, and a refused change
    /// left pending would be retried, and refused again, by every later save. Entities loaded before
    /// this are no longer tracked; reload what you need.
    /// </summary>
    void DiscardChanges() { }
}
