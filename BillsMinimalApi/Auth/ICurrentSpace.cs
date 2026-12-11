namespace BillsMinimalApi.Auth;

/// <summary>
/// Which space this request is scoped to, as far as the data layer is
/// concerned. Populated per request by <see cref="SpaceResolutionMiddleware"/>;
/// defaults to <c>Id == 0</c> so space-filtered queries fail closed when no
/// space has been resolved.
/// </summary>
public interface ICurrentSpace
{
    long Id { get; }

    bool IsPersonal { get; }

    string? Name { get; }
}

/// <summary>
/// Scoped per-request implementation populated by
/// <see cref="SpaceResolutionMiddleware"/>. Starts at <c>Id = 0</c>
/// (fail-closed) until the middleware resolves the caller's space.
/// </summary>
public sealed class MutableCurrentSpace : ICurrentSpace
{
    public long Id { get; private set; }

    public bool IsPersonal { get; private set; } = true;

    public string? Name { get; private set; }

    public void Set(long id, bool isPersonal, string name)
    {
        Id = id;
        IsPersonal = isPersonal;
        Name = name;
    }
}

/// <summary>
/// No space. Used by the design-time factory and any non-request context.
/// </summary>
public sealed class NoCurrentSpace : ICurrentSpace
{
    public long Id => 0;

    public bool IsPersonal => true;

    public string? Name => null;
}
