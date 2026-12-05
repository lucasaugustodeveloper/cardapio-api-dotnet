namespace Cardapio.Application.Persistence;

/// <summary>Outcome of a write guarded by an expected state, revision, or ownership condition.</summary>
public enum PersistenceWriteResult
{
    Applied,
    NotFound,
    Conflict
}

/// <summary>Outcome of deleting a category while preserving the product foreign-key invariant.</summary>
public enum MenuCategoryDeleteResult
{
    Deleted,
    NotFound,
    HasProducts
}

/// <summary>Outcome of a repository operation that returns a value only when its atomic write applies.</summary>
public sealed record PersistenceWrite<T>(PersistenceWriteResult Result, T? Value = default);
